using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Blitztext.Core;

namespace Blitztext.Windows;

internal static class Native
{
    /// <summary>Kennzeichnet eigene Tastendrücke, damit der Hook sie nicht auswertet.</summary>
    public static readonly nint OwnInput = 0x424C54;

    public delegate nint HookProc(int code, nint wParam, nint lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct KeyInfo { public int Vk, Scan, Flags, Time; public nint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MouseInfo { public int X, Y, Data, Flags, Time; public nint Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyInput { public ushort Vk, Scan; public uint Flags, Time; public nint Extra; }

    // 40 Byte auf 64 Bit: Typ, dann ab Byte 8 die Tastendaten.
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input { [FieldOffset(0)] public uint Type; [FieldOffset(8)] public KeyInput Key; }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")]
    public static extern bool UnhookWindowsHookEx(nint hook);
    [DllImport("user32.dll")]
    public static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern nint GetModuleHandle(string? name);
    [DllImport("user32.dll")]
    public static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    public static extern bool SetForegroundWindow(nint window);
    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    public static bool IsDown(int vk) => (GetAsyncKeyState(vk) & 0x8000) != 0;

    public static Mods CurrentMods() =>
        (IsDown(0x11) ? Mods.Ctrl : 0) | (IsDown(0x12) ? Mods.Alt : 0) |
        (IsDown(0x10) ? Mods.Shift : 0) | (IsDown(0x5B) || IsDown(0x5C) ? Mods.Win : 0);

    /// <summary>Strg+V. Noch gehaltene Zusatztasten werden vorher gelöst, sonst käme z. B. Strg+Umschalt+V an.</summary>
    public static bool SendPaste()
    {
        var keys = new List<(int Vk, bool Down)>();
        foreach (var vk in new[] { 0xA0, 0xA1, 0xA4, 0xA5, 0x5B, 0x5C })
            if (IsDown(vk)) keys.Add((vk, false));
        keys.AddRange([(0xA2, true), (0x56, true), (0x56, false), (0xA2, false)]);
        return SendKeys(keys, OwnInput);
    }

    public static bool SendKeys(IReadOnlyList<(int Vk, bool Down)> keys, nint marker)
    {
        var inputs = keys.Select(k => new Input
        {
            Type = 1,
            Key = new KeyInput
            {
                Vk = (ushort)k.Vk,
                // Rechte Strg/Alt und die Win-Tasten sind "erweiterte" Tasten.
                Flags = (k.Down ? 0u : 2u) | (k.Vk is 0xA3 or 0xA5 or 0x5B or 0x5C ? 1u : 0u),
                Extra = marker,
            },
        }).ToArray();
        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<Input>()) == inputs.Length;
    }
}

/// <summary>API-Key in der Windows-Anmeldeinformationsverwaltung, nur für diesen Benutzer lesbar.</summary>
internal sealed class KeyStore(string target = "Blitztext/OpenAI")
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int BlobSize;
        public nint Blob;
        public int Persist, AttributeCount;
        public nint Attributes;
        public string? TargetAlias;
        public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, int flags);
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out nint credential);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint buffer);

    public string? Load()
    {
        if (!CredRead(target, 1, 0, out var pointer)) return null;
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(pointer);
            if (credential.BlobSize == 0) return null;
            var bytes = new byte[credential.BlobSize];
            Marshal.Copy(credential.Blob, bytes, 0, bytes.Length);
            return Encoding.UTF8.GetString(bytes);
        }
        finally { CredFree(pointer); }
    }

    public void Save(string key)
    {
        var bytes = Encoding.UTF8.GetBytes(key);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new Credential
            {
                Type = 1, TargetName = target, UserName = "OpenAI", Blob = blob, BlobSize = bytes.Length,
                Persist = 2, // bleibt nach dem Abmelden, wandert nicht auf andere PCs
            };
            if (!CredWrite(ref credential, 0)) throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(blob); }
    }

    public void Delete() => CredDelete(target, 1, 0);
}
