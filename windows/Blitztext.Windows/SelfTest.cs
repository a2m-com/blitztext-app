using System.Drawing.Imaging;
using System.Net;
using Blitztext.Core;

namespace Blitztext.Windows;

/// <summary>
/// Prüft die fertige EXE auf einem echten Windows: Tasten, Einfügen, Schlüsselspeicher, Fenster.
/// OpenAI und Mikrofon sind nachgestellt, eigene Daten werden nicht angefasst.
/// </summary>
internal static class SelfTest
{
    private sealed class FakeRecorder : IRecorder
    {
        public static bool Silent;
        public float Level => 0.6f;
        public string Device => "Testmikrofon";
        public void Start(string microphone) { }
        public Task<byte[]> StopAsync() => Task.FromResult(Enumerable.Repeat((byte)(Silent ? 0 : 8), Wav.BytesPerSecond * 2).ToArray());
        public void Dispose() { }
    }

    private sealed class FakeOpenAI : HttpMessageHandler
    {
        public string Transcript = "";
        public HttpStatusCode RewriteStatus = HttpStatusCode.OK;
        public HttpStatusCode TranscribeStatus = HttpStatusCode.OK;
        public int DelayMs;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var transcript = Transcript;
            await Task.Delay(DelayMs, ct);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("transcriptions"))
                return new(TranscribeStatus) { Content = new StringContent(System.Text.Json.JsonSerializer.Serialize(new { text = transcript })) };
            if (path.EndsWith("completions"))
                return new(RewriteStatus) { Content = new StringContent("""{"choices":[{"message":{"content":"Freundlich formuliert."}}]}""") };
            return new(HttpStatusCode.OK) { Content = new StringContent("{}") };
        }
    }

    private const int F8 = 0x77, Ctrl = 0xA2, Esc = 0x1B;

    public static int Run(string output)
    {
        Directory.CreateDirectory(output);
        var log = new StreamWriter(Path.Combine(output, "ergebnis.txt")) { AutoFlush = true };
        var failed = 0;
        void Check(string name, bool ok) { log.WriteLine((ok ? "OK      " : "FEHLER  ") + name); if (!ok) failed++; }

        var data = Path.Combine(output, "daten");
        var keys = new KeyStore("Blitztext/Selbsttest");
        var fake = new FakeOpenAI();
        var app = new AppServices(data, keys, new OpenAIClient(fake, []), () => new FakeRecorder());

        async Task Script()
        {
            try
            {
                keys.Delete();
                Check("Ohne Key ist nichts gespeichert", !app.HasKey);
                await app.CheckAndSaveKeyAsync("test-wert-äöü");
                Check("Key lässt sich speichern und lesen", keys.Load() == "test-wert-äöü");

                using var form = new Form { Text = "Zielfenster", Width = 500, Height = 300, TopMost = true };
                var box = new TextBox { Multiline = true, Dock = DockStyle.Fill };
                form.Controls.Add(box);
                form.Show();
                form.Activate();
                Native.SetForegroundWindow(form.Handle);
                box.Focus();
                await Task.Delay(500);
                Check("Zielfenster ist vorn", Native.GetForegroundWindow() == form.Handle);

                fake.Transcript = "Hallo Welt, schöne Grüße 😀";
                Press(F8, true);
                await Task.Delay(400);
                Check("Taste startet die Aufnahme", app.Dictation.IsRecording);
                Shot(app.Pill, output, "anzeige-aufnahme");
                Check("Anzeige nimmt den Fokus nicht weg", Native.GetForegroundWindow() == form.Handle);
                Check("Anzeige bleibt trotzdem sichtbar vorn", app.Pill.Visible);
                Press(F8, false);
                await Task.Delay(900);
                Check("Diktat wird eingefügt", box.Text == fake.Transcript);
                Check("Text bleibt in der Zwischenablage", Clipboard.GetText() == fake.Transcript);
                Check("Diktat steht im Verlauf", app.History.Count == 1 && app.History[0].Text == fake.Transcript);

                box.Clear();
                Press(Ctrl, true); Press(F8, true);
                await Task.Delay(300);
                Press(F8, false); Press(Ctrl, false);
                await Task.Delay(900);
                Check("Strg + F8 formuliert um", box.Text == "Freundlich formuliert.");

                box.Clear();
                Press(F8, true);
                await Task.Delay(200);
                Press(Esc, true); Press(Esc, false);
                await Task.Delay(100);
                Press(F8, false);
                await Task.Delay(600);
                Check("Esc verwirft die Aufnahme", box.Text == "" && !app.Dictation.IsRecording);

                // Zweites Diktat, während das erste noch verarbeitet wird.
                fake.DelayMs = 700;
                fake.Transcript = "Eins. ";
                await Tap();
                await Task.Delay(150);
                fake.Transcript = "Zwei.";
                await Tap();
                await Task.Delay(1500);
                Check("Zwei Diktate kommen vollständig und der Reihe nach an", box.Text == "Eins.Zwei.");
                fake.DelayMs = 0;

                box.Clear();
                fake.Transcript = "Mein Wortlaut";
                fake.RewriteStatus = HttpStatusCode.Unauthorized;
                Press(Ctrl, true); Press(F8, true);
                await Task.Delay(200);
                Press(F8, false); Press(Ctrl, false);
                await Task.Delay(700);
                Check("Scheitert das Umformulieren, bleibt der Wortlaut", box.Text == "" && Clipboard.GetText() == "Mein Wortlaut");
                Shot(app.Pill, output, "anzeige-fehler");

                fake.TranscribeStatus = HttpStatusCode.Unauthorized;
                await Tap();
                await Task.Delay(600);
                Check("Gescheiterte Aufnahme bleibt erhalten", app.Dictation.HasFailedRecording);
                fake.TranscribeStatus = HttpStatusCode.OK;
                fake.Transcript = "Doch noch angekommen";
                app.Dictation.RetryFailed();
                await Task.Delay(500);
                Check("Nochmal senden klappt", Clipboard.GetText() == "Doch noch angekommen" && !app.Dictation.HasFailedRecording);

                FakeRecorder.Silent = true;
                var before = app.History.Count;
                await Tap();
                await Task.Delay(500);
                Check("Stummes Mikrofon wird gemeldet statt gesendet", app.History.Count == before && !app.Dictation.HasFailedRecording);
                Shot(app.Pill, output, "anzeige-stumm");
                FakeRecorder.Silent = false;
                form.Close();

                app.Update(x => x.Tone = Tone.Casual);
                await Task.Delay(700);
                Check("Einstellungen werden gespeichert", JsonStore.Load<AppSettings>(Path.Combine(data, "settings.json")).Tone == Tone.Casual);
                Check("Verlauf ist auf der Platte verschlüsselt",
                    !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(data, "verlauf.dat"))).Contains("Hallo"));

                Hotkey? captured = null;
                app.CaptureHotkey(h => captured = h);
                await Task.Delay(100);
                Press(Ctrl, true); Press(0x4B, true); Press(0x4B, false); Press(Ctrl, false);
                await Task.Delay(200);
                Check("Neue Taste wird erkannt", captured == new Hotkey(Mods.Ctrl, 0x4B));

                var window = app.OpenWindow();
                for (var i = 0; i < window.Tabs.TabCount; i++)
                {
                    window.Tabs.SelectedIndex = i;
                    await Task.Delay(200);
                    Shot(window, output, "fenster-" + (i + 1));
                }
                window.Close();
                log.WriteLine("INFO    Mikrofontest: " + (await app.TestMicrophoneAsync()).Text);

                var muter = new OutputMuter();
                muter.Mute();
                muter.RestoreNow();
                Check("Stummschalten ohne Absturz", true);
                try { using var mic = new MicRecorder(); mic.Start(""); await Task.Delay(300); log.WriteLine($"INFO    Mikrofon: {(await mic.StopAsync()).Length} Byte"); }
                catch (Exception e) { log.WriteLine("INFO    Mikrofon: " + e.Message); }
            }
            catch (Exception e) { Check(e.ToString(), false); }
            finally
            {
                keys.Delete();
                log.WriteLine(failed == 0 ? "BESTANDEN" : $"{failed} FEHLER");
                log.Dispose();
                Application.ExitThread();
            }
        }

        var start = new System.Windows.Forms.Timer { Interval = 100 };
        start.Tick += (_, _) => { start.Stop(); _ = Script(); };
        start.Start();
        Application.Run(app);
        return failed == 0 ? 0 : 1;
    }

    private static async Task Tap()
    {
        Press(F8, true);
        await Task.Delay(150);
        Press(F8, false);
    }

    private static void Press(int vk, bool down) => Native.SendKeys([(vk, down)], 0);

    private static void Shot(Form form, string output, string name)
    {
        using var bitmap = new Bitmap(form.Width, form.Height);
        form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, form.Size));
        bitmap.Save(Path.Combine(output, name + ".png"), ImageFormat.Png);
    }
}
