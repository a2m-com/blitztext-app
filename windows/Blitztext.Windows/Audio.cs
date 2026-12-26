using Blitztext.Core;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Blitztext.Windows;

internal interface IRecorder : IDisposable
{
    float Level { get; }
    /// <summary>Name des Geräts, das wirklich aufnimmt.</summary>
    string Device { get; }
    /// <summary>Es kommt wirklich Ton an. Bluetooth-Mikrofone brauchen dafür ein bis zwei Sekunden.</summary>
    bool Ready { get; }
    void Start(string microphone);
    Task<byte[]> StopAsync();
}

/// <summary>Nimmt 16 kHz mono auf und behält die Aufnahme nur im Arbeitsspeicher.</summary>
internal sealed class MicRecorder : IRecorder
{
    private readonly MemoryStream _pcm = new();
    private readonly TaskCompletionSource _stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private WaveInEvent? _wave;
    private readonly System.Diagnostics.Stopwatch _clock = new();
    private volatile bool _ready;

    // Manche Geräte liefern in der Stille reine Nullen. Dann nicht ewig auf Rauschen warten.
    private static readonly TimeSpan MaxWarmUp = TimeSpan.FromSeconds(2.5);

    public bool Ready => _ready;

    public float Level { get; private set; }
    public string Device { get; private set; } = "Mikrofon";

    public static List<string> Devices() =>
        Enumerable.Range(0, WaveInEvent.DeviceCount).Select(i => WaveInEvent.GetCapabilities(i).ProductName).ToList();

    private static string StandardName()
    {
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
            return device.FriendlyName;
        }
        catch (Exception) { return ""; }
    }

    public void Start(string microphone)
    {
        _clock.Start();
        var devices = Devices();
        if (devices.Count == 0) throw new InvalidOperationException("Es ist kein Mikrofon angeschlossen.");
        var standard = StandardName();
        var number = Microphones.Choose(devices, microphone, standard);
        Device = number >= 0 ? devices[number] : standard.Length > 0 ? standard : "Standard-Mikrofon";
        _wave = new WaveInEvent
        {
            DeviceNumber = number,
            WaveFormat = new WaveFormat(16000, 16, 1),
            BufferMilliseconds = 50,
        };
        _wave.DataAvailable += (_, e) =>
        {
            lock (_pcm) _pcm.Write(e.Buffer, 0, e.BytesRecorded);
            long sum = 0;
            var sound = false;
            for (var i = 0; i + 1 < e.BytesRecorded; i += 2)
            {
                long sample = BitConverter.ToInt16(e.Buffer, i);
                sum += sample * sample;
                sound |= sample != 0;
            }
            if (!_ready && e.BytesRecorded > 0 && (sound || _clock.Elapsed > MaxWarmUp))
            {
                _ready = true;
                Log.Write($"Mikrofon bereit nach {_clock.Elapsed.TotalSeconds:0.0} s{(sound ? "" : " (noch ohne Ton)")}");
            }
            var rms = Math.Sqrt(sum / Math.Max(1.0, e.BytesRecorded / 2.0)) / 32768;
            Level = (float)Math.Clamp((20 * Math.Log10(rms + 1e-6) + 50) / 50, 0, 1);
        };
        _wave.RecordingStopped += (_, _) => _stopped.TrySetResult();
        _wave.StartRecording();
    }

    public async Task<byte[]> StopAsync()
    {
        _wave?.StopRecording();
        // Auf den letzten Puffer warten, sonst fehlt das Wortende. Bei abgezogenem Mikrofon nicht ewig.
        await Task.WhenAny(_stopped.Task, Task.Delay(1500));
        lock (_pcm) return _pcm.ToArray();
    }

    public void Dispose() => _wave?.Dispose();
}

/// <summary>Das Gerät, über das Windows gerade Musik abspielt.</summary>
internal sealed class WindowsOutput(MMDevice device) : IOutput
{
    private static readonly PropertyKey Enumerator = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 24);

    public static OutputMuter CreateMuter() =>
        new(Current, Log.Write, bluetoothPause: TimeSpan.FromSeconds(1.5), step: TimeSpan.FromMilliseconds(100));

    public static IOutput? Current()
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)
            ? new WindowsOutput(enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia))
            : null;
    }

    public string Id => device.ID;
    public bool Bluetooth { get; } = IsBluetooth(device);
    public bool Muted { get => device.AudioEndpointVolume.Mute; set => device.AudioEndpointVolume.Mute = value; }
    public float Volume
    {
        get => device.AudioEndpointVolume.MasterVolumeLevelScalar;
        set => device.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(value, 0, 1);
    }

    private static bool IsBluetooth(MMDevice device)
    {
        try { return device.Properties.Contains(Enumerator) && device.Properties[Enumerator].Value is string s && s.StartsWith("BTH", StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    public void Dispose() => device.Dispose();
}
