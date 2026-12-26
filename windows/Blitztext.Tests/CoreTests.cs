using System.Net;
using Blitztext.Core;
using Xunit;

public class HotkeyTests
{
    private const int F8 = 0x77, Esc = 0x1B, A = 0x41;
    private const int Win = 0x5B, Shift = 0xA0, Ctrl = 0xA2;
    private readonly HotkeyMatcher _m = new()
    {
        Bindings = new Dictionary<Mode, Hotkey> { [Mode.Dictation] = new(Mods.None, F8), [Mode.Calm] = new(Mods.Ctrl, F8) },
    };

    [Fact]
    public void Nur_Zusatztasten_wie_am_Mac()
    {
        var m = new HotkeyMatcher();
        Assert.Equal(default, m.Key(Win, true, Mods.None));
        Assert.Equal(new(HotkeySignal.Down, Mode.Dictation, false), m.Key(Shift, true, Mods.Win));
        Assert.Equal(default, m.Key(Shift, true, Mods.Win | Mods.Shift)); // Wiederholung
        Assert.Equal(new(HotkeySignal.Up, Mode.Dictation, false), m.Key(Win, false, Mods.Win | Mods.Shift));
        Assert.Equal(default, m.Key(Shift, false, Mods.Shift));
        // Reihenfolge egal
        m.Key(Ctrl, true, Mods.None);
        Assert.Equal(new(HotkeySignal.Down, Mode.Improve, false), m.Key(Win, true, Mods.Ctrl));
    }

    [Fact]
    public void Anderes_Kuerzel_verwirft_und_startet_nicht_neu()
    {
        var m = new HotkeyMatcher();
        m.Key(Win, true, Mods.None);
        m.Key(Shift, true, Mods.Win);
        Assert.Equal(new(HotkeySignal.Cancel, default, false), m.Key(0x53, true, Mods.Win | Mods.Shift));
        Assert.Equal(default, m.Key(Shift, true, Mods.Win | Mods.Shift));
        Assert.Equal(default, m.Key(Shift, false, Mods.Win | Mods.Shift));
    }

    [Fact]
    public void Zusatztasten_allein_nur_mit_Win()
    {
        Assert.True(new Hotkey(Mods.Ctrl | Mods.Win, 0).IsValid);
        Assert.False(new Hotkey(Mods.Win, 0).IsValid);
        Assert.False(new Hotkey(Mods.Ctrl | Mods.Alt, 0).IsValid); // AltGr
        Assert.Equal("Strg + Win", Hotkey.Default(Mode.Improve).ToString());
    }

    [Fact]
    public void Halten_und_Loslassen()
    {
        Assert.Equal(new(HotkeySignal.Down, Mode.Dictation, true), _m.Key(F8, true, Mods.None));
        // Tastenwiederholung löst nicht erneut aus, bleibt aber verschluckt.
        Assert.Equal(new(HotkeySignal.None, default, true), _m.Key(F8, true, Mods.None));
        Assert.Equal(new(HotkeySignal.Up, Mode.Dictation, true), _m.Key(F8, false, Mods.None));
        Assert.Equal(HotkeySignal.Down, _m.Key(F8, true, Mods.None).Signal);
    }

    [Fact]
    public void Zusatztaste_waehlt_anderen_Modus_und_darf_zuerst_losgelassen_werden()
    {
        Assert.Equal(Mode.Calm, _m.Key(F8, true, Mods.Ctrl).Mode);
        Assert.Equal(new(HotkeySignal.Up, Mode.Calm, true), _m.Key(F8, false, Mods.None));
    }

    [Fact]
    public void Fremde_Kombination_bleibt_unberuehrt()
    {
        Assert.Equal(default, _m.Key(F8, true, Mods.Alt));
        Assert.Equal(default, _m.Key(F8, false, Mods.Alt));
        Assert.Equal(default, _m.Key(A, true, Mods.None));
    }

    [Fact]
    public void Esc_nur_waehrend_der_Aufnahme()
    {
        Assert.False(_m.Key(Esc, true, Mods.None).Swallow);
        _m.Key(Esc, false, Mods.None);
        _m.Key(F8, true, Mods.None);
        _m.CancelArmed = true;
        Assert.Equal(HotkeySignal.Cancel, _m.Key(Esc, true, Mods.None).Signal);
        _m.CancelArmed = false;
        Assert.True(_m.Key(Esc, false, Mods.None).Swallow);
        // F8 wird nach dem Abbruch losgelassen: kein zweites Signal, aber verschluckt.
        Assert.Equal(new(HotkeySignal.None, default, true), _m.Key(F8, false, Mods.None));
    }

    [Fact]
    public void Maustaste()
    {
        _m.Bindings = new Dictionary<Mode, Hotkey> { [Mode.Improve] = new(Mods.None, 0, 4) };
        Assert.Equal(new(HotkeySignal.Down, Mode.Improve, true), _m.Mouse(4, true));
        Assert.Equal(new(HotkeySignal.Up, Mode.Improve, true), _m.Mouse(4, false));
        Assert.Equal(default, _m.Mouse(3, true));
    }

    [Fact]
    public void Schreibtasten_brauchen_Zusatztaste()
    {
        Assert.False(new Hotkey(Mods.None, A).IsValid);
        Assert.False(new Hotkey(Mods.Shift, A).IsValid);
        Assert.True(new Hotkey(Mods.Ctrl, A).IsValid);
        Assert.False(new Hotkey(Mods.Ctrl, 0xA2).IsValid);
        Assert.All(ModeInfo.All, m => Assert.True(Hotkey.Default(m).IsValid));
        Assert.Equal("Win + Leertaste", Hotkey.Default(Mode.Emoji).ToString());
    }
}

public class ClientTests
{
    private sealed class Fake(params (int Status, string Body)[] script) : HttpMessageHandler
    {
        private readonly Queue<(int, string)> _script = new(script);
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct));
            var (status, body) = _script.Dequeue();
            if (status == 0) throw new HttpRequestException("weg");
            return new((HttpStatusCode)status) { Content = new StringContent(body) };
        }
    }

    private static OpenAIClient Client(Fake fake) => new(fake, [TimeSpan.Zero, TimeSpan.Zero]);

    [Fact]
    public async Task Diktat_mit_aktuellem_Modell()
    {
        var fake = new Fake((200, """{"text":" Hallo Welt "}"""));
        Assert.Equal("Hallo Welt", await Client(fake).TranscribeAsync("k", [1, 2], "de", ["Wohnberger", "<x>"]));
        Assert.Contains("gpt-transcribe", fake.Requests[0]);
        Assert.Contains("name=\"languages[]\"", fake.Requests[0]);
        Assert.Contains("name=\"keywords[]\"", fake.Requests[0]);
        Assert.Contains("filename=\"audio.wav\"", fake.Requests[0]);
        Assert.DoesNotContain("<x>", fake.Requests[0]);
    }

    [Fact]
    public async Task Rueckfall_auf_altes_Modell()
    {
        var fake = new Fake((400, "{}"), (404, "{}"), (200, """{"text":"alt"}"""));
        Assert.Equal("alt", await Client(fake).TranscribeAsync("k", [1], "de", ["Begriff"]));
        Assert.DoesNotContain("keywords", fake.Requests[1]);
        Assert.Contains("whisper-1", fake.Requests[2]);
    }

    [Fact]
    public async Task Netzaussetzer_wird_ueberbrueckt()
    {
        var fake = new Fake((0, ""), (503, ""), (200, """{"text":"da"}"""));
        Assert.Equal("da", await Client(fake).TranscribeAsync("k", [1], "de", []));
    }

    [Fact]
    public async Task Verstaendliche_Fehler()
    {
        var quota = await Assert.ThrowsAsync<OpenAIException>(() =>
            Client(new((429, """{"error":{"code":"insufficient_quota"}}"""))).TranscribeAsync("k", [1], "de", []));
        Assert.Contains("Guthaben", quota.Message);
        var key = await Assert.ThrowsAsync<OpenAIException>(() => Client(new((401, "{}"))).CheckKeyAsync("k"));
        Assert.Contains("API-Key", key.Message);
        await Assert.ThrowsAsync<OpenAIException>(() => Client(new((0, ""), (0, ""), (0, ""))).CheckKeyAsync("k"));
    }

    [Fact]
    public async Task Umformulieren()
    {
        const string ok = """{"choices":[{"message":{"content":" Fein "}}]}""";
        var fake = new Fake((200, ok));
        Assert.Equal("Fein", await Client(fake).RewriteAsync("k", "s", "t"));
        Assert.Contains("\"reasoning_effort\":\"none\"", fake.Requests[0]);
        Assert.DoesNotContain("temperature", fake.Requests[0]);

        fake = new Fake((404, "{}"), (200, ok));
        Assert.Equal("Fein", await Client(fake).RewriteAsync("k", "s", "t"));
        Assert.DoesNotContain("reasoning_effort", fake.Requests[1]);
    }
}

public class StoreTests
{
    [Fact]
    public void Einstellungen_ueberleben_Speichern_und_defekte_Datei()
    {
        var path = Path.Combine(Directory.CreateTempSubdirectory().FullName, "settings.json");
        var settings = new AppSettings { Tone = Tone.Formal, CustomTerms = ["Upina"] };
        settings.Hotkeys[Mode.Emoji] = new(Mods.None, 0, 5);
        JsonStore.WriteAtomic(path, JsonStore.Serialize(settings));
        var loaded = JsonStore.Load<AppSettings>(path);
        Assert.Equal(Tone.Formal, loaded.Tone);
        Assert.Equal(new Hotkey(Mods.None, 0, 5), loaded.HotkeyFor(Mode.Emoji));
        Assert.Equal(Hotkey.Default(Mode.Calm), loaded.HotkeyFor(Mode.Calm));

        File.WriteAllText(path, "{kaputt");
        Assert.Equal("de", JsonStore.Load<AppSettings>(path).Language);
        Assert.True(File.Exists(path + ".defekt"));
    }

    [Fact]
    public void Verlauf_ist_begrenzt()
    {
        var list = new List<HistoryEntry>();
        for (var i = 0; i < 130; i++) History.Add(list, new(DateTime.Now, Mode.Dictation, $"t{i}"));
        History.Add(list, new(DateTime.Now, Mode.Dictation, "  "));
        Assert.Equal(100, list.Count);
        Assert.Equal("t129", list[0].Text);
    }

    [Fact]
    public void Artefakte()
    {
        Assert.True(Quality.IsLikelyArtifact("...", TimeSpan.FromSeconds(3)));
        Assert.True(Quality.IsLikelyArtifact("Vielen Dank fürs Zuschauen und bis bald", TimeSpan.FromSeconds(0.4)));
        Assert.False(Quality.IsLikelyArtifact("Ja", TimeSpan.FromSeconds(0.4)));
    }

    [Fact]
    public void VirtuellesStandardmikrofonWeichtEinemEchten()
    {
        const string oculus = "Headset Microphone (Oculus Virtual Audio Device)";
        string[] devices = ["Headset Microphone (Oculus Virt", "Mikrofon (Steam Streaming Micro", "Kopfhörer (AirPods von Dieter H"];
        Assert.Equal(2, Microphones.Choose(devices, "", oculus));
        Assert.Equal(0, Microphones.Choose(devices, devices[0], oculus));      // ausdrücklich gewählt
        Assert.Equal(2, Microphones.Choose(devices, "Abgezogen", oculus));
        Assert.Equal(-1, Microphones.Choose(devices, "", "Mikrofon (Realtek(R) Audio)"));
        Assert.Equal(-1, Microphones.Choose(devices[..2], "", oculus));        // kein echtes da
    }

    [Fact]
    public void StilleWirdErkannt()
    {
        Assert.True(Wav.IsSilent(new byte[3200]));
        var pcm = new byte[3200];
        BitConverter.GetBytes((short)-300).CopyTo(pcm, 1000);
        Assert.False(Wav.IsSilent(pcm));
        BitConverter.GetBytes(short.MinValue).CopyTo(pcm, 1000);
        Assert.False(Wav.IsSilent(pcm));
    }

    [Fact]
    public void SondertastenSindErlaubtSchreibtastenNicht()
    {
        Assert.True(new Hotkey(Mods.None, 0xB3).IsValid);
        Assert.False(new Hotkey(Mods.None, 0x41).IsValid);
    }
}

public class OutputMuterTests
{
    private sealed class FakeOutput(string id = "radio", bool bluetooth = false) : IOutput
    {
        public readonly List<string> Events = [];
        private bool _muted;
        private float _volume = 0.6f;
        public string Id => id;
        public bool Bluetooth => bluetooth;
        public bool Playing { get; init; }
        public bool Muted { get => _muted; set { _muted = value; Events.Add(value ? "stumm" : "laut"); } }
        public float Volume { get => _volume; set { _volume = value; Events.Add(value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)); } }
    }

    private sealed class FakePlayers(List<string>? events = null, bool broken = false) : IPlayers
    {
        public Task PauseAsync() => Add("pause");
        public Task ResumeAsync() => Add("weiter");
        private Task Add(string name)
        {
            events?.Add(name);
            return broken ? Task.FromException(new InvalidOperationException()) : Task.CompletedTask;
        }
    }

    private static OutputMuter Muter(IEnumerable<IOutput> outputs, int pauseMs = 0, int stepMs = 2, IPlayers? players = null,
        Dictionary<string, float>? held = null, Action<Dictionary<string, float>>? save = null) =>
        new(action => { foreach (var o in outputs.ToList()) action(o); }, players ?? new FakePlayers(), _ => { },
            TimeSpan.FromMilliseconds(pauseMs), TimeSpan.FromMilliseconds(stepMs), held, save);

    [Fact]
    public async Task Musik_kommt_leise_zurueck_und_endet_bei_alter_Lautstaerke()
    {
        FakeOutput radio = new(), game = new("spiel") { Volume = 0.3f };
        var muter = Muter([radio, game]);
        await muter.MuteAsync();
        Assert.True(radio.Muted && game.Muted);
        await muter.RestoreAsync();
        Assert.Equal(["stumm", "0.00", "laut", "0.05"], radio.Events.Take(4));
        Assert.False(radio.Muted || game.Muted);
        Assert.Equal(0.6f, radio.Volume, 3);
        Assert.Equal(0.3f, game.Volume, 3);
    }

    [Fact]
    public async Task Musik_blendet_aus_haelt_an_und_laeuft_weiter()
    {
        var radio = new FakeOutput { Playing = true };
        radio.Events.Clear();
        var muter = Muter([radio], players: new FakePlayers(radio.Events));
        await muter.MuteAsync();
        Assert.Equal(["0.45", "0.30", "0.15", "stumm", "pause"], radio.Events);
        radio.Events.Clear();
        await muter.RestoreAsync();
        Assert.Equal(["weiter", "0.00", "laut", "0.05"], radio.Events.Take(4));
        Assert.Equal(0.6f, radio.Volume, 3);
    }

    [Fact]
    public async Task Nur_laufende_Musik_ueber_Bluetooth_braucht_Zeit_zum_Ausklingen()
    {
        Assert.True(await Muter([new FakeOutput(bluetooth: true) { Playing = true }]).MuteAsync());
        Assert.False(await Muter([new FakeOutput(bluetooth: true)]).MuteAsync());
        Assert.False(await Muter([new FakeOutput { Playing = true }]).MuteAsync());
    }

    [Fact]
    public async Task Bluetooth_bleibt_stumm_bis_der_Wechsel_vorbei_ist()
    {
        var radio = new FakeOutput(bluetooth: true);
        var muter = Muter([radio], pauseMs: 300, stepMs: 10);
        await muter.MuteAsync();
        var restore = muter.RestoreAsync();
        await Task.Delay(50);
        Assert.True(radio.Muted);
        await restore;
        Assert.False(radio.Muted);
        Assert.Equal(0.6f, radio.Volume, 3);
    }

    [Fact]
    public async Task Neues_Diktat_beim_Einblenden_merkt_sich_die_alte_Lautstaerke()
    {
        var radio = new FakeOutput();
        var muter = Muter([radio], stepMs: 40);
        await muter.MuteAsync();
        var restore = muter.RestoreAsync();
        await Task.Delay(100);
        await muter.MuteAsync();
        await restore;
        Assert.True(radio.Muted);
        Assert.True(radio.Volume < 0.6f);
        await muter.RestoreAsync();
        Assert.False(radio.Muted);
        Assert.Equal(0.6f, radio.Volume, 3);
    }

    [Fact]
    public async Task Selbst_stumm_geschaltet_bleibt_stumm()
    {
        var radio = new FakeOutput { Muted = true };
        var muter = Muter([radio]);
        await muter.MuteAsync();
        await muter.RestoreAsync();
        Assert.True(radio.Muted);
        Assert.Equal(0.6f, radio.Volume, 3);
    }

    [Fact]
    public async Task Moduswechsel_mit_neuem_Ton_bleibt_stumm_und_kommt_zurueck()
    {
        FakeOutput stereo = new("radio|stereo", true), phone = new("radio|telefon", true) { Volume = 1 };
        List<IOutput> outputs = [stereo];
        var muter = Muter(outputs);
        await muter.MuteAsync();
        outputs.Add(phone);
        stereo.Muted = false; // Der Wechsel hebt die Stummschaltung auf
        muter.Refresh();
        Assert.True(stereo.Muted && phone.Muted);
        await muter.RestoreAsync();
        Assert.False(stereo.Muted || phone.Muted);
        Assert.Equal(0.6f, stereo.Volume, 3);
        Assert.Equal(1f, phone.Volume, 3);
    }

    [Fact]
    public async Task Beendetes_Programm_bleibt_vorgemerkt_auch_ueber_einen_Neustart()
    {
        Dictionary<string, float> saved = [];
        var radio = new FakeOutput();
        List<IOutput> outputs = [radio];
        var muter = Muter(outputs, save: held => saved = new(held));
        await muter.MuteAsync();
        outputs.Clear();
        await muter.RestoreAsync();
        Assert.Equal(0.6f, saved["radio"], 3);

        outputs.Add(radio); // startet stumm, so merkt es sich Windows
        Muter(outputs, held: new(saved), save: held => saved = new(held)).RestoreNow();
        Assert.False(radio.Muted);
        Assert.Empty(saved);
    }

    [Fact]
    public async Task Fehlendes_Geraet_stoert_nicht()
    {
        var none = new OutputMuter(_ => throw new InvalidOperationException(), new FakePlayers(broken: true), _ => { }, default, default);
        await none.MuteAsync();
        none.Refresh();
        await none.RestoreAsync();
        none.RestoreNow();
    }
}
