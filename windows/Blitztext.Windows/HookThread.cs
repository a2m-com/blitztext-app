using System.Runtime.InteropServices;
using Blitztext.Core;

namespace Blitztext.Windows;

/// <summary>
/// Globale Tasten und Maustasten. Eigener Thread, weil Windows einen Hook abhängt,
/// der wegen einer beschäftigten Oberfläche zu langsam antwortet.
/// </summary>
internal sealed class HookThread : IDisposable
{
    private readonly HotkeyMatcher _matcher = new();
    private readonly SynchronizationContext _ui;
    private readonly Action<HotkeySignal, Mode> _onSignal;
    private readonly Native.HookProc _keyProc, _mouseProc; // halten die Delegates am Leben
    private readonly ManualResetEventSlim _ready = new();
    private SynchronizationContext _thread = null!;
    private nint _keyHook, _mouseHook;
    private volatile Action<Hotkey?>? _capture;
    private Mods _captureMods;

    public HookThread(SynchronizationContext ui, Action<HotkeySignal, Mode> onSignal)
    {
        (_ui, _onSignal, _keyProc, _mouseProc) = (ui, onSignal, OnKey, OnMouse);
        var thread = new Thread(Run) { IsBackground = true, Name = "Tasten" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        _ready.Wait();
    }

    public bool CancelArmed { set => _matcher.CancelArmed = value; }

    public void SetBindings(IReadOnlyDictionary<Mode, Hotkey> bindings)
    {
        _matcher.Bindings = bindings;
        _thread.Post(_ => UpdateMouseHook(), null);
    }

    /// <summary>Nimmt die nächste Taste als neue Belegung auf. Esc liefert null.</summary>
    public void Capture(Action<Hotkey?>? callback)
    {
        _capture = callback;
        _thread.Post(_ => { _captureMods = Mods.None; UpdateMouseHook(); }, null);
    }

    /// <summary>Nach Sperren oder Ruhezustand fehlen Loslass-Ereignisse und manchmal der Hook selbst.</summary>
    public void Restart() => _thread.Post(_ =>
    {
        Remove(ref _keyHook);
        Remove(ref _mouseHook);
        _matcher.Reset();
        Install();
    }, null);

    public void Dispose() => _thread.Send(_ =>
    {
        Remove(ref _keyHook);
        Remove(ref _mouseHook);
        Application.ExitThread();
    }, null);

    private void Run()
    {
        _thread = new WindowsFormsSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(_thread);
        Install();
        _ready.Set();
        Application.Run();
    }

    private void Install()
    {
        _keyHook = Native.SetWindowsHookEx(13, _keyProc, Native.GetModuleHandle(null), 0);
        UpdateMouseHook();
    }

    /// <summary>Der Maus-Hook läuft nur, wenn eine Maustaste belegt ist oder belegt wird.</summary>
    private void UpdateMouseHook()
    {
        var needed = _capture is not null || _matcher.Bindings.Values.Any(b => b.MouseButton > 0);
        if (needed && _mouseHook == 0)
            _mouseHook = Native.SetWindowsHookEx(14, _mouseProc, Native.GetModuleHandle(null), 0);
        else if (!needed)
            Remove(ref _mouseHook);
    }

    private static void Remove(ref nint hook)
    {
        if (hook != 0) Native.UnhookWindowsHookEx(hook);
        hook = 0;
    }

    private nint OnKey(int code, nint message, nint data)
    {
        if (code == 0)
        {
            var info = Marshal.PtrToStructure<Native.KeyInfo>(data);
            var down = message is 0x100 or 0x104;
            if (info.Extra != Native.OwnInput)
            {
                if (_capture is not null && down && !Hotkey.IsModifier(info.Vk))
                {
                    FinishCapture(info.Vk == 0x1B ? null : new Hotkey(Native.CurrentMods(), info.Vk));
                    return 1;
                }
                if (_capture is not null && Hotkey.IsModifier(info.Vk))
                {
                    var combination = new Hotkey(_captureMods, 0);
                    if (down)
                    {
                        _captureMods |= Hotkey.ModOf(info.Vk) | Native.CurrentMods();
                        if (new Hotkey(_captureMods, 0).IsModifierOnly) MaskModifiers();
                    }
                    else if (combination.IsModifierOnly) FinishCapture(combination);
                    else _captureMods = Mods.None;
                }
                if (_capture is null && Handle(_matcher.Key(info.Vk, down, Native.CurrentMods()))) return 1;
            }
        }
        return Native.CallNextHookEx(0, code, message, data);
    }

    private nint OnMouse(int code, nint message, nint data)
    {
        if (code == 0 && message is 0x207 or 0x208 or 0x20B or 0x20C)
        {
            var info = Marshal.PtrToStructure<Native.MouseInfo>(data);
            var button = message is 0x207 or 0x208 ? 3 : 3 + (info.Data >> 16);
            var down = message is 0x207 or 0x20B;
            if (_capture is not null && down)
            {
                FinishCapture(new Hotkey(Mods.None, 0, button));
                return 1;
            }
            if (_capture is null && Handle(_matcher.Mouse(button, down))) return 1;
        }
        return Native.CallNextHookEx(0, code, message, data);
    }

    private void FinishCapture(Hotkey? hotkey)
    {
        var callback = _capture;
        _capture = null;
        _thread.Post(_ => UpdateMouseHook(), null);
        _ui.Post(_ => callback?.Invoke(hotkey), null);
    }

    /// <summary>Unbelegte Taste dazwischen: Sonst öffnet das Loslassen von Win das Startmenü und das von Alt die Menüleiste.</summary>
    private void MaskModifiers() => _thread.Post(_ => Native.SendKeys([(0xE8, true), (0xE8, false)], Native.OwnInput), null);

    private bool Handle(HotkeyResult result)
    {
        if (result.Signal == HotkeySignal.Down && _matcher.Bindings.TryGetValue(result.Mode, out var key) && (key.Mods & (Mods.Win | Mods.Alt)) != 0) MaskModifiers();
        if (result.Signal != HotkeySignal.None) _ui.Post(_ => _onSignal(result.Signal, result.Mode), null);
        return result.Swallow;
    }
}
