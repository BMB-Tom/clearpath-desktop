using System.Diagnostics;
using ClearPath.Desktop.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Windows.Graphics;

namespace ClearPath.Desktop;

/// <summary>
/// The small always-on-top window shown while the screen is being recorded for a ticket. Recording starts as it
/// opens; it sits in the corner with the running time and Stop, and is left out of the video where Windows allows.
/// </summary>
public sealed partial class RecordVideoWindow : Window
{
    private readonly IScreenRecorder recorder;
    private readonly TaskCompletionSource<RecordingResult> completion = new();
    private readonly Stopwatch clock = new();
    private readonly DispatcherQueueTimer timer;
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
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
        }
        // Windows 10 version 2004 and later can keep a window out of pictures of the screen. On older versions the
        // same request would black the window out instead, so there it simply appears in the video.
        if (Environment.OSVersion.Version.Build >= 19041) NativeMethods.SetWindowDisplayAffinity(this.Handle(), NativeMethods.WDA_EXCLUDEFROMCAPTURE);

        // Bottom-right corner, out of the way of what is being recorded.
        var work = WindowHelpers.DisplayUnderCursor().WorkArea;
        var size = AppWindow.Size;
        var margin = (int)(16 * this.Scale());
        AppWindow.Move(new PointInt32(work.X + work.Width - size.Width - margin, work.Y + work.Height - size.Height - margin));

        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(500);
        timer.Tick += (_, _) => Elapsed.Text = VideoForm.Elapsed(clock.Elapsed);

        Root.Loaded += (_, _) => StopButton.Focus(FocusState.Programmatic);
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
        _ = recorder.Ended.ContinueWith(_ => DispatcherQueue.TryEnqueue(Stop), TaskScheduler.Default);
        this.BringToFront();
        return completion.Task;
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnStop(object sender, RoutedEventArgs e) => Stop();

    private async void Stop()
    {
        if (stopping || completion.Task.IsCompleted) return;
        stopping = true;
        timer.Stop();
        clock.Stop();
        StopButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        Busy.IsActive = true;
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
