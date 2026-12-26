using System.Text.Json.Serialization;

namespace Blitztext.Core;

[Flags]
public enum Mods { None = 0, Ctrl = 1, Alt = 2, Shift = 4, Win = 8 }

/// <summary>Taste (mit oder ohne Zusatztasten) oder Maus-Zusatztaste (3 = Mitte, 4 und 5 = Seite).</summary>
public sealed record Hotkey(Mods Mods, int Key, int MouseButton = 0)
{
    private static readonly Dictionary<int, string> Names = new()
    {
        [0x13] = "Pause", [0x14] = "Feststelltaste", [0x20] = "Leertaste", [0x21] = "Bild auf",
        [0x22] = "Bild ab", [0x23] = "Ende", [0x24] = "Pos1", [0x25] = "Links", [0x26] = "Hoch",
        [0x27] = "Rechts", [0x28] = "Runter", [0x2C] = "Druck", [0x2D] = "Einfg", [0x2E] = "Entf",
        [0x5D] = "Menütaste", [0x91] = "Rollen", [0x08] = "Rücktaste", [0x09] = "Tab", [0x0D] = "Enter",
        [0xAD] = "Ton aus", [0xAE] = "Leiser", [0xAF] = "Lauter", [0xB0] = "Nächster Titel",
        [0xB1] = "Voriger Titel", [0xB2] = "Stopp", [0xB3] = "Wiedergabe/Pause",
    };

    [JsonIgnore]
    public bool IsValid => MouseButton is >= 3 and <= 5 || IsModifierOnly || (Key > 0 && !IsModifier(Key) && !NeedsModifier);

    /// <summary>
    /// Nur Zusatztasten halten, wie fn + Umschalt am Mac. Immer mit Windows-Taste: Strg + Alt wäre
    /// AltGr, und die übrigen Paare kommen beim normalen Arbeiten ständig vor.
    /// </summary>
    [JsonIgnore]
    public bool IsModifierOnly =>
        MouseButton == 0 && Key == 0 && Mods.HasFlag(Mods.Win) && Mods != Mods.Win;

    /// <summary>Schreibtasten ohne Strg, Alt oder Win würden beim Tippen ständig auslösen.</summary>
    [JsonIgnore]
    public bool NeedsModifier =>
        MouseButton == 0 && (Mods & (Mods.Ctrl | Mods.Alt | Mods.Win)) == 0 && !IsFreeKey(Key);

    private static bool IsFreeKey(int vk) =>
        vk is >= 0x70 and <= 0x87 or 0x13 or 0x91 or 0x5D or 0x2D or (>= 0xA6 and <= 0xB7); // zuletzt: Sondertasten

    public static bool IsModifier(int vk) => ModOf(vk) != Mods.None;

    public static Mods ModOf(int vk) => vk switch
    {
        0x10 or 0xA0 or 0xA1 => Mods.Shift,
        0x11 or 0xA2 or 0xA3 => Mods.Ctrl,
        0x12 or 0xA4 or 0xA5 => Mods.Alt,
        0x5B or 0x5C => Mods.Win,
        _ => Mods.None,
    };

    public static Hotkey Default(Mode mode) => mode switch
    {
        // Wie am Mac, nur mit der Windows-Taste statt fn. Die Fn-Taste meldet Windows den Programmen nicht.
        Mode.Dictation => new(Mods.Win | Mods.Shift, 0),
        Mode.Improve => new(Mods.Win | Mods.Ctrl, 0),
        Mode.Calm => new(Mods.Win | Mods.Alt, 0),
        _ => new(Mods.Ctrl, 0x78), // Strg + F9, für Cmd gibt es unter Windows keine Entsprechung
    };

    public override string ToString()
    {
        if (MouseButton > 0) return MouseButton == 3 ? "Mittlere Maustaste" : $"Maustaste {MouseButton}";
        var parts = new List<string>();
        if (Mods.HasFlag(Mods.Ctrl)) parts.Add("Strg");
        if (Mods.HasFlag(Mods.Alt)) parts.Add("Alt");
        if (Mods.HasFlag(Mods.Shift)) parts.Add("Umschalt");
        if (Mods.HasFlag(Mods.Win)) parts.Add("Win");
        if (Key > 0) parts.Add(KeyName(Key));
        return string.Join(" + ", parts);
    }

    private static string KeyName(int vk) => vk switch
    {
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => $"Num {vk - 0x60}",
        _ => Names.TryGetValue(vk, out var name) ? name : $"Taste {vk}",
    };
}

public enum HotkeySignal { None, Down, Up, Cancel }

public readonly record struct HotkeyResult(HotkeySignal Signal, Mode Mode, bool Swallow);

/// <summary>
/// Entscheidet, was ein Tastendruck bedeutet. Ohne Windows-Aufrufe, damit es prüfbar bleibt.
/// Wird nur vom Hook-Thread benutzt; <see cref="Bindings"/> und <see cref="CancelArmed"/> setzt die Oberfläche.
/// </summary>
public sealed class HotkeyMatcher
{
    private readonly HashSet<int> _swallowedKeys = [];
    private Mode? _activeMode;
    private int _activeKey;
    private Mods _activeMods; // nur bei reinen Zusatztasten
    private int _activeButton;

    public volatile IReadOnlyDictionary<Mode, Hotkey> Bindings = ModeInfo.All.ToDictionary(m => m, Hotkey.Default);
    /// <summary>Nur während einer Aufnahme fängt Blitztext Esc ab.</summary>
    public volatile bool CancelArmed;

    public HotkeyResult Key(int vk, bool down, Mods mods)
    {
        if (!down)
        {
            var swallow = _swallowedKeys.Remove(vk);
            if (_activeMode is { } held && (_activeMods & Hotkey.ModOf(vk)) != 0)
            {
                // Zusatztasten nie verschlucken, sonst hält Windows sie weiter für gedrückt.
                Release();
                return new(HotkeySignal.Up, held, swallow);
            }
            if (_activeMode is { } mode && _activeKey == vk)
            {
                Release();
                return new(HotkeySignal.Up, mode, swallow);
            }
            return new(HotkeySignal.None, default, swallow);
        }

        // Tastenwiederholung einer schon verschluckten Taste.
        if (_swallowedKeys.Contains(vk)) return new(HotkeySignal.None, default, true);

        if (vk == 0x1B && CancelArmed)
        {
            Release();
            _swallowedKeys.Add(vk);
            return new(HotkeySignal.Cancel, default, true);
        }

        var modifier = Hotkey.ModOf(vk);
        if (_activeMode is not null)
        {
            if (_activeMods == Mods.None || modifier != Mods.None) return default;
            // Es wird doch ein anderes Kürzel, z. B. Win + Umschalt + S: verwerfen und durchlassen.
            Release();
            return new(HotkeySignal.Cancel, default, false);
        }

        if (modifier != Mods.None)
        {
            if (mods.HasFlag(modifier)) return default; // Tastenwiederholung
            foreach (var (mode, key) in Bindings)
            {
                if (!key.IsModifierOnly || key.Mods != (mods | modifier)) continue;
                _activeMode = mode;
                _activeMods = key.Mods;
                return new(HotkeySignal.Down, mode, false);
            }
            return default;
        }

        foreach (var (mode, key) in Bindings)
        {
            if (key.MouseButton != 0 || key.Key != vk || key.Mods != mods) continue;
            _activeMode = mode;
            _activeKey = vk;
            _swallowedKeys.Add(vk);
            return new(HotkeySignal.Down, mode, true);
        }
        return default;
    }

    public HotkeyResult Mouse(int button, bool down)
    {
        if (!down)
        {
            if (_activeMode is { } mode && _activeButton == button)
            {
                Release();
                return new(HotkeySignal.Up, mode, true);
            }
            return default;
        }
        if (_activeMode is not null) return default;
        foreach (var (mode, key) in Bindings)
        {
            if (key.MouseButton != button || button == 0) continue;
            _activeMode = mode;
            _activeButton = button;
            return new(HotkeySignal.Down, mode, true);
        }
        return default;
    }

    public void Reset()
    {
        Release();
        _swallowedKeys.Clear();
        CancelArmed = false;
    }

    private void Release()
    {
        _activeMode = null;
        _activeKey = 0;
        _activeMods = Mods.None;
        _activeButton = 0;
    }
}
