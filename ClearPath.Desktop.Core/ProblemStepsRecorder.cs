using System.Diagnostics;

namespace ClearPath.Desktop.Core;

/// <summary>What came of a recording: cancelled, saved to a file, or finished with nothing saved.</summary>
public sealed record RecordingResult(bool Cancelled, string? FilePath);

/// <summary>
/// Records the person reproducing a problem.
/// On Windows it drives the built-in Steps Recorder (psr.exe) the way Connect2Help did: start a silent recording, stop
/// it, and collect the zip. Microsoft is retiring Steps Recorder. macOS never had one, so there the system's
/// screencapture tool records a video of the screen instead.
/// Either way callers must check <see cref="IsAvailable"/> and fall back to a screenshot when nothing was saved.
/// </summary>
public sealed class ProblemStepsRecorder
{
    private static readonly string PsrPath = Path.Combine(Environment.SystemDirectory, "psr.exe");

    /// <summary>A Mac recording stops by itself after this long, so one that is forgotten cannot fill the disk.</summary>
    private const int MacMaxSeconds = 600;

    private Process? macRecording;

    public static bool IsAvailable => OperatingSystem.IsMacOS() ? File.Exists(MacScreenCapture.ToolPath) : OperatingSystem.IsWindows() && File.Exists(PsrPath);

    public string? OutputPath { get; private set; }
    public bool IsRecording { get; private set; }

    public void Start()
    {
        if (IsRecording) return;
        if (!IsAvailable) throw new InvalidOperationException($"{Platform.RecorderName} is not available on this version of {Platform.OsName}.");
        if (OperatingSystem.IsMacOS())
        {
            OutputPath = Path.Combine(Path.GetTempPath(), $"ClearPath-recording-{DateTime.Now:yyyyMMdd-HHmmss}.mov");
            macRecording = MacScreenCapture.StartVideo(OutputPath, MacMaxSeconds);
            IsRecording = true;
            return;
        }
        OutputPath = Path.Combine(Path.GetTempPath(), $"ClearPath-steps-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        // Same switches Connect2Help used: no recorder window, capture screenshots (up to 100), no sketch prompts.
        Process.Start(new ProcessStartInfo(PsrPath, $"/start /output \"{OutputPath}\" /gui 0 /sc 1 /sketch 1 /maxsc 100")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        })?.Dispose();
        IsRecording = true;
    }

    /// <summary>Stops the recording and waits for the file to be written. Returns its path, or null if nothing was saved.</summary>
    public async Task<string?> StopAsync(CancellationToken cancellation = default)
    {
        if (!IsRecording) return null;
        IsRecording = false;
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                await StopMacRecordingAsync(cancellation);
            }
            else
            {
                using var stop = Process.Start(new ProcessStartInfo(PsrPath, "/stop") { UseShellExecute = false, CreateNoWindow = true });
                if (stop is not null) await stop.WaitForExitAsync(cancellation);
            }
            // The file is written after the stop returns; give it a moment.
            for (var attempt = 0; attempt < 40; attempt++)
            {
                if (OutputPath is not null && File.Exists(OutputPath) && new FileInfo(OutputPath).Length > 0) return OutputPath;
                await Task.Delay(250, cancellation);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            Log.Error($"Could not stop {Platform.RecorderName}", exception);
        }
        return null;
    }

    /// <summary>Makes sure no recording is left running, for example when the app exits mid-recording.</summary>
    public void Abandon()
    {
        if (!IsRecording) return;
        IsRecording = false;
        try
        {
            if (OperatingSystem.IsMacOS())
            {
                if (macRecording is { HasExited: false } recording) recording.Kill();
                macRecording?.Dispose();
                macRecording = null;
                return;
            }
            Process.Start(new ProcessStartInfo(PsrPath, "/stop") { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch (Exception exception)
        {
            Log.Error($"Could not stop {Platform.RecorderName}", exception);
        }
    }

    private async Task StopMacRecordingAsync(CancellationToken cancellation)
    {
        var recording = macRecording;
        macRecording = null;
        if (recording is null) return;
        using (recording) await MacScreenCapture.StopVideoAsync(recording, cancellation);
    }
}
