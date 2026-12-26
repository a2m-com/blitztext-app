namespace Blitztext.Windows;

/// <summary>Kleines Protokoll zur Fehlersuche. Enthält nie gesprochenen Text und nie den API-Key.</summary>
internal static class Log
{
    private const long MaxBytes = 200_000;
    private static readonly object Lock = new();
    private static string? _path;

    public static void Open(string folder) => _path = Path.Combine(folder, "protokoll.txt");

    public static void Write(string message)
    {
        if (_path is not { } path) return;
        try
        {
            lock (Lock)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                if (File.Exists(path) && new FileInfo(path).Length > MaxBytes) File.Move(path, path + ".alt", overwrite: true);
                File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
