namespace ClearPath.Desktop.Core;

/// <summary>
/// Records a video of the screen for a support ticket. Each edition supplies its own: Windows encodes pictures of the
/// screen as an MP4, macOS uses the system's screencapture tool.
/// </summary>
public interface IScreenRecorder
{
    /// <summary>Begins recording. Throws if the screen cannot be recorded.</summary>
    void Start();

    /// <summary>
    /// Completes when nothing more is being recorded: after a stop, or when the recorder ended by itself because it
    /// reached <see cref="ScreenRecording.MaxSeconds"/> or the file was about to pass <see cref="ScreenRecording.MaxBytes"/>.
    /// The window watches this so it can finish without the person choosing Stop.
    /// </summary>
    Task Ended { get; }

    /// <summary>Stops and finishes the file. Returns its path, or null if nothing usable was saved.</summary>
    Task<string?> StopAsync(CancellationToken cancellation = default);

    /// <summary>Stops without keeping anything, for example when the window is closed mid-recording.</summary>
    void Abandon();
}

/// <summary>The limits and file rules for a ticket's screen video, the same for both editions.</summary>
public static class ScreenRecording
{
    /// <summary>A recording stops by itself after this long. Each edition's recorder sees to that.</summary>
    public const int MaxSeconds = 120;

    /// <summary>The portal takes a file up to this size. An edition's recorder has to keep a full-length video under it.</summary>
    public const long MaxBytes = 25 * 1024 * 1024;

    /// <summary>
    /// Set by each edition at start-up: makes a recorder for one recording. Left unset, the ticket form offers no video.
    /// </summary>
    public static Func<IScreenRecorder>? PlatformRecorder { get; set; }

    public static bool IsAvailable => PlatformRecorder is not null;

    /// <summary>
    /// Set by an edition whose system lets a program see the screen only once the person has allowed it (macOS):
    /// whether ClearPath may, right now. Left unset, nothing has to be allowed.
    /// </summary>
    public static Func<bool>? IsPermitted { get; set; }

    /// <summary>Set with it: has the system ask the person, and opens the setting where ClearPath is switched on.</summary>
    public static Action? AskForPermission { get; set; }

    /// <summary>
    /// Called when the person asks for a video or a new screenshot. Null when the screen may be read. Otherwise the
    /// system's setting has been opened for them, and this is what the form says beside the button. The button is
    /// always there: a button that is missing tells nobody that a setting is in the way.
    /// </summary>
    public static string? PermissionProblem()
    {
        if (IsPermitted is not { } permitted || permitted()) return null;
        try
        {
            AskForPermission?.Invoke();
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            Log.Error("The screen recording setting could not be opened", exception);
        }
        return TicketForm.ScreenPermissionNeeded;
    }

    /// <summary>The type the portal is told a video file is, from its extension. Null for a file it would refuse.</summary>
    public static string? ContentType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".mp4" => "video/mp4",
        ".mov" => "video/quicktime",
        _ => null,
    };

    /// <summary>Removes a recording that is no longer wanted. Never throws: it is only a temporary file.</summary>
    public static void Discard(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("Could not remove a screen recording", exception);
        }
    }
}
