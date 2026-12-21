using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

/// <summary>
/// The small always-on-top window shown while the screen is being recorded for a ticket. Recording starts as it
/// opens; it sits in the corner with the running time and Stop. (The Windows edition keeps its window out of the
/// video; macOS's recorder takes the whole screen, so here the window is in the corner of the picture.)
/// </summary>
public partial class RecordVideoWindow : Window
{
    private readonly IScreenRecorder recorder;
    private readonly TaskCompletionSource<RecordingResult> completion = new();
    private readonly Stopwatch clock = new();
    private readonly DispatcherTimer timer;
    private bool stopping;

    internal RecordVideoWindow(AppConfig config, IScreenRecorder recorder)
    {
        this.recorder = recorder;
        InitializeComponent();
        this.Prepare(VideoForm.Title(config), 380, 200, resizable: false);
        Heading.Text = VideoForm.Heading;
        Status.Text = VideoForm.Instructions;
        Elapsed.Text = VideoForm.Elapsed(TimeSpan.Zero);
        CancelButton.Content = VideoForm.CancelLabel;
        StopButton.Content = VideoForm.StopLabel;
        AutomationProperties.SetName(Busy, VideoForm.Saving);

        // Bottom-right corner, out of the way of what is being recorded.
        WindowStartupLocation = WindowStartupLocation.Manual;
        Opened += (_, _) =>
        {
            if (this.ScreenUnderPointer() is { } screen)
            {
                var work = screen.WorkingArea;
                var margin = (int)(16 * screen.Scaling);
                var size = PixelSize.FromSize(FrameSize ?? ClientSize, screen.Scaling);
                Position = new PixelPoint(work.X + work.Width - size.Width - margin, work.Y + work.Height - size.Height - margin);
            }
            StopButton.Focus();
        };

        timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        timer.Tick += (_, _) => Elapsed.Text = VideoForm.Elapsed(clock.Elapsed);

        Closed += (_, _) =>
        {
            // Closing the window any other way than Stop counts as cancelling.
            timer.Stop();
            recorder.Abandon();
            completion.TrySetResult(new RecordingResult(Cancelled: true, FilePath: null));
        };
    }

    /// <summary>
    /// Starts recording and shows the window. Completes when the person stops or cancels, or the recording reaches its
    /// limit. A recording that could not be started or saved comes back as not cancelled, with no file.
    /// </summary>
    internal Task<RecordingResult> RecordAsync()
    {
        try
        {
            recorder.Start();
        }
        catch (Exception exception)
        {
            Log.Error("Could not start recording the screen", exception);
            completion.TrySetResult(new RecordingResult(Cancelled: false, FilePath: null));
            Close();
            return completion.Task;
        }
        clock.Start();
        timer.Start();
        // The recorder ends by itself at the time or size limit; finish then as if Stop had been chosen.
        _ = recorder.Ended.ContinueWith(_ => Dispatcher.UIThread.Post(Stop), TaskScheduler.Default);
        this.BringToFront();
        return completion.Task;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnStop(object? sender, RoutedEventArgs e) => Stop();

    internal async void Stop()
    {
        if (stopping || completion.Task.IsCompleted) return;
        stopping = true;
        timer.Stop();
        clock.Stop();
        StopButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        Busy.IsVisible = true;
        Status.Text = VideoForm.Saving;
        string? file = null;
        try
        {
            file = await recorder.StopAsync();
        }
        catch (Exception exception)
        {
            Log.Error("Could not save the screen recording", exception);
        }
        completion.TrySetResult(new RecordingResult(Cancelled: false, FilePath: file));
        Close();
    }
}
