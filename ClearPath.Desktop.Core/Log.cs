namespace ClearPath.Desktop.Core;

/// <summary>A small append-only log in the user's local app data folder. Failures to write are ignored.</summary>
public static class Log
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly Lock Gate = new();

    /// <summary>
    /// This user's own ClearPath folder: the log, the device token and the small markers. On macOS it is named
    /// outright, because what .NET calls "local application data" there has moved between versions.
    /// </summary>
    public static string Folder { get; } = OperatingSystem.IsMacOS()
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Application Support", "ClearPath")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClearPath");

    public static string FilePath { get; } = Path.Combine(Folder, "ClearPath.log");

    /// <summary>Turned off by the tests, so running them never writes to the real log.</summary>
    internal static bool Enabled { get; set; } = true;

    public static void Info(string message) => Write("INFO", message);

    public static void Error(string message, Exception? exception = null) =>
        Write("ERROR", exception is null ? message : $"{message}: {exception.GetType().Name}: {exception.Message}");

    private static void Write(string level, string message)
    {
        if (!Enabled) return;
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Folder);
                var file = new FileInfo(FilePath);
                // Keep one previous file so the log cannot grow without limit.
                if (file.Exists && file.Length > MaxBytes) File.Move(FilePath, FilePath + ".1", overwrite: true);
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {level} {message}{Environment.NewLine}");
            }
        }
        catch (Exception)
        {
            // Logging must never take the app down.
        }
    }
}
