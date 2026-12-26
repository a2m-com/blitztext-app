using System.Security.Cryptography;
using Blitztext.Core;
using Microsoft.Win32;

namespace Blitztext.Windows;

/// <summary>Symbol neben der Uhr und alles, was dauerhaft läuft.</summary>
internal sealed class AppServices : ApplicationContext
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly string _folder;
    private readonly KeyStore _keys;
    private readonly OpenAIClient _client;
    private readonly OutputMuter _muter;
    private readonly HookThread _hooks;
    private readonly NotifyIcon _tray;
    private readonly ToolStripMenuItem _retry;
    private readonly System.Windows.Forms.Timer _saveTimer = new() { Interval = 400 };
    private SettingsForm? _window;

    public AppServices(string folder, KeyStore keys, OpenAIClient client, Func<IRecorder> recorder)
    {
        (_folder, _keys, _client) = (folder, keys, client);
        Log.Open(folder);
        Log.Write($"Start, Version {typeof(AppServices).Assembly.GetName().Version}");
        using (var stream = typeof(AppServices).Assembly.GetManifestResourceStream("Blitztext.ico")!) Icon = new Icon(stream, 256, 256);
        Settings = JsonStore.Load<AppSettings>(SettingsPath);
        History = JsonStore.Load<List<HistoryEntry>>(HistoryPath, b => ProtectedData.Unprotect(b, null, DataProtectionScope.CurrentUser));

        _muter = ProgramOutput.CreateMuter(Path.Combine(folder, "stumm.json"));
        _ = Task.Run(_muter.RestoreNow); // falls Blitztext oder der PC mitten in einer Aufnahme ausging
        Dictation = new Dictation(recorder, client, keys.Load, () => Settings, _muter);
        Pill = new PillForm(() => Dictation.Level, () => Dictation.IsListening);
        _ = Pill.Handle; // Fenster jetzt anlegen, damit die erste Anzeige sofort kommt

        _hooks = new HookThread(SynchronizationContext.Current!, Dictation.OnSignal);
        _hooks.SetBindings(Settings.ResolvedHotkeys());
        Dictation.StateChanged += Pill.SetState;
        Dictation.RecordingChanged += recording => _hooks.CancelArmed = recording;
        Dictation.KeyMissing += () => OpenWindow();
        Dictation.Finished += AddHistory;

        _retry = new ToolStripMenuItem("Letzte Aufnahme nochmal senden", null, (_, _) => Dictation.RetryFailed());
        var menu = new ContextMenuStrip();
        menu.Items.AddRange([
            new ToolStripMenuItem("Letzten Text kopieren", null, (_, _) => { if (History.Count > 0) Paster.Copy(History[0].Text); }),
            _retry,
            new ToolStripMenuItem("Verlauf", null, (_, _) => OpenWindow().ShowHistory()),
            new ToolStripMenuItem("Einstellungen", null, (_, _) => OpenWindow()),
            new ToolStripMenuItem("Protokoll zeigen", null, (_, _) =>
                System.Diagnostics.Process.Start("notepad.exe", $"\"{Path.Combine(_folder, "protokoll.txt")}\"")),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Beenden", null, (_, _) => ExitThread()),
        ]);
        menu.Opening += (_, _) => _retry.Enabled = Dictation.HasFailedRecording;
        _tray = new NotifyIcon { Icon = new Icon(Icon, SystemInformation.SmallIconSize), ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenWindow(); };
        UpdateTooltip();

        _saveTimer.Tick += (_, _) => SaveSettings();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        SystemEvents.PowerModeChanged += OnPowerModeChanged;
    }

    public Icon Icon { get; }
    public AppSettings Settings { get; private set; }
    public List<HistoryEntry> History { get; }
    public Dictation Dictation { get; }
    public PillForm Pill { get; }
    public bool HasKey => !string.IsNullOrEmpty(_keys.Load());

    private string SettingsPath => Path.Combine(_folder, "settings.json");
    private string HistoryPath => Path.Combine(_folder, "verlauf.dat");

    public bool Autostart
    {
        get { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue("Blitztext") is not null; }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue("Blitztext", $"\"{Environment.ProcessPath}\"");
            else key.DeleteValue("Blitztext", throwOnMissingValue: false);
        }
    }

    public SettingsForm OpenWindow()
    {
        if (_window is null)
        {
            _window = new SettingsForm(this);
            _window.FormClosed += (_, _) => { _hooks.Capture(null); _window = null; };
            _window.Deactivate += (_, _) => _hooks.Capture(null);
        }
        _window.Show();
        if (_window.WindowState == FormWindowState.Minimized) _window.WindowState = FormWindowState.Normal;
        _window.Activate();
        Native.SetForegroundWindow(_window.Handle);
        return _window;
    }

    public List<string> Microphones()
    {
        try { return MicRecorder.Devices(); }
        catch (Exception) { return []; }
    }

    /// <summary>Hört drei Sekunden zu, ohne etwas an OpenAI zu schicken.</summary>
    public async Task<(bool Ok, string Text)> TestMicrophoneAsync(Action? listening = null)
    {
        if (Dictation.IsRecording) return (false, "Es läuft gerade eine Aufnahme.");
        var recorder = new MicRecorder();
        var microphone = Settings.Microphone;
        try
        {
            await Task.Run(() => recorder.Start(microphone)).WaitAsync(TimeSpan.FromSeconds(4));
            for (var i = 0; i < 80 && !recorder.Ready; i++) await Task.Delay(50);
            listening?.Invoke();
            var loudest = 0f;
            for (var i = 0; i < 60; i++) { await Task.Delay(50); loudest = Math.Max(loudest, recorder.Level); }
            var pcm = await Task.Run(recorder.StopAsync).WaitAsync(TimeSpan.FromSeconds(4));
            if (pcm.Length == 0 || Wav.IsSilent(pcm)) return (false, $"„{recorder.Device}“ liefert keinen Ton. Bitte ein anderes wählen.");
            return loudest < 0.3f
                ? (false, $"„{recorder.Device}“ ist sehr leise. Näher herangehen oder lauter stellen.")
                : (true, $"„{recorder.Device}“ funktioniert.");
        }
        catch (TimeoutException) { return (false, $"„{recorder.Device}“ antwortet nicht. Bitte ein anderes wählen."); }
        catch (Exception e) { return (false, "Mikrofon nicht verfügbar: " + e.Message); }
        finally { _ = Task.Run(recorder.Dispose); }
    }

    public void CaptureHotkey(Action<Hotkey?> done) => _hooks.Capture(done);

    /// <summary>Wirkt sofort, geschrieben wird kurz danach (sonst bei jedem Buchstaben).</summary>
    public void Update(Action<AppSettings> change)
    {
        var copy = Settings.Clone();
        change(copy);
        Settings = copy;
        _hooks.SetBindings(copy.ResolvedHotkeys());
        UpdateTooltip();
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    public async Task CheckAndSaveKeyAsync(string key)
    {
        await _client.CheckKeyAsync(key);
        _keys.Save(key);
    }

    public void ClearHistory()
    {
        History.Clear();
        SaveHistory();
        _window?.RefreshHistory();
    }

    private void AddHistory(HistoryEntry entry)
    {
        if (!Settings.HistoryEnabled) return;
        Core.History.Add(History, entry);
        SaveHistory();
        _window?.RefreshHistory();
    }

    private void UpdateTooltip() => _tray.Text = $"Blitztext: {Settings.HotkeyFor(Mode.Dictation)} zum Sprechen";

    private void SaveSettings()
    {
        _saveTimer.Stop();
        TryWrite(SettingsPath, JsonStore.Serialize(Settings));
    }

    private void SaveHistory() =>
        TryWrite(HistoryPath, ProtectedData.Protect(JsonStore.Serialize(History), null, DataProtectionScope.CurrentUser));

    private void TryWrite(string path, byte[] data)
    {
        try { JsonStore.WriteAtomic(path, data); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Pill.SetState(PillState.Error, "Speichern nicht möglich: " + e.Message);
        }
    }

    private void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) Pill.BeginInvoke(() => _ = Dictation.EndAsync(discard: false));
        if (e.Reason == SessionSwitchReason.SessionUnlock) _hooks.Restart();
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) _hooks.Restart();
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        if (_saveTimer.Enabled) SaveSettings();
        // Dieselbe Art Thread wie beim Stummschalten, sonst lehnt Windows den Zugriff auf das Gerät ab.
        Task.Run(_muter.RestoreNow).Wait(TimeSpan.FromSeconds(2));
        _tray.Visible = false;
        _tray.Dispose();
        _hooks.Dispose();
        base.ExitThreadCore();
    }
}
