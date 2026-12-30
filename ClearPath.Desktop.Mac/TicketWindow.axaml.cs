using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

/// <summary>The "new support ticket" form. It sends the ticket to the ClearPath portal, which files it with the help desk.</summary>
public partial class TicketWindow : Window
{
    private readonly AppConfig config;
    private readonly ClearPathClient client;
    private readonly SystemInfo info;
    private readonly CancellationTokenSource closing = new();
    private byte[]? screenshot;
    /// <summary>The screen video to send with the ticket: a temporary file, removed once sent or no longer wanted.</summary>
    private string? video;
    private string portalUrl;
    private bool sending;
    /// <summary>True while the form is hidden for a new screenshot or a recording.</summary>
    private bool capturing;

    internal TicketWindow(AppConfig config, ClearPathClient client, SystemInfo info, byte[]? screenshot)
    {
        this.config = config;
        this.client = client;
        this.info = info;
        this.screenshot = screenshot;
        portalUrl = config.ServerUrl.Trim();
        InitializeComponent();
        this.Prepare(TicketForm.Title(config), 560, 760);

        foreach (var (value, label) in TicketForm.Urgencies) UrgencyBox.Items.Add(new ComboBoxItem { Tag = value, Content = label });
        UrgencyBox.SelectedIndex = TicketForm.DefaultUrgencyIndex;

        NameBox.Text = info.UserDisplayName;
        EmailBox.Text = info.UserEmail;

        // With no picture yet (the screen could not be read as the form opened) there is nothing to tick, but a new
        // one can still be taken.
        if (screenshot is null) ScreenshotCheck.IsVisible = false;
        ScreenshotCheck.IsCheckedChanged += (_, _) => ShowPreview(ScreenshotCheck.IsChecked == true);
        RetakeButton.Content = TicketForm.RetakeScreenshotLabel;
        RecordVideoButton.Content = TicketForm.RecordVideoLabel;
        RecordVideoButton.IsVisible = ScreenRecording.IsAvailable;
        RemoveVideoButton.Content = TicketForm.RemoveVideoLabel;

        // Ctrl+Enter (or Command+Enter) sends from anywhere, including the multi-line details box where Enter adds a line.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.IsSendShortcut())
            {
                e.Handled = true;
                if (FormPanel.IsVisible) OnSubmit(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }, RoutingStrategies.Tunnel);

        Opened += (_, _) => SummaryBox.Focus();
        Closed += (_, _) =>
        {
            closing.Cancel();
            if (!sending) ScreenRecording.Discard(video);
        };
    }

    // ---------- Screenshot and video ----------

    /// <summary>Takes the form off the screen, runs something that looks at the screen, and brings the form back.</summary>
    private async Task<T> OutOfTheWayAsync<T>(Func<Task<T>> work)
    {
        capturing = true;
        Hide();
        try
        {
            await Task.Delay(TicketForm.RetakeDelay);
            return await work();
        }
        finally
        {
            capturing = false;
            this.BringToFront();
        }
    }

    internal async void OnRetakeScreenshot(object? sender, RoutedEventArgs e)
    {
        if (sending || capturing) return;
        ClearErrors();
        var fresh = await OutOfTheWayAsync(() => Task.Run(ScreenCapture.CaptureJpeg));
        if (fresh is null)
        {
            ShowFieldErrors(new Dictionary<string, string> { ["screenshot"] = ScreenRecording.PermissionProblem() ?? TicketForm.ScreenshotFailed }, null);
            return;
        }
        screenshot = fresh;
        ScreenshotPreview.Source = null;
        ScreenshotCheck.IsVisible = true;
        // A picture just asked for is one the person wants sent.
        if (ScreenshotCheck.IsChecked == true) ShowPreview(true);
        else ScreenshotCheck.IsChecked = true;
    }

    internal async void OnRecordVideo(object? sender, RoutedEventArgs e)
    {
        if (sending || capturing || ScreenRecording.PlatformRecorder is not { } newRecorder) return;
        ClearErrors();
        // Where the system has not been told to let ClearPath see the screen, its setting is opened instead.
        if (ScreenRecording.PermissionProblem() is { } notAllowed)
        {
            ShowFieldErrors(new Dictionary<string, string> { ["video"] = notAllowed }, null);
            return;
        }
        var result = await OutOfTheWayAsync(() => new RecordVideoWindow(config, newRecorder()).RecordAsync());
        if (result.Cancelled) return;
        if (TicketForm.CheckVideo(result.FilePath) is { } problem)
        {
            ScreenRecording.Discard(result.FilePath);
            ShowFieldErrors(new Dictionary<string, string> { ["video"] = problem }, null);
            return;
        }
        SetVideo(result.FilePath);
    }

    internal void OnRemoveVideo(object? sender, RoutedEventArgs e)
    {
        if (!sending) SetVideo(null);
    }

    /// <summary>Keeps one video for the ticket, replacing (and removing) any recorded before it.</summary>
    private void SetVideo(string? path)
    {
        if (video != path) ScreenRecording.Discard(video);
        video = path;
        VideoPanel.IsVisible = path is not null;
        if (path is not null) VideoStatus.Text = TicketForm.VideoAttached(new FileInfo(path).Length);
    }

    private void ShowPreview(bool show)
    {
        ScreenshotFrame.IsVisible = show;
        if (!show || ScreenshotPreview.Source is not null || screenshot is null) return;
        try
        {
            using var stream = new MemoryStream(screenshot);
            ScreenshotPreview.Source = Bitmap.DecodeToHeight(stream, 300);
        }
        catch (Exception exception)
        {
            Log.Error("Could not show the screenshot preview", exception);
        }
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    private void OnOpenPortal(object? sender, RoutedEventArgs e)
    {
        if (ActionRunner.OpenLink(portalUrl)) Close();
    }

    internal async void OnSubmit(object? sender, RoutedEventArgs e)
    {
        if (sending || capturing) return;
        ClearErrors();

        var local = TicketForm.Validate(SummaryBox.Text ?? "", DescriptionBox.Text ?? "", NameBox.Text ?? "", EmailBox.Text ?? "");
        if (local.Count > 0)
        {
            ShowFieldErrors(local, null);
            return;
        }

        var request = TicketForm.BuildRequest(
            SummaryBox.Text ?? "",
            DescriptionBox.Text ?? "",
            (UrgencyBox.SelectedItem as ComboBoxItem)?.Tag as string ?? "normal",
            UsersAffectedBox.Text ?? "",
            PhoneBox.Text ?? "",
            NameBox.Text ?? "",
            EmailBox.Text ?? "",
            info,
            NableAgent.Read(),
            ScreenshotCheck.IsChecked == true ? screenshot : null);

        SetSending(true);
        try
        {
            var (result, videoSent) = await TicketForm.SendAsync(client, request, video, closing.Token);
            // The recording has been sent or given up on, and its file removed either way.
            video = null;
            try
            {
                // The portal knows its own public address; prefer it for the "open" button.
                var portal = await client.GetPortalInfoAsync(closing.Token);
                if (!string.IsNullOrWhiteSpace(portal.PortalUrl)) portalUrl = portal.PortalUrl;
            }
            catch (ClearPathException)
            {
                // Not important: the configured address is used instead.
            }
            ShowDone(result, videoSent);
        }
        catch (ClearPathException exception)
        {
            ShowFieldErrors(exception.Fields, exception.Message);
        }
        catch (OperationCanceledException)
        {
            // The window was closed while sending.
        }
        catch (Exception exception)
        {
            Log.Error("Sending the ticket failed", exception);
            ShowFieldErrors(new Dictionary<string, string>(), TicketForm.SendFailed);
        }
        finally
        {
            SetSending(false);
        }
    }

    private void SetSending(bool value)
    {
        sending = value;
        Busy.IsVisible = value;
        SubmitButton.IsEnabled = !value;
        SubmitButton.Content = value ? TicketForm.SendingLabel : TicketForm.SendLabel;
    }

    private void ShowDone(TicketResult result, bool videoSent)
    {
        Log.Info(TicketForm.LogLine(result));
        (DoneTitle.Text, DoneMessage.Text) = TicketForm.Done(result, videoSent);
        FormPanel.IsVisible = false;
        DonePanel.IsVisible = true;
        OpenPortalButton.IsVisible = portalUrl.Length > 0;
        (portalUrl.Length > 0 ? OpenPortalButton : CloseButton).Focus();
    }

    // ---------- Errors ----------

    /// <summary>Where each field's message goes, by the names the shared form rules use.</summary>
    private Dictionary<string, (TextBlock Message, Control Input)> ErrorSlots() => new()
    {
        ["summary"] = (SummaryError, SummaryBox),
        ["description"] = (DescriptionError, DescriptionBox),
        ["urgency"] = (UrgencyError, UrgencyBox),
        ["usersAffected"] = (UsersAffectedError, UsersAffectedBox),
        ["contactName"] = (NameError, NameBox),
        ["phone"] = (PhoneError, PhoneBox),
        ["contactEmail"] = (EmailError, EmailBox),
        ["screenshot"] = (ScreenshotError, RetakeButton),
        ["video"] = (VideoError, RecordVideoButton),
    };

    private void ClearErrors()
    {
        ErrorBar.IsVisible = false;
        foreach (var (message, _) in ErrorSlots().Values) message.IsVisible = false;
    }

    /// <summary>Puts each message under its field and moves focus to the first one. Anything without a field goes in the bar.</summary>
    private void ShowFieldErrors(IReadOnlyDictionary<string, string> fields, string? general)
    {
        var slots = ErrorSlots();
        var (byField, bar) = TicketForm.PlaceErrors(fields, general);
        Control? first = null;
        foreach (var (field, text) in byField)
        {
            var (message, input) = slots[field];
            message.Text = text;
            message.IsVisible = true;
            first ??= input;
        }
        if (bar is not null)
        {
            ErrorBarText.Text = bar;
            ErrorBar.IsVisible = true;
        }
        if (first is not null)
        {
            first.BringIntoView();
            first.Focus();
        }
    }
}
