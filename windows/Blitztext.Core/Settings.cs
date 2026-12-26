using System.Text.Json;
using System.Text.Json.Serialization;

namespace Blitztext.Core;

public enum Mode { Dictation, Improve, Calm, Emoji }
public enum HotkeyMode { Hold, Toggle }
public enum Tone { Formal, Neutral, Casual }
public enum EmojiDensity { Few, Medium, Many }

public static class ModeInfo
{
    public static readonly Mode[] All = [Mode.Dictation, Mode.Improve, Mode.Calm, Mode.Emoji];

    public static string Name(Mode mode) => mode switch
    {
        Mode.Dictation => "Blitztext",
        Mode.Improve => "Blitztext+",
        Mode.Calm => "Blitztext $%&!",
        _ => "Blitztext :)",
    };

    public static string Subtitle(Mode mode) => mode switch
    {
        Mode.Dictation => "Sprache rein. Text raus.",
        Mode.Improve => "Geschrieben sprechen.",
        Mode.Calm => "Frust rein. Entspannt raus.",
        _ => "Text rein. Emojis dazu.",
    };
}

public sealed class AppSettings
{
    public HotkeyMode HotkeyMode { get; set; } = HotkeyMode.Hold;
    public bool MuteWhileRecording { get; set; } = true;
    public bool HistoryEnabled { get; set; } = true;
    public string Language { get; set; } = "de";
    /// <summary>Name des Mikrofons. Leer = Standardgerät von Windows.</summary>
    public string Microphone { get; set; } = "";
    public List<string> CustomTerms { get; set; } = [];
    public Tone Tone { get; set; } = Tone.Neutral;
    public string Context { get; set; } = "";
    public string ImprovePrompt { get; set; } = "";
    public string CalmPrompt { get; set; } = "";
    public EmojiDensity EmojiDensity { get; set; } = EmojiDensity.Medium;
    public Dictionary<Mode, Hotkey> Hotkeys { get; set; } = [];

    public Hotkey HotkeyFor(Mode mode) =>
        Hotkeys.TryGetValue(mode, out var key) && key.IsValid ? key : Hotkey.Default(mode);

    public Dictionary<Mode, Hotkey> ResolvedHotkeys() => ModeInfo.All.ToDictionary(m => m, HotkeyFor);

    public AppSettings Clone() => JsonStore.Copy(this);
}

/// <summary>Kleine JSON-Dateien, in einem Zug geschrieben.</summary>
public static class JsonStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static byte[] Serialize<T>(T value) => JsonSerializer.SerializeToUtf8Bytes(value, Options);
    public static T? Deserialize<T>(byte[] data) => JsonSerializer.Deserialize<T>(data, Options);
    public static T Copy<T>(T value) => Deserialize<T>(Serialize(value))!;

    public static void WriteAtomic(string path, byte[] data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        File.WriteAllBytes(temp, data);
        File.Move(temp, path, overwrite: true);
    }

    public static T Load<T>(string path, Func<byte[], byte[]>? decode = null) where T : new()
    {
        if (!File.Exists(path)) return new T();
        try
        {
            var data = File.ReadAllBytes(path);
            return Deserialize<T>(decode is null ? data : decode(data)) ?? new T();
        }
        catch (Exception)
        {
            // Unlesbare Datei aufheben statt sie beim nächsten Speichern zu überschreiben.
            try { File.Copy(path, path + ".defekt", overwrite: true); } catch (IOException) { }
            return new T();
        }
    }
}

public sealed record HistoryEntry(DateTime Date, Mode Mode, string Text);

public static class History
{
    public const int MaxEntries = 100;

    public static void Add(List<HistoryEntry> entries, HistoryEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Text)) return;
        entries.Insert(0, entry);
        if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
    }
}
