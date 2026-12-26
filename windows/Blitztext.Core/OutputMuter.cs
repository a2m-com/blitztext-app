namespace Blitztext.Core;

/// <summary>Der Ton eines laufenden Programms auf einem Ausgabegerät (ein Regler im Lautstärkemixer).</summary>
public interface IOutput
{
    /// <summary>Bleibt gleich, wenn das Programm neu startet.</summary>
    string Id { get; }
    bool Bluetooth { get; }
    /// <summary>Gerade ist etwas zu hören.</summary>
    bool Playing { get; }
    bool Muted { get; set; }
    /// <summary>0 bis 1</summary>
    float Volume { get; set; }
}

/// <summary>Pause und Weiter wie mit den Medientasten, aber nur für das, was wirklich läuft.</summary>
public interface IPlayers
{
    Task PauseAsync();
    /// <summary>Spielt nur weiter, was <see cref="PauseAsync"/> angehalten hat.</summary>
    Task ResumeAsync();
}

/// <summary>
/// Blendet Musik vor der Aufnahme aus, hält sie an und lässt sie danach weiterlaufen, von leise auf die alte Lautstärke.
/// Was sich nicht anhalten lässt (Spiele, manche Radios), ist so lange stumm.
/// Nicht das Gerät: Bluetooth-Kopfhörer wechseln beim Aufnehmen in den Telefonmodus und vergessen dabei die Stummschaltung.
/// </summary>
/// <param name="visit">Geht alle Programme durch, die gerade einen Regler haben.</param>
/// <param name="held">Noch stumme Programme vom letzten Mal, falls Blitztext mittendrin beendet wurde.</param>
/// <param name="save">Merkt sich die stummen Programme mit ihrer alten Lautstärke.</param>
public sealed class OutputMuter(
    Action<Action<IOutput>> visit, IPlayers players, Action<string> log, TimeSpan bluetoothPause, TimeSpan step,
    Dictionary<string, float>? held = null, Action<Dictionary<string, float>>? save = null)
{
    private const int Steps = 12;
    private const int StepsOut = 4;

    private readonly object _lock = new();
    private readonly Dictionary<string, float> _held = held ?? [];
    private int _users;
    private int _run; // Jede neue Aktion bricht ein laufendes Einblenden ab.
    private bool _bluetooth;

    /// <summary>Kommt zurück, sobald es still ist. Wahr, wenn Musik auf Bluetooth-Kopfhörern lief: Ihr Rest ist dann noch unterwegs.</summary>
    public async Task<bool> MuteAsync()
    {
        int run;
        bool playing = false, bluetooth = false;
        lock (_lock)
        {
            _users++;
            run = ++_run;
            Visit(output =>
            {
                if (output.Muted || !output.Playing) return;
                playing = true;
                bluetooth |= output.Bluetooth;
            });
        }
        for (var i = StepsOut - 1; playing && i > 0; i--)
        {
            lock (_lock)
            {
                if (run != _run) return bluetooth;
                HoldAll(output => output.Volume = Math.Min(output.Volume, _held[output.Id] * i / StepsOut));
            }
            await Task.Delay(step / 2);
        }
        lock (_lock)
        {
            if (run != _run) return bluetooth;
            HoldAll(output => output.Muted = true);
            log($"Stumm: {_held.Count} Programme{(playing ? ", es lief Musik" : "")}{(bluetooth ? " über Bluetooth" : "")}");
        }
        await Try(players.PauseAsync);
        return bluetooth;
    }

    /// <summary>Beim Moduswechsel legen Programme ihren Ton manchmal neu an. Der wird hier mit stumm.</summary>
    public void Refresh()
    {
        lock (_lock) { if (_users > 0) HoldAll(output => output.Muted = true); }
    }

    public async Task RestoreAsync()
    {
        int run;
        bool pause;
        lock (_lock)
        {
            if (_users == 0 || --_users > 0) return;
            run = ++_run;
            pause = _bluetooth;
        }
        for (var waited = TimeSpan.Zero; pause && waited < bluetoothPause; waited += step)
        {
            await Task.Delay(step);
            lock (_lock)
            {
                if (run != _run) return;
                HoldAll(output => output.Muted = true);
            }
        }
        await Try(players.ResumeAsync);
        for (var i = 0; i <= Steps; i++)
        {
            if (i > 0) await Task.Delay(step);
            lock (_lock)
            {
                if (run != _run) return; // Neues Diktat: bleibt stumm, die alte Lautstärke ist gemerkt.
                Restore((float)i / Steps);
            }
        }
        log("Ton ist zurück");
    }

    /// <summary>Sofort und ohne Einblenden, etwa beim Beenden oder nach einem Absturz.</summary>
    public void RestoreNow()
    {
        lock (_lock)
        {
            _users = 0;
            _run++;
            Restore(1);
        }
        _ = Try(players.ResumeAsync);
    }

    private async Task Try(Func<Task> action)
    {
        try { await action(); }
        catch (Exception e) { log("Pause oder Weiter ging nicht: " + e.Message); }
    }

    /// <summary>Merkt sich die alte Lautstärke, bevor <paramref name="silence"/> sie ändert.</summary>
    private void HoldAll(Action<IOutput> silence)
    {
        var before = _held.Count;
        Visit(output =>
        {
            if (output.Muted) return; // schon still, oder vom Nutzer stumm geschaltet
            _held.TryAdd(output.Id, output.Volume);
            _bluetooth |= output.Bluetooth;
            silence(output);
        });
        if (_held.Count != before) Save();
    }

    private void Restore(float share)
    {
        var done = new HashSet<string>();
        Visit(output =>
        {
            if (!_held.TryGetValue(output.Id, out var volume)) return;
            output.Volume = volume * share;
            if (output.Muted) output.Muted = false;
            done.Add(output.Id);
        });
        if (share < 1) return;
        // Beendete Programme bleiben gemerkt: Windows startet sie sonst beim nächsten Mal stumm.
        foreach (var id in done) _held.Remove(id);
        _bluetooth = false;
        if (done.Count > 0) Save();
    }

    // Kein oder ein abgezogenes Ausgabegerät darf das Diktat nie aufhalten.
    private void Visit(Action<IOutput> action)
    {
        try { visit(output => { try { action(output); } catch (Exception) { } }); }
        catch (Exception e) { log("Ton nicht erreichbar: " + e.Message); }
    }

    private void Save()
    {
        try { save?.Invoke(_held); }
        catch (Exception e) { log("Ton-Merker nicht gespeichert: " + e.Message); }
    }
}
