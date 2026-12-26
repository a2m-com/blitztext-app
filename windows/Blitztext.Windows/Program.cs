using Blitztext.Core;

namespace Blitztext.Windows;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Wird vom Deinstallationsprogramm aufgerufen.
        if (args is ["--forget-key"]) { new KeyStore().Delete(); return 0; }

        ApplicationConfiguration.Initialize();
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        if (args is ["--selftest", var output]) return SelfTest.Run(output);

        // Ein zweiter Start öffnet nur das Fenster der laufenden App.
        using var mutex = new Mutex(true, "BlitztextApp", out var first);
        using var show = new EventWaitHandle(false, EventResetMode.AutoReset, "BlitztextShow");
        if (!first) { show.Set(); return 0; }

        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Blitztext");
        var app = new AppServices(folder, new KeyStore(), new OpenAIClient(), () => new MicRecorder());
        ThreadPool.RegisterWaitForSingleObject(show, (_, _) => app.Pill.BeginInvoke(() => { app.OpenWindow(); }), null, -1, false);
        if (!app.HasKey) app.OpenWindow();
        Application.Run(app);
        return 0;
    }
}
