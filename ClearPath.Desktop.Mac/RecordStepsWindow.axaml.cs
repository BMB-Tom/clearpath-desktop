using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

/// <summary>
/// A small always-on-top window with Start and Stop for recording the problem (a screen recording on macOS, where
/// Windows uses Steps Recorder). It sits in the corner so the person can reproduce the problem while it records.
/// </summary>
public partial class RecordStepsWindow : Window
{
    private readonly ProblemStepsRecorder recorder = new();
    private readonly TaskCompletionSource<RecordingResult> completion = new();
    private bool stopping;

    internal RecordStepsWindow(AppConfig config)
    {
        InitializeComponent();
        this.Prepare(RecordForm.Title(config), 360, 190, resizable: false);
        Heading.Text = RecordForm.Heading;
        Status.Text = RecordForm.Instructions;
        ActionButton.Content = RecordForm.StartLabel;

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
            ActionButton.Focus();
        };
        Closed += (_, _) =>
        {
            // Closing the window any other way than Stop counts as cancelling.
            recorder.Abandon();
            completion.TrySetResult(new RecordingResult(Cancelled: true, FilePath: null));
        };
    }

    /// <summary>Shows the window and completes when the person has stopped the recording or cancelled.</summary>
    internal Task<RecordingResult> RecordAsync()
    {
        this.BringToFront();
        return completion.Task;
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private async void OnAction(object? sender, RoutedEventArgs e)
    {
        if (stopping) return;
        if (!recorder.IsRecording)
        {
            try
            {
                recorder.Start();
            }
            catch (Exception exception)
            {
                Log.Error($"Could not start {Platform.RecorderName}", exception);
                // Finish with nothing saved; the caller sends a screenshot instead.
                completion.TrySetResult(new RecordingResult(Cancelled: false, FilePath: null));
                Close();
                return;
            }
            Heading.Text = RecordForm.RecordingHeading;
            Status.Text = RecordForm.RecordingInstructions;
            ActionButton.Content = RecordForm.StopLabel;
            return;
        }

        stopping = true;
        ActionButton.IsEnabled = false;
        CancelButton.IsEnabled = false;
        Busy.IsVisible = true;
        Status.Text = RecordForm.Saving;
        var file = await recorder.StopAsync();
        completion.TrySetResult(new RecordingResult(Cancelled: false, FilePath: file));
        Close();
    }
}
