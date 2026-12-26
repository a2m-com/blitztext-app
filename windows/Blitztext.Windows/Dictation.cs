using Blitztext.Core;

namespace Blitztext.Windows;

internal enum PillState { Hidden, Recording, Working, Done, Error }

/// <summary>Ablauf eines Diktats: aufnehmen, an OpenAI schicken, einfügen. Läuft komplett im Oberflächen-Thread.</summary>
internal sealed class Dictation(
    Func<IRecorder> createRecorder, OpenAIClient client, Func<string?> loadKey, Func<AppSettings> settings, OutputMuter muter)
{
    private sealed record Session(Mode Mode, nint Target, IRecorder Recorder) 
    {
        public Task Started = Task.CompletedTask;
        public Task? Muted;
    }
    private sealed record Job(Mode Mode, nint Target, byte[] Pcm);

    // OpenAI nimmt höchstens 25 MB an, das wären gut 13 Minuten.
    private static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(12);

    private static readonly TimeSpan DeviceTimeout = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan MusicTail = TimeSpan.FromMilliseconds(200);

    private Session? _session;
    private Job? _failed;
    private Task _previous = Task.CompletedTask;

    public event Action<PillState, string>? StateChanged;
    public event Action<HistoryEntry>? Finished;
    public event Action<bool>? RecordingChanged;
    public event Action? KeyMissing;

    public bool IsRecording => _session is not null;
    public float Level => _session?.Recorder.Level ?? 0;
    /// <summary>Das Mikrofon hört schon zu.</summary>
    public bool IsListening => _session?.Recorder.Ready ?? false;
    public bool HasFailedRecording => _failed is not null;

    public void OnSignal(HotkeySignal signal, Mode mode)
    {
        var hold = settings().HotkeyMode == HotkeyMode.Hold;
        switch (signal)
        {
            case HotkeySignal.Down when _session is null: _ = BeginAsync(mode); break;
            case HotkeySignal.Down when !hold: _ = EndAsync(discard: false); break;
            case HotkeySignal.Up when hold && _session?.Mode == mode: _ = EndAsync(discard: false); break;
            case HotkeySignal.Cancel: _ = EndAsync(discard: true); break;
        }
    }

    private async Task BeginAsync(Mode mode)
    {
        if (string.IsNullOrEmpty(loadKey())) { KeyMissing?.Invoke(); return; }

        var session = new Session(mode, Native.GetForegroundWindow(), createRecorder());
        _session = session;
        RecordingChanged?.Invoke(true);
        StateChanged?.Invoke(PillState.Recording, ModeInfo.Name(mode));

        var microphone = settings().Microphone;
        var mute = settings().MuteWhileRecording;
        // Erst stumm, dann das Mikrofon: Sonst scheppert die Musik im Telefonmodus der Bluetooth-Kopfhörer.
        var muted = mute ? Task.Run(muter.MuteAsync) : Task.FromResult(false);
        if (mute) session.Muted = muted;
        session.Started = Task.Run(async () =>
        {
            // Was schon zum Kopfhörer unterwegs ist, erst ausklingen lassen.
            if (await Task.WhenAny(muted, Task.Delay(800)) == muted && await muted) await Task.Delay(MusicTail);
            session.Recorder.Start(microphone);
        });
        try
        {
            await session.Started.WaitAsync(DeviceTimeout);
            Log.Write($"Aufnahme läuft: {session.Recorder.Device}");
            if (mute) _ = KeepMutedAsync(session);
        }
        catch (Exception e)
        {
            // Schon losgelassen? Dann meldet EndAsync den Fehler.
            if (_session != session) return;
            SetIdle();
            Release(session);
            ShowDeviceError(session, e);
            return;
        }

        // Falls das Loslassen nie ankommt, endet die Aufnahme von selbst.
        await Task.Delay(MaxDuration);
        if (_session == session) await EndAsync(discard: false);
    }

    private async Task KeepMutedAsync(Session session)
    {
        while (_session == session)
        {
            await Task.Run(muter.Refresh);
            await Task.Delay(session.Recorder.Ready ? 500 : 60);
        }
    }

    public async Task EndAsync(bool discard)
    {
        if (_session is not { } session) return;
        SetIdle();
        // Sofort zeigen, dass das Loslassen angekommen ist.
        Show(discard ? PillState.Hidden : PillState.Working, discard ? "" : "Wird verarbeitet …");

        byte[] pcm;
        try
        {
            await session.Started.WaitAsync(DeviceTimeout);
            // Nicht im Oberflächen-Thread: Manche Treiber hängen beim Stoppen.
            pcm = await Task.Run(session.Recorder.StopAsync).WaitAsync(DeviceTimeout);
        }
        catch (Exception e)
        {
            if (!discard) ShowDeviceError(session, e);
            return;
        }
        finally { Release(session); }
        Log.Write($"Aufnahme beendet: {Wav.Duration(pcm).TotalSeconds:0.0} s{(discard ? ", verworfen" : "")}");

        if (discard) return;
        if (!session.Recorder.Ready) { Show(PillState.Error, "Das Mikrofon war noch nicht bereit. Sprich erst, wenn die Anzeige rot ist."); return; }
        if (pcm.Length == 0) { Show(PillState.Error, $"„{session.Recorder.Device}“ liefert keinen Ton. Bitte in den Einstellungen ein anderes Mikrofon wählen."); return; }
        if (Wav.Duration(pcm) < Quality.MinimumDuration) { Show(PillState.Error, "Zu kurz. Taste beim Sprechen gedrückt halten."); return; }
        if (Wav.IsSilent(pcm))
        {
            Show(PillState.Error, $"„{session.Recorder.Device}“ liefert keinen Ton. Bitte in den Einstellungen ein anderes Mikrofon wählen.");
            return;
        }
        Enqueue(new Job(session.Mode, session.Target, pcm));
    }

    /// <summary>Gerät schließen und Ton wieder einschalten, ohne dass ein hängender Treiber die App aufhält.</summary>
    private void Release(Session session)
    {
        var closed = Task.Run(async () =>
        {
            try { await session.Started; } catch (Exception) { }
            try { session.Recorder.Dispose(); }
            catch (Exception e) { Log.Write("Mikrofon ließ sich nicht schließen: " + e.Message); }
        });
        if (session.Muted is not { } muted) return;
        _ = Task.Run(async () =>
        {
            await muted;
            await Task.WhenAny(closed, Task.Delay(DeviceTimeout));
            await muter.RestoreAsync();
        });
    }

    private void ShowDeviceError(Session session, Exception e)
    {
        Log.Write($"Mikrofonfehler ({session.Recorder.Device}): {e.GetType().Name}: {e.Message}");
        Show(PillState.Error, e is TimeoutException
            ? $"„{session.Recorder.Device}“ antwortet nicht. Bitte in den Einstellungen ein anderes Mikrofon wählen."
            : "Mikrofon nicht verfügbar: " + e.Message);
    }

    public void RetryFailed()
    {
        if (_failed is not { } job) return;
        _failed = null;
        // Das Fenster von damals ist nicht mehr maßgeblich: Text nur in die Zwischenablage.
        Enqueue(job with { Target = 0 });
    }

    private void SetIdle()
    {
        _session = null;
        RecordingChanged?.Invoke(false);
    }

    private void Enqueue(Job job)
    {
        // Mehrere Diktate laufen gleichzeitig, eingefügt wird in der gesprochenen Reihenfolge.
        _previous = ProcessAsync(job, _previous);
    }

    private async Task ProcessAsync(Job job, Task previous)
    {
        var current = settings();
        try
        {
            var key = loadKey() ?? throw new OpenAIException("Es ist kein API-Key gespeichert.");
            Show(PillState.Working, "Wird transkribiert …");
            var duration = Wav.Duration(job.Pcm);
            var terms = duration.TotalSeconds >= 0.9 ? current.CustomTerms : [];
            var text = await client.TranscribeAsync(key, Wav.FromPcm(job.Pcm), current.Language, terms);
            if (Quality.IsLikelyArtifact(text, duration)) { Show(PillState.Error, "Es war nichts zu hören."); return; }

            string? problem = null;
            if (job.Mode != Mode.Dictation)
            {
                Show(PillState.Working, "Wird formuliert …");
                try { text = await client.RewriteAsync(key, Prompts.For(job.Mode, current), text); }
                catch (OpenAIException e) { problem = e.Message; }
            }

            await previous;
            Finished?.Invoke(new HistoryEntry(DateTime.Now, job.Mode, text));
            if (!Paster.Copy(text)) { Show(PillState.Error, "Zwischenablage gesperrt. Der Text steht im Verlauf."); return; }

            if (problem is not null)
                Show(PillState.Error, problem + " Der gesprochene Wortlaut liegt in der Zwischenablage.");
            else if (job.Target != 0 && Native.GetForegroundWindow() == job.Target && Native.SendPaste())
                Show(PillState.Done, "Eingefügt");
            else
                Show(PillState.Done, "Text liegt in der Zwischenablage (Strg+V)");
        }
        catch (Exception e)
        {
            _failed = job;
            Show(PillState.Error, e.Message + " Nochmal senden: Rechtsklick auf das Blitztext-Symbol.");
        }
    }

    /// <summary>Meldungen eines älteren Diktats verdecken nie eine laufende Aufnahme.</summary>
    private void Show(PillState state, string text)
    {
        if (state is PillState.Done or PillState.Error) Log.Write($"{state}: {text}");
        if (_session is null) StateChanged?.Invoke(state, text);
    }
}

internal static class Paster
{
    /// <summary>Kopiert den Text, ohne dass er im Windows-Zwischenablageverlauf oder in der Cloud landet.</summary>
    public static bool Copy(string text)
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, text);
        foreach (var format in new[] { "ExcludeClipboardContentFromMonitorProcessing", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            data.SetData(format, new MemoryStream(new byte[4]));
        try
        {
            Clipboard.SetDataObject(data, copy: true, retryTimes: 8, retryDelay: 40);
            return true;
        }
        catch (System.Runtime.InteropServices.ExternalException) { return false; }
    }
}
