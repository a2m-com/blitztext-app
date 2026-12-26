namespace Blitztext.Core;

/// <summary>Ein Ausgabegerät (Lautsprecher, Kopfhörer).</summary>
public interface IOutput : IDisposable
{
    string Id { get; }
    bool Bluetooth { get; }
    bool Muted { get; set; }
    /// <summary>0 bis 1</summary>
    float Volume { get; set; }
}

/// <summary>
/// Schaltet die Wiedergabe während der Aufnahme stumm und blendet sie danach auf die alte Lautstärke ein.
/// Bluetooth-Kopfhörer wechseln beim Aufnehmen in den Telefonmodus: Darum erst zurückkommen, wenn der Wechsel vorbei ist.
/// </summary>
public sealed class OutputMuter(Func<IOutput?> current, Action<string> log, TimeSpan bluetoothPause, TimeSpan step)
{
    private const int Steps = 12;

    private readonly object _lock = new();
    private readonly List<(IOutput Output, float Volume)> _held = [];
    private int _users;
    private int _run; // Jede neue Aktion bricht ein laufendes Einblenden ab.

    public void Mute()
    {
        lock (_lock)
        {
            _users++;
            _run++;
            MuteCurrent();
        }
    }

    /// <summary>Nach dem Öffnen des Mikrofons: Der Moduswechsel kann Gerät oder Stummschaltung geändert haben.</summary>
    public void Refresh()
    {
        lock (_lock) { if (_users > 0) MuteCurrent(); }
    }

    public async Task RestoreAsync()
    {
        int run;
        bool pause;
        lock (_lock)
        {
            if (_users == 0 || --_users > 0) return;
            run = ++_run;
            pause = _held.Any(h => Try(() => h.Output.Bluetooth));
        }
        if (pause) await Task.Delay(bluetoothPause);
        for (var i = 0; i <= Steps; i++)
        {
            if (i > 0) await Task.Delay(step);
            lock (_lock)
            {
                if (run != _run) return; // Neues Diktat: bleibt stumm, die alte Lautstärke ist gemerkt.
                foreach (var (output, volume) in _held)
                {
                    if (i == 0) Try(() => { log($"Ton kommt zurück: {output.Volume:P0} auf {volume:P0}"); return true; });
                    Try(() => { output.Volume = volume * i / Steps; return true; });
                    if (i == 0) Try(() => { output.Muted = false; return true; });
                }
                if (i == Steps) Release();
            }
        }
    }

    /// <summary>Sofort und ohne Einblenden, etwa beim Beenden.</summary>
    public void RestoreNow()
    {
        lock (_lock)
        {
            _users = 0;
            _run++;
            foreach (var (output, volume) in _held)
            {
                Try(() => { output.Volume = volume; return true; });
                Try(() => { output.Muted = false; return true; });
            }
            Release();
        }
    }

    private void MuteCurrent()
    {
        foreach (var (output, _) in _held) Try(() => { output.Muted = true; return true; });
        Try(() =>
        {
            if (current() is not { } output) return false;
            if (output.Muted || _held.Any(h => h.Output.Id == output.Id)) { output.Dispose(); return false; }
            var volume = output.Volume;
            output.Muted = true;
            _held.Add((output, volume));
            return true;
        });
    }

    private void Release()
    {
        foreach (var (output, _) in _held) Try(() => { output.Dispose(); return true; });
        _held.Clear();
    }

    // Kein oder ein abgezogenes Ausgabegerät darf das Diktat nie aufhalten.
    private static bool Try(Func<bool> action)
    {
        try { return action(); }
        catch (Exception) { return false; }
    }
}
