using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ClearPath.Desktop.Core;

/// <summary>Drives macOS's own screencapture tool to record a video of the screen.</summary>
internal static class MacScreenCapture
{
    public const string ToolPath = "/usr/sbin/screencapture";

    private const int SIGINT = 2;

    [DllImport("libc", SetLastError = true)]
    private static extern int kill(int processId, int signal);

    /// <summary>
    /// Starts recording into <paramref name="outputPath"/>. -v records video, -x keeps it silent, -V ends it after a
    /// time limit. The tool stops when it is sent a key press or an interrupt, so its input is kept open until then.
    /// </summary>
    public static Process? StartVideo(string outputPath, int maxSeconds) => Process.Start(new ProcessStartInfo(ToolPath)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        ArgumentList = { "-v", "-x", "-V", maxSeconds.ToString(CultureInfo.InvariantCulture), outputPath },
    });

    /// <summary>Asks the tool to finish: a key press first, then an interrupt, and waits for it to save the video.</summary>
    public static async Task StopVideoAsync(Process recording, CancellationToken cancellation)
    {
        if (recording.HasExited) return; // the time limit was reached
        try
        {
            await recording.StandardInput.WriteLineAsync("q");
            await recording.StandardInput.FlushAsync(cancellation);
        }
        catch (IOException)
        {
            // It is not reading its input; the interrupt below stops it.
        }
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        patience.CancelAfter(TimeSpan.FromSeconds(1.5));
        try
        {
            await recording.WaitForExitAsync(patience.Token);
            return;
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            // Still recording: interrupt it, which is what Ctrl+C does in a terminal.
        }
        _ = kill(recording.Id, SIGINT);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            await recording.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            recording.Kill();
        }
    }

    /// <summary>The video is written as the tool exits; this waits until it is there. False when nothing was saved.</summary>
    public static async Task<bool> WaitForFileAsync(string path, CancellationToken cancellation)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0) return true;
            await Task.Delay(250, cancellation);
        }
        return false;
    }
}

/// <summary>
/// The macOS edition's recorder for a ticket's screen video. screencapture records at the screen's full size, which
/// on a Retina display passes the portal's limit within seconds, so the finished video is made smaller with macOS's
/// avconvert until it fits.
/// </summary>
public sealed class MacScreenRecorder : IScreenRecorder
{
    private const string AvConvertPath = "/usr/bin/avconvert";

    /// <summary>The sizes tried, best first, until the video fits. They are avconvert's own preset names.</summary>
    internal static readonly string[] ShrinkPresets = ["Preset1280x720", "Preset960x540", "Preset640x480", "PresetMediumQuality"];

    private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Process? recording;
    private string? recordedPath;

    public static bool IsAvailable => OperatingSystem.IsMacOS() && File.Exists(MacScreenCapture.ToolPath);

    public Task Ended => ended.Task;

    public void Start()
    {
        if (recording is not null) return;
        if (!IsAvailable) throw new InvalidOperationException("The screen cannot be recorded on this computer.");
        recordedPath = Path.Combine(Path.GetTempPath(), $"ClearPath-video-{DateTime.Now:yyyyMMdd-HHmmss}.mov");
        recording = MacScreenCapture.StartVideo(recordedPath, ScreenRecording.MaxSeconds)
            ?? throw new InvalidOperationException("The screen recording could not be started.");
        // It ends by itself at the time limit; whoever is watching is told either way.
        recording.EnableRaisingEvents = true;
        recording.Exited += (_, _) => ended.TrySetResult();
        if (recording.HasExited) ended.TrySetResult();
    }

    public async Task<string?> StopAsync(CancellationToken cancellation = default)
    {
        var process = recording;
        var path = recordedPath;
        recording = null;
        recordedPath = null;
        if (process is null || path is null) return null;
        try
        {
            using (process) await MacScreenCapture.StopVideoAsync(process, cancellation);
            ended.TrySetResult();
            if (!await MacScreenCapture.WaitForFileAsync(path, cancellation)) return null;
            return await Task.Run(() => FitUnderLimit(path, ScreenRecording.MaxBytes, Shrink), cancellation);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Error("Could not finish the screen recording", exception);
            ScreenRecording.Discard(path);
            return null;
        }
    }

    public void Abandon()
    {
        var process = recording;
        var path = recordedPath;
        recording = null;
        recordedPath = null;
        try
        {
            if (process is { HasExited: false }) process.Kill();
            process?.Dispose();
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            Log.Error("Could not stop the screen recording", exception);
        }
        ended.TrySetResult();
        ScreenRecording.Discard(path);
    }

    /// <summary>
    /// Returns a video no larger than <paramref name="maxBytes"/>: the recording itself when it already fits, otherwise
    /// the first smaller copy that does. Whatever is not returned is removed. Null when even the smallest is too large,
    /// or the video could not be converted.
    /// </summary>
    /// <param name="shrink">Writes a smaller copy of (source) using (preset) to (output). False when it could not.</param>
    internal static string? FitUnderLimit(string recorded, long maxBytes, Func<string, string, string, bool> shrink)
    {
        if (new FileInfo(recorded).Length <= maxBytes) return recorded;
        try
        {
            foreach (var preset in ShrinkPresets)
            {
                var smaller = Path.Combine(Path.GetDirectoryName(recorded)!, $"{Path.GetFileNameWithoutExtension(recorded)}-{preset}.mov");
                var made = shrink(recorded, preset, smaller) && File.Exists(smaller);
                if (made && new FileInfo(smaller).Length is > 0 and var size && size <= maxBytes) return smaller;
                ScreenRecording.Discard(smaller);
            }
            Log.Info("The screen recording could not be made small enough to send.");
            return null;
        }
        finally
        {
            ScreenRecording.Discard(recorded);
        }
    }

    private static bool Shrink(string source, string preset, string output) =>
        Tool.Run(AvConvertPath, ["--preset", preset, "--source", source, "--output", output, "--replace"], timeoutMs: 240_000) is not null;
}
