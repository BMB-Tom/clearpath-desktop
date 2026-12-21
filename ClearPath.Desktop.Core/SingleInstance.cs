namespace ClearPath.Desktop.Core;

/// <summary>
/// Makes sure one person runs one copy. Each signed-in user gets their own, so a shared computer still gives everyone
/// the icon: on Windows the lock belongs to the Windows session, on macOS it is a file in the user's own folder.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    private Mutex? mutex;
    private FileStream? lockFile;

    private SingleInstance()
    {
    }

    /// <summary>Returns the lock to hold until the app exits, or null when another copy already holds it.</summary>
    public static SingleInstance? TryAcquire(string? lockFilePath = null)
    {
        var instance = new SingleInstance();
        if (OperatingSystem.IsWindows() && lockFilePath is null)
        {
            // "Local\" scopes the lock to this Windows session.
            instance.mutex = new Mutex(initiallyOwned: true, @"Local\ClearPath.Desktop.SingleInstance", out var isFirst);
            if (isFirst) return instance;
            instance.mutex.Dispose();
            return null;
        }
        try
        {
            var path = lockFilePath ?? Path.Combine(Log.Folder, "instance.lock");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            instance.lockFile = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            return instance;
        }
        catch (IOException)
        {
            return null; // held by the copy that is already running
        }
        catch (UnauthorizedAccessException exception)
        {
            // The folder cannot be written: better to run than to refuse to start.
            Log.Error("The single-instance lock could not be created", exception);
            return instance;
        }
    }

    public void Dispose()
    {
        try
        {
            mutex?.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Not owned by this thread; the handle is closed below either way.
        }
        mutex?.Dispose();
        mutex = null;
        lockFile?.Dispose();
        lockFile = null;
    }
}
