using ClearPath.Desktop.Core;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Graphics;

namespace ClearPath.Desktop;

/// <summary>
/// A small always-on-top window with Start and Stop for Windows' Steps Recorder. It sits in the corner so the person
/// can reproduce the problem while it records.
/// </summary>
public sealed partial class RecordStepsWindow : Window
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
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = true;
            presenter.IsMinimizable = false;
        }

        // Bottom-right corner, out of the way of what is being recorded.
        var work = WindowHelpers.DisplayUnderCursor().WorkArea;
        var size = AppWindow.Size;
        var margin = (int)(16 * this.Scale());
        AppWindow.Move(new PointInt32(work.X + work.Width - size.Width - margin, work.Y + work.Height - size.Height - margin));

        Root.Loaded += (_, _) => ActionButton.Focus(FocusState.Programmatic);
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

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnAction(object sender, RoutedEventArgs e)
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
                Log.Error("Could not start Steps Recorder", exception);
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
        Busy.IsActive = true;
        Status.Text = RecordForm.Saving;
        var file = await recorder.StopAsync();
        completion.TrySetResult(new RecordingResult(Cancelled: false, FilePath: file));
        Close();
    }
}
