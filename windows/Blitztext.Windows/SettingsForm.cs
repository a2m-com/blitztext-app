using Blitztext.Core;

namespace Blitztext.Windows;

/// <summary>Einstellungen und Verlauf. Änderungen gelten sofort, einen Speichern-Knopf braucht nur der API-Key.</summary>
internal sealed class SettingsForm : Form
{
    private readonly AppServices _app;
    private readonly TabControl _tabs = new() { Dock = DockStyle.Fill, Padding = new Point(14, 6) };
    private readonly ListView _history = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        ShowItemToolTips = true, MultiSelect = false, HideSelection = false,
    };
    private readonly TextBox _key = new() { UseSystemPasswordChar = true, Width = 260, AccessibleName = "OpenAI API-Key" };
    private readonly Label _keyStatus = Hint("");
    private bool _loading = true;

    public SettingsForm(AppServices app)
    {
        _app = app;
        SuspendLayout();
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        Font = new Font("Segoe UI", 9.75f);
        Text = "Blitztext";
        Icon = app.Icon;
        ClientSize = new Size(640, 600);
        MinimumSize = new Size(560, 480);
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = SystemColors.Window;
        _tabs.TabPages.AddRange([GeneralPage(), HotkeyPage(), TextPage(), HistoryPage()]);
        Controls.Add(_tabs);
        ResumeLayout(true);
        _loading = false;
        RefreshHistory();
    }

    public TabControl Tabs => _tabs;

    public void ShowHistory() => _tabs.SelectedIndex = 3;

    // ---- Seiten

    private TabPage GeneralPage()
    {
        var (page, table) = Page("Allgemein");
        var s = _app.Settings;

        var save = new Button { Text = "Prüfen und speichern", AutoSize = true };
        save.Click += async (_, _) => await SaveKeyAsync(save);
        _key.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; save.PerformClick(); } };
        ShowKeyStatus();
        Row(table, "OpenAI API-Key", Flow(_key, save), _keyStatus);

        var mics = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
        var filling = false;
        void FillMicrophones()
        {
            filling = true;
            var wanted = _app.Settings.Microphone;
            mics.Items.Clear();
            mics.Items.Add("Standard-Mikrofon von Windows");
            foreach (var name in _app.Microphones()) mics.Items.Add(name);
            if (wanted.Length > 0 && !mics.Items.Contains(wanted)) mics.Items.Add(wanted);
            mics.SelectedItem = wanted.Length > 0 ? wanted : mics.Items[0];
            filling = false;
        }
        FillMicrophones();
        mics.DropDown += (_, _) => FillMicrophones(); // gerade angestecktes Mikrofon zeigen
        mics.SelectedIndexChanged += (_, _) => { if (!filling) Change(x => x.Microphone = mics.SelectedIndex == 0 ? "" : (string)mics.SelectedItem!); };
        var micStatus = Hint("");
        var test = new Button { Text = "Testen", AutoSize = true };
        test.Click += async (_, _) =>
        {
            test.Enabled = false;
            micStatus.ForeColor = SystemColors.GrayText;
            micStatus.Text = "Mikrofon startet …";
            var (ok, text) = await _app.TestMicrophoneAsync(() => { if (!IsDisposed) micStatus.Text = "Jetzt drei Sekunden sprechen …"; });
            if (IsDisposed) return;
            micStatus.ForeColor = ok ? Color.SeaGreen : Color.Firebrick;
            micStatus.Text = text;
            test.Enabled = true;
        };
        Row(table, "Mikrofon", Flow(mics, test), micStatus);

        (string Code, string Name)[] languages = [("de", "Deutsch"), ("en", "Englisch"), ("", "Automatisch erkennen")];
        Row(table, "Sprache", Choice(languages.Select(l => l.Name), Array.FindIndex(languages, l => l.Code == s.Language),
            i => Change(x => x.Language = languages[i].Code)));

        Row(table, "Aufnahme", Choice(["Taste halten, zum Beenden loslassen", "Einmal drücken, nochmal drücken zum Beenden"],
            (int)s.HotkeyMode, i => Change(x => x.HotkeyMode = (HotkeyMode)i)), Hint("Esc verwirft eine laufende Aufnahme."));

        Row(table, "Verhalten",
            Check("Musik und Ton während der Aufnahme stummschalten", s.MuteWhileRecording, v => Change(x => x.MuteWhileRecording = v)),
            Check("Mit Windows starten", _app.Autostart, v => { if (!_loading) _app.Autostart = v; }));
        Fill(table);
        return page;
    }

    private TabPage HotkeyPage()
    {
        var (page, table) = Page("Tasten");
        foreach (var mode in ModeInfo.All)
        {
            var button = new Button { Text = _app.Settings.HotkeyFor(mode).ToString(), AutoSize = true, MinimumSize = new Size(190, 32) };
            var note = Hint(ModeInfo.Subtitle(mode));
            button.Click += (_, _) =>
            {
                button.Text = "Jetzt Taste drücken …";
                _app.CaptureHotkey(hotkey =>
                {
                    if (IsDisposed) return;
                    if (hotkey is { IsValid: false })
                        note.Text = "Das geht nicht allein. Bitte mit Strg, Alt oder Win kombinieren.";
                    else if (hotkey is not null && ModeInfo.All.FirstOrDefault(m => m != mode && _app.Settings.HotkeyFor(m) == hotkey, mode) is var other && other != mode)
                        note.Text = $"Schon vergeben an {ModeInfo.Name(other)}.";
                    else
                    {
                        note.Text = ModeInfo.Subtitle(mode);
                        if (hotkey is not null) Change(x => x.Hotkeys[mode] = hotkey);
                    }
                    button.Text = _app.Settings.HotkeyFor(mode).ToString();
                });
            };
            Row(table, ModeInfo.Name(mode), button, note);
        }
        Row(table, "", Hint("Klicke auf eine Belegung und drücke die neue Taste oder zwei Zusatztasten wie Strg + Win. Mittlere Maustaste und Seitentasten gehen auch, Esc bricht ab.\n\n" +
                            "Die Fn-Taste meldet Windows den Programmen nicht. Ihre Rolle vom Mac übernimmt hier die Windows-Taste.\n\n" +
                            "In Programmen, die als Administrator laufen, reagiert Blitztext nicht. Das lässt Windows nicht zu."));
        Fill(table);
        return page;
    }

    private TabPage TextPage()
    {
        var (page, table) = Page("Texte");
        var s = _app.Settings;
        Row(table, "Eigene Begriffe", Input(string.Join(Environment.NewLine, s.CustomTerms), 4, t => Change(x => x.CustomTerms =
            t.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList())),
            Hint("Namen und Fachwörter, eins pro Zeile. So werden sie richtig geschrieben."));
        Row(table, "Blitztext+", Choice(["Formell", "Neutral", "Locker"], (int)s.Tone, i => Change(x => x.Tone = (Tone)i)));
        Row(table, "Kontext", Input(s.Context, 2, t => Change(x => x.Context = t.Trim())),
            Hint("Zum Beispiel: Ich schreibe meist an Kunden eines Druckshops."));
        Row(table, "Eigene Anweisung für Blitztext+", Input(s.ImprovePrompt, 3, t => Change(x => x.ImprovePrompt = t.Trim())),
            Hint("Leer lassen für die eingebaute. Eine eigene ersetzt Ton und Kontext."));
        Row(table, "Anweisung für Blitztext $%&!", Input(s.CalmPrompt.Length > 0 ? s.CalmPrompt : Prompts.DefaultCalm, 4,
            t => Change(x => x.CalmPrompt = t.Trim() == Prompts.DefaultCalm ? "" : t.Trim())));
        Row(table, "Blitztext :)", Choice(["Wenig Emojis", "Mittel", "Viele Emojis"], (int)s.EmojiDensity, i => Change(x => x.EmojiDensity = (EmojiDensity)i)));
        Fill(table);
        return page;
    }

    private TabPage HistoryPage()
    {
        var page = new TabPage("Verlauf") { BackColor = SystemColors.Window, Padding = new Padding(16) };
        _history.Columns.Add("Zeit", 110);
        _history.Columns.Add("Art", 110);
        _history.Columns.Add("Text", 340);
        _history.Resize += (_, _) => FitHistory();
        _history.DoubleClick += (_, _) => CopySelected();
        var copy = new Button { Text = "Kopieren", AutoSize = true };
        copy.Click += (_, _) => CopySelected();
        var clear = new Button { Text = "Verlauf löschen", AutoSize = true };
        clear.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Alle Einträge im Verlauf löschen? Das lässt sich nicht rückgängig machen.", "Blitztext",
                    MessageBoxButtons.OKCancel, MessageBoxIcon.Question) == DialogResult.OK) _app.ClearHistory();
        };
        var keep = Check("Verlauf führen (die letzten 100 Texte, verschlüsselt auf diesem PC)", _app.Settings.HistoryEnabled,
            v => Change(x => x.HistoryEnabled = v));
        var bottom = Flow(copy, clear);
        bottom.Dock = DockStyle.Bottom;
        keep.Dock = DockStyle.Top;
        keep.Padding = new Padding(0, 0, 0, 8);
        page.Controls.Add(_history);
        page.Controls.Add(bottom);
        page.Controls.Add(keep);
        return page;
    }

    public void RefreshHistory()
    {
        _history.BeginUpdate();
        _history.Items.Clear();
        foreach (var entry in _app.History)
        {
            var oneLine = entry.Text.ReplaceLineEndings(" ");
            _history.Items.Add(new ListViewItem([entry.Date.ToString("dd.MM. HH:mm"), ModeInfo.Name(entry.Mode),
                oneLine.Length > 250 ? oneLine[..250] : oneLine]) { Tag = entry, ToolTipText = entry.Text.Length > 900 ? entry.Text[..900] + " …" : entry.Text });
        }
        _history.EndUpdate();
        FitHistory();
    }

    private void FitHistory()
    {
        if (_history.Columns.Count < 3) return;
        var rest = _history.ClientSize.Width - _history.Columns[0].Width - _history.Columns[1].Width - 4;
        if (rest > 80 && _history.Columns[2].Width != rest) _history.Columns[2].Width = rest;
    }

    private void CopySelected()
    {
        if (_history.SelectedItems.Count > 0 && _history.SelectedItems[0].Tag is HistoryEntry entry) Paster.Copy(entry.Text);
    }

    // ---- API-Key

    private async Task SaveKeyAsync(Button button)
    {
        var key = _key.Text.Trim();
        if (key.Length < 20 || !key.StartsWith("sk-", StringComparison.Ordinal))
        {
            Status("Ein OpenAI-Key beginnt mit „sk-“. Bitte vollständig einfügen.", Color.Firebrick);
            return;
        }
        button.Enabled = false;
        Status("Wird geprüft …", SystemColors.GrayText);
        try
        {
            await _app.CheckAndSaveKeyAsync(key);
            if (IsDisposed) return;
            _key.Clear();
            Status($"Der Key ist gültig und gespeichert. Los geht's: {_app.Settings.HotkeyFor(Mode.Dictation)} halten und sprechen.", Color.SeaGreen);
        }
        catch (Exception e)
        {
            if (!IsDisposed) Status("Nicht gespeichert. " + e.Message, Color.Firebrick);
        }
        finally { if (!IsDisposed) button.Enabled = true; }
    }

    private void ShowKeyStatus()
    {
        if (_app.HasKey) Status("Key ist gespeichert. Zum Ändern einen neuen einfügen.", Color.SeaGreen);
        else Status("Füge hier einmalig deinen vorhandenen Key ein. Windows speichert ihn geschützt für dein Benutzerkonto.", SystemColors.GrayText);
    }

    private void Status(string text, Color color) => (_keyStatus.Text, _keyStatus.ForeColor) = (text, color);

    // ---- Bausteine

    private void Change(Action<AppSettings> change)
    {
        if (!_loading) _app.Update(change);
    }

    private static (TabPage, TableLayoutPanel) Page(string title)
    {
        var page = new TabPage(title) { BackColor = SystemColors.Window, AutoScroll = true, Padding = new Padding(16) };
        var table = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 140));
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        page.Controls.Add(table);
        return (page, table);
    }

    private static void Row(TableLayoutPanel table, string label, params Control[] controls)
    {
        var row = table.RowCount++;
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = label, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(132, 0), Margin = new Padding(0, 7, 8, 8) }, 0, row);
        var stack = Flow(controls);
        stack.FlowDirection = FlowDirection.TopDown;
        stack.Margin = new Padding(0, 0, 0, 12);
        table.Controls.Add(stack, 1, row);
    }

    private static void Fill(TableLayoutPanel table) => table.RowStyles.Add(new RowStyle(SizeType.AutoSize));

    private static FlowLayoutPanel Flow(params Control[] controls)
    {
        var flow = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = Padding.Empty };
        flow.Controls.AddRange(controls);
        return flow;
    }

    private static Label Hint(string text) => new()
    {
        Text = text, UseMnemonic = false, AutoSize = true, MaximumSize = new Size(430, 0), ForeColor = SystemColors.GrayText, Margin = new Padding(3, 3, 3, 0),
    };

    private static ComboBox Choice(IEnumerable<string> items, int selected, Action<int> changed)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 330 };
        box.Items.AddRange(items.Cast<object>().ToArray());
        box.SelectedIndex = Math.Max(0, selected);
        box.SelectedIndexChanged += (_, _) => changed(box.SelectedIndex);
        return box;
    }

    private static CheckBox Check(string text, bool value, Action<bool> changed)
    {
        var box = new CheckBox { Text = text, Checked = value, AutoSize = true };
        box.CheckedChanged += (_, _) => changed(box.Checked);
        return box;
    }

    private static TextBox Input(string text, int lines, Action<string> changed)
    {
        var box = new TextBox { Text = text, Multiline = true, Width = 430, Height = lines * 20 + 8, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true };
        box.TextChanged += (_, _) => changed(box.Text);
        return box;
    }
}
