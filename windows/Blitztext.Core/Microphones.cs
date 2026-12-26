namespace Blitztext.Core;

public static class Microphones
{
    // Diese Geräte legen Programme an. Ohne laufende Brille oder Übertragung liefern sie nur Stille.
    private static readonly string[] VirtualNames =
        ["oculus", "steam streaming", "virtual", "vb-audio", "cable output", "voicemeeter", "stereomix", "stereo mix"];

    public static bool IsVirtual(string name) => VirtualNames.Any(v => name.Contains(v, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Nummer des Mikrofons, -1 = Standardgerät. Ist das Standardgerät nur virtuell, gewinnt ein echtes.
    /// Ein ausdrücklich gewähltes Mikrofon wird nie ersetzt, solange es da ist.
    /// </summary>
    public static int Choose(IReadOnlyList<string> devices, string wanted, string standard)
    {
        for (var i = 0; i < devices.Count; i++)
            if (wanted.Length > 0 && devices[i] == wanted) return i;
        if (!IsVirtual(standard)) return -1;
        for (var i = 0; i < devices.Count; i++)
            if (!IsVirtual(devices[i])) return i;
        return -1;
    }
}
