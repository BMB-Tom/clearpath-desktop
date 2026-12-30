using System.Net;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using ClearPath.Desktop.Core;

using Design = ClearPath.Desktop.Core.Design;

namespace ClearPath.Desktop.Tests;

/// <summary>Starts the macOS edition's app with no screen behind it, once for all the window tests.</summary>
public sealed class HeadlessApp
{
    private static readonly Lazy<HeadlessUnitTestSession> Session = new(() => HeadlessUnitTestSession.StartNew(typeof(HeadlessApp)));

    // Real drawing (Skia), not the do-nothing kind, so a window can be saved as a picture and looked at.
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UseSkia()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    /// <summary>Runs a test on the app's own thread, where its windows have to be made and touched.</summary>
    public static Task Run(Func<Task> test) => Session.Value.Dispatch(test, TestContext.Current.CancellationToken);

    public static Task Run(Action test) => Session.Value.Dispatch(test, TestContext.Current.CancellationToken);

    /// <summary>Lets queued work (layout, the continuation of a click handler) finish.</summary>
    public static async Task Settle(Func<bool>? until = null)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            Dispatcher.UIThread.RunJobs();
            if (until is null || until()) return;
            await Task.Delay(10);
        }
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>
    /// Saves the window as a picture when CLEARPATH_RENDER_DIR is set, so the macOS edition's windows can be looked
    /// at on a PC:  $env:CLEARPATH_RENDER_DIR = 'C:\some\folder'; dotnet test
    /// </summary>
    public static void Picture(Window window, string name)
    {
        var folder = Environment.GetEnvironmentVariable("CLEARPATH_RENDER_DIR");
        if (string.IsNullOrWhiteSpace(folder)) return;
        Directory.CreateDirectory(folder);
        // Each window twice: in the light look and in the dark one.
        var app = Application.Current!;
        foreach (var (look, suffix) in new[] { (Avalonia.Styling.ThemeVariant.Light, ""), (Avalonia.Styling.ThemeVariant.Dark, "-dark") })
        {
            app.RequestedThemeVariant = look;
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame();
            using var file = File.Create(Path.Combine(folder, name + suffix + ".png"));
            frame?.Save(file);
        }
        app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
        Dispatcher.UIThread.RunJobs();
    }
}

/// <summary>
/// The macOS edition's windows, made for real and driven without a screen: the same checks a person would make by
/// eye on a Mac, as far as they can be made on a PC. How they look under macOS itself can only be seen there.
/// </summary>
[Collection("Session")]
public sealed class MacWindowTests : IDisposable
{
    private const string Server = "https://clearpath.example.com";
    private readonly TempFolder folder = new();

    private static readonly SystemInfo Computer = new(
        ComputerName: "Front-Desk-iMac",
        IPv4Addresses: ["10.0.0.5"],
        IPv6Addresses: [],
        LogonServer: "",
        UserName: "marcus",
        UserDisplayName: "Marcus Oyelaran",
        UserEmail: "marcus@example.com",
        OsVersion: "macOS 15.2 (build 24C101)",
        MachineId: "9C2A6F0E-11B4-5D2C-8A77-0F3B6E1D4C55",
        AppVersion: "0.1.0");

    public MacWindowTests() => Directory.CreateDirectory(folder.Path);

    public void Dispose()
    {
        ScreenCapture.PlatformCapture = null;
        ScreenRecording.PlatformRecorder = null;
        ScreenRecording.IsPermitted = null;
        ScreenRecording.AskForPermission = null;
        folder.Dispose();
    }

    /// <summary>Stands in for an edition's screen recorder: "records" until told to stop and hands back a prepared file.</summary>
    private sealed class FakeRecorder(string? file) : IScreenRecorder
    {
        private readonly TaskCompletionSource ended = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool Started { get; private set; }
        public bool Abandoned { get; private set; }
        public Task Ended => ended.Task;

        public void Start() => Started = true;

        /// <summary>What happens at the time limit: the recorder ends without anyone choosing Stop.</summary>
        public void ReachLimit() => ended.TrySetResult();

        public Task<string?> StopAsync(CancellationToken cancellation = default)
        {
            ended.TrySetResult();
            return Task.FromResult(file);
        }

        public void Abandon() => Abandoned = true;
    }

    private string VideoFile(string name, long bytes)
    {
        var path = folder.File(name);
        using var file = File.Create(path);
        file.SetLength(bytes);
        return path;
    }

    private static AppConfig SampleConfig()
    {
        var config = AppConfig.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "clearpath.sample.json")));
        config.ServerUrl = Server;
        return config;
    }

    private ClearPathClient Client(AppConfig config, FakePortal portal) =>
        new(config, new DeviceTokenStore(folder.File("device.dat")), portal, () => Computer);

    private static HttpResponseMessage HealthyPortal(SentRequest request) => new Uri(request.Url).AbsolutePath switch
    {
        "/api/agent/enroll" when request.Json.GetProperty("enrollmentKey").GetString() == "cp_wrong-key-0000" =>
            FakePortal.Reply(HttpStatusCode.Unauthorized, """{ "error": "That enrollment key is not valid.", "code": "invalid_enrollment_key" }"""),
        "/api/agent/enroll" => FakePortal.Reply(HttpStatusCode.Created, """{ "deviceToken": "token-new", "company": { "name": "Northwind Dental" } }"""),
        "/api/agent/config" => FakePortal.Reply(HttpStatusCode.OK, """{ "company": { "name": "Northwind Dental" }, "portalUrl": "https://portal.example.com" }"""),
        "/api/agent/tickets" => FakePortal.Reply(HttpStatusCode.Created, """{ "submissionId": "sub-1", "ticketId": 4821, "status": "Queued", "message": "Your request is in the queue." }"""),
        "/api/agent/tickets/sub-1/attachments" => FakePortal.Reply(HttpStatusCode.Created, """{ "status": "attached" }"""),
        _ => FakePortal.Reply(HttpStatusCode.NotFound, """{ "error": "Not found.", "code": "not_found" }"""),
    };

    private static List<T> All<T>(Visual root) where T : Visual => [.. root.GetVisualDescendants().OfType<T>()];

    private static List<string> Texts(Visual root) => [.. All<TextBlock>(root).Where(block => block.IsEffectivelyVisible).Select(block => block.Text ?? "").Where(text => text.Length > 0)];

    /// <summary>A small real JPEG, standing in for a picture of the screen.</summary>
    private static byte[] Jpeg()
    {
        using var bitmap = new SkiaSharp.SKBitmap(320, 200);
        using (var canvas = new SkiaSharp.SKCanvas(bitmap))
        {
            canvas.Clear(new SkiaSharp.SKColor(0x1E, 0x6F, 0xD9));
            using var paint = new SkiaSharp.SKPaint { Color = SkiaSharp.SKColors.White };
            canvas.DrawRect(20, 20, 200, 120, paint);
        }
        using var data = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Jpeg, 80);
        return data.ToArray();
    }

    // ---------- The popup ----------

    [Fact]
    public Task The_popup_and_the_forms_follow_the_systems_dark_or_light_setting() => HeadlessApp.Run(() =>
    {
        var app = Application.Current!;
        var popup = new FlyoutWindow(SampleConfig(), _ => null, _ => Task.CompletedTask);
        popup.Show();
        var form = new Window { Content = new Grid() };
        form.Prepare("A form", 300, 200);
        form.Show();
        try
        {
            foreach (var (theme, look) in new[] { (Avalonia.Styling.ThemeVariant.Dark, Design.Dark), (Avalonia.Styling.ThemeVariant.Light, Design.Light), (Avalonia.Styling.ThemeVariant.Dark, Design.Dark) })
            {
                app.RequestedThemeVariant = theme; // what a change of the system's setting does while the app runs
                Dispatcher.UIThread.RunJobs();
                var ink = Avalonia.Media.Color.Parse(look.Ink);

                // The popup: its title in this look's ink, on glass of this look's tint.
                var title = All<TextBlock>(popup).First(text => text.Text == "BMB Solutions");
                var drawn = Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(title.Foreground).Color;
                Assert.Equal((ink.R, ink.G, ink.B), (drawn.R, drawn.G, drawn.B));
                var sheets = All<ExperimentalAcrylicBorder>(popup).Concat(All<ExperimentalAcrylicBorder>(form)).ToList();
                Assert.Equal(2, sheets.Count);
                Assert.All(sheets, sheet => Assert.Equal(Avalonia.Media.Color.Parse(look.Tint), sheet.Material!.TintColor));
                // One set of lights each, not one more for every change.
                Assert.Single(All<GlassLayer>(popup));
                Assert.Single(All<GlassLayer>(form));
            }
        }
        finally
        {
            app.RequestedThemeVariant = Avalonia.Styling.ThemeVariant.Default;
            popup.Close();
            form.Close();
        }
    });

    [Fact]
    public Task The_popup_offers_a_newer_version_and_installs_it_from_its_button() => HeadlessApp.Run(async () =>
    {
        var update = new AvailableUpdate("0.2.0", "Screenshots and videos on tickets.", new UpdateFile("ClearPath-mac-arm64.tar.gz", new string('a', 64), 1), null, new Uri("https://example.com/"));
        var asked = 0;
        var answer = new TaskCompletionSource<string?>();
        UpdateOffer offer = new(update, CanInstall: true, Busy: false, Status: null, progress =>
        {
            asked++;
            progress.Report(UpdateText.Downloading);
            return answer.Task;
        });
        var popup = new FlyoutWindow(SampleConfig(), _ => null, _ => Task.CompletedTask, updateOffer: () => offer);
        popup.Build();
        popup.Show();
        HeadlessApp.Picture(popup, "popup-update");

        var texts = Texts(popup);
        Assert.Contains(Design.Caption(UpdateText.Heading), texts);
        Assert.Contains(UpdateText.Ready("0.2.0"), texts);
        Assert.Contains("Screenshots and videos on tickets.", texts);
        var button = All<Button>(popup).Single(button => Equals(button.Content, UpdateText.InstallLabel));

        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await HeadlessApp.Settle(() => Texts(popup).Contains(UpdateText.Downloading));
        Assert.Equal(1, asked);
        Assert.False(button.IsEnabled); // one install at a time

        answer.SetResult(UpdateText.NotInstalled); // the person said no at the password window
        await HeadlessApp.Settle(() => button.IsEnabled);
        Assert.Contains(UpdateText.NotInstalled, Texts(popup));

        // A copy that is not in the usual place says who can install it, and has no button.
        offer = offer with { CanInstall = false };
        popup.Build();
        Assert.Contains(UpdateText.AskSupport, Texts(popup));
        Assert.DoesNotContain(All<Button>(popup), candidate => Equals(candidate.Content, UpdateText.InstallLabel));

        // No update, no card.
        var plain = new FlyoutWindow(SampleConfig(), _ => null, _ => Task.CompletedTask);
        plain.Build();
        Assert.DoesNotContain(Design.Caption(UpdateText.Heading), Texts(plain));
        popup.Close();
        plain.Close();
    });

    [Fact]
    public Task The_popup_shows_the_branding_the_computers_facts_and_a_button_for_each_item() => HeadlessApp.Run(() =>
    {
        var config = SampleConfig();
        var chosen = new List<MenuItemConfig>();
        var popup = new FlyoutWindow(config, _ => null, item =>
        {
            chosen.Add(item);
            return Task.CompletedTask;
        });
        popup.Build();
        popup.Show();
        HeadlessApp.Picture(popup, "popup");

        Assert.Equal(Design.PopupWidth, popup.Width); // the sample's 350 is widened to the design's width
        var texts = Texts(popup);
        Assert.Contains("BMB Solutions", texts);
        Assert.Contains("Support Information", texts);
        Assert.Contains("Phone: 631-343-7000", texts);
        Assert.Contains("Email: Help@bmbsolutions.com", texts);
        Assert.Contains(Design.Caption(AppSession.AboutHeading), texts); // a card caption, in small capitals
        Assert.Contains(AppSession.FooterText(config, SystemInfo.Collect()), texts);
        Assert.DoesNotContain(AppSession.MonitoringOn, texts); // no chip when nothing reports the agent's state
        Assert.Contains("Name", texts);
        Assert.Contains("User", texts);

        var buttons = All<Button>(popup);
        var items = config.Items.Where(item => item.Type != ActionType.Separator).ToList();
        Assert.Equal(items.Select(item => item.Text), buttons.Select(button => Avalonia.Automation.AutomationProperties.GetName(button)));
        // "Create Support Ticket" stands out in the accent colour; the other items are quiet rows on glass.
        var coral = Avalonia.Media.Color.Parse(Design.Coral);
        Assert.Equal(coral, Assert.IsType<Avalonia.Media.SolidColorBrush>(buttons[0].Background).Color);
        Assert.Equal(0, Assert.IsAssignableFrom<Avalonia.Media.ISolidColorBrush>(buttons[1].Background).Color.A);
        // The ticket button stands alone and every other group of items shares one card.
        var groups = AppSession.PopupGroups(config);
        Assert.Equal(items.Count, groups.Sum(group => group.Count));
        Assert.Equal(groups.Count(group => group[0].Type != ActionType.NewTicket), All<Border>(popup).Count(border => border.Child is StackPanel panel && panel.Children.All(child => child is Button) && panel.Children.Count > 0));

        buttons[1].RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.Same(items[1], Assert.Single(chosen));
        popup.Close();
    });

    [Fact]
    public Task The_popup_honours_the_configured_colours_and_width() => HeadlessApp.Run(() =>
    {
        var config = SampleConfig();
        config.Width = 5000; // out of range: held to the widest allowed
        config.IncludeEnvInfo = false;
        config.Colors.Background = "#102030";
        config.Colors.Header = "#FFCC00";
        config.Colors.ItemBackground = "#224466";
        config.Colors.ItemFont = "#FFFFFF";
        var popup = new FlyoutWindow(config, _ => null, _ => Task.CompletedTask);
        popup.Build();
        popup.Show();
        HeadlessApp.Picture(popup, "popup-colours");

        Assert.Equal(600, popup.Width);
        Assert.DoesNotContain(AppSession.AboutHeading, Texts(popup));
        var header = All<TextBlock>(popup).First(block => block.Text == "BMB Solutions");
        Assert.Equal(Avalonia.Media.Color.Parse("#FFCC00"), ((Avalonia.Media.ISolidColorBrush)header.Foreground!).Color);
        var first = All<Button>(popup)[0];
        Assert.DoesNotContain("accent", first.Classes); // its own colours win over the accent look
        Assert.Equal(Avalonia.Media.Color.Parse("#224466"), ((Avalonia.Media.ISolidColorBrush)first.Background!).Color);
        Assert.Equal(Avalonia.Styling.ThemeVariant.Dark, popup.RequestedThemeVariant); // dark background: light text
        popup.Close();
    });

    // ---------- The ticket form ----------

    [Fact]
    public Task The_ticket_form_opens_filled_in_with_who_is_asking() => HeadlessApp.Run(() =>
    {
        var config = SampleConfig();
        using var client = Client(config, new FakePortal(HealthyPortal));
        var window = new TicketWindow(config, client, Computer, Jpeg());
        window.Show();
        HeadlessApp.Picture(window, "ticket");

        Assert.Equal(TicketForm.Title(config), window.Title);
        Assert.Equal((560, 760 + Glass.TitleBarHeight), (window.Width, window.Height)); // its content, plus the title strip it now runs under
        Assert.Equal("Marcus Oyelaran", window.NameBox.Text);
        Assert.Equal("marcus@example.com", window.EmailBox.Text);
        Assert.Equal(TicketForm.Urgencies.Select(urgency => urgency.Label), window.UrgencyBox.Items.Cast<ComboBoxItem>().Select(item => item.Content));
        Assert.Equal(TicketForm.DefaultUrgencyIndex, window.UrgencyBox.SelectedIndex);
        Assert.Equal(TicketForm.SendLabel, window.SubmitButton.Content);
        Assert.True(window.FormPanel.IsVisible);
        Assert.False(window.DonePanel.IsVisible);

        // The screenshot is offered but not sent, and not shown, until the box is ticked.
        Assert.True(window.ScreenshotPanel.IsVisible);
        Assert.NotEqual(true, window.ScreenshotCheck.IsChecked);
        Assert.False(window.ScreenshotFrame.IsVisible);
        window.ScreenshotCheck.IsChecked = true;
        Assert.True(window.ScreenshotFrame.IsVisible);
        Assert.NotNull(window.ScreenshotPreview.Source);
        HeadlessApp.Picture(window, "ticket-with-screenshot");
        window.Close();
    });

    [Fact]
    public Task The_ticket_form_without_a_screenshot_has_nothing_to_tick_but_can_take_one() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        using var client = Client(config, new FakePortal(HealthyPortal));
        var window = new TicketWindow(config, client, Computer, screenshot: null);
        window.Show();

        Assert.False(window.ScreenshotCheck.IsVisible);
        Assert.True(window.RetakeButton.IsVisible);
        Assert.Equal(TicketForm.RetakeScreenshotLabel, window.RetakeButton.Content);
        Assert.False(window.RecordVideoButton.IsVisible); // no recorder on this computer: no video is offered
        Assert.False(window.VideoPanel.IsVisible);

        // The screen still cannot be read: the form says so beside the button.
        ScreenCapture.PlatformCapture = () => null;
        window.OnRetakeScreenshot(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.ScreenshotError.IsVisible);
        Assert.Equal(TicketForm.ScreenshotFailed, window.ScreenshotError.Text);
        Assert.False(window.ScreenshotCheck.IsVisible);

        // Now it can: the new picture is ticked to be sent and shown.
        var picture = Jpeg();
        ScreenCapture.PlatformCapture = () => picture;
        window.OnRetakeScreenshot(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.ScreenshotCheck.IsChecked == true);
        Assert.True(window.ScreenshotCheck.IsVisible);
        Assert.True(window.ScreenshotFrame.IsVisible);
        Assert.NotNull(window.ScreenshotPreview.Source);
        Assert.False(window.ScreenshotError.IsVisible);
        Assert.True(window.IsVisible); // the form came back after stepping out of the picture
        window.Close();
    });

    [Fact]
    public Task A_recorded_video_is_attached_can_be_removed_and_is_sent_after_the_ticket() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        config.EnrollmentKey = "cp_key-for-tests";
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(config, portal);
        var recorders = new List<FakeRecorder>();
        var first = VideoFile("first.mov", 3 * 1024 * 1024);
        var second = VideoFile("second.mov", 2 * 1024 * 1024);
        var files = new Queue<string>([first, second]);
        ScreenRecording.PlatformRecorder = () =>
        {
            var recorder = new FakeRecorder(files.Dequeue());
            recorders.Add(recorder);
            return recorder;
        };
        var window = new TicketWindow(config, client, Computer, Jpeg());
        window.Show();
        Assert.True(window.RecordVideoButton.IsVisible);
        Assert.Equal(TicketForm.RecordVideoLabel, window.RecordVideoButton.Content);

        // Record, and let the recording run into its time limit.
        window.OnRecordVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => recorders.Count == 1 && recorders[0].Started);
        Assert.False(window.IsVisible); // out of the picture while recording
        recorders[0].ReachLimit();
        await HeadlessApp.Settle(() => window.VideoPanel.IsVisible);
        Assert.True(window.IsVisible);
        Assert.Equal(TicketForm.VideoAttached(3 * 1024 * 1024), window.VideoStatus.Text);
        Assert.Equal("Video attached (3.0 MB)", window.VideoStatus.Text);
        Assert.Equal(TicketForm.RemoveVideoLabel, window.RemoveVideoButton.Content);
        HeadlessApp.Picture(window, "ticket-with-video");

        // Remove it: the file goes too.
        window.OnRemoveVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        Assert.False(window.VideoPanel.IsVisible);
        Assert.False(File.Exists(first));

        // Record again and send.
        window.OnRecordVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => recorders.Count == 2 && recorders[1].Started);
        recorders[1].ReachLimit();
        await HeadlessApp.Settle(() => window.VideoPanel.IsVisible);
        window.SummaryBox.Text = "Printer will not print";
        window.DescriptionBox.Text = "Front desk printer shows offline.";
        window.OnSubmit(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.DonePanel.IsVisible);

        Assert.Equal(["POST /api/agent/enroll", "POST /api/agent/tickets", "POST /api/agent/tickets/sub-1/attachments", "GET /api/agent/config"], portal.Calls);
        var upload = portal.Requests[2];
        Assert.EndsWith("/attachments?fileName=screen-video.mov", upload.Url);
        Assert.Equal(2 * 1024 * 1024, upload.DeclaredLength);
        Assert.Equal("Ticket #4821 created", window.DoneTitle.Text);
        Assert.DoesNotContain(TicketForm.VideoNotSent, window.DoneMessage.Text);
        Assert.False(File.Exists(second)); // sent, so the temporary file is gone
        window.Close();
    });

    [Fact]
    public Task Without_permission_to_see_the_screen_the_video_button_is_still_there_and_opens_the_setting() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        using var client = Client(config, new FakePortal(HealthyPortal));
        var allowed = false;
        var asked = 0;
        var recorders = new List<FakeRecorder>();
        var file = VideoFile("allowed.mov", 1024 * 1024);
        ScreenRecording.PlatformRecorder = () =>
        {
            var recorder = new FakeRecorder(file);
            recorders.Add(recorder);
            return recorder;
        };
        ScreenRecording.IsPermitted = () => allowed;
        ScreenRecording.AskForPermission = () => asked++;
        var window = new TicketWindow(config, client, Computer, Jpeg());
        window.Show();

        // The button is offered whether or not macOS has been told to let ClearPath see the screen.
        Assert.True(window.RecordVideoButton.IsVisible);
        Assert.Equal(0, asked); // nothing is opened until the person asks to record

        window.OnRecordVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.VideoError.IsVisible);
        Assert.Equal(1, asked);
        Assert.Empty(recorders); // nothing is recorded: it would show the desktop picture and nothing else
        Assert.Equal(TicketForm.ScreenPermissionNeeded, window.VideoError.Text);
        Assert.True(window.IsVisible); // the form stays where it is
        Assert.False(window.VideoPanel.IsVisible);
        HeadlessApp.Picture(window, "ticket-video-needs-permission");

        // Pressed again without the permission: the setting is opened again, since macOS itself asks only once.
        window.OnRecordVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        Assert.Equal(2, asked);

        // Allowed: the same button records, and the message is gone.
        allowed = true;
        window.OnRecordVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => recorders.Count == 1 && recorders[0].Started);
        Assert.Equal(2, asked);
        recorders[0].ReachLimit();
        await HeadlessApp.Settle(() => window.VideoPanel.IsVisible);
        Assert.False(window.VideoError.IsVisible);
        window.Close();
    });

    [Fact]
    public Task A_new_screenshot_without_permission_says_so_and_opens_the_setting() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        using var client = Client(config, new FakePortal(HealthyPortal));
        var asked = 0;
        ScreenCapture.PlatformCapture = () => null; // what macOS gives a program it has not allowed
        ScreenRecording.IsPermitted = () => false;
        ScreenRecording.AskForPermission = () => asked++;
        var window = new TicketWindow(config, client, Computer, null);
        window.Show();

        window.OnRetakeScreenshot(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.ScreenshotError.IsVisible);

        Assert.Equal(TicketForm.ScreenPermissionNeeded, window.ScreenshotError.Text);
        Assert.Equal(1, asked);
        window.Close();
    });

    [Fact]
    public void Where_nothing_has_to_be_allowed_recording_just_starts()
    {
        // Windows: no edition sets the question, so there is nothing in the way and nothing is opened.
        ScreenRecording.IsPermitted = null;
        var asked = 0;
        ScreenRecording.AskForPermission = () => asked++;
        Assert.Null(ScreenRecording.PermissionProblem());
        Assert.Equal(0, asked);

        // A setting that cannot be opened still leaves the person with what to do.
        ScreenRecording.IsPermitted = () => false;
        ScreenRecording.AskForPermission = () => throw new InvalidOperationException("no such tool");
        Assert.Equal(TicketForm.ScreenPermissionNeeded, ScreenRecording.PermissionProblem());
        Assert.Equal("x-apple.systempreferences:com.apple.preference.security?Privacy_ScreenCapture", global::ClearPath.Desktop.MacScreenAccess.SettingsUrl);
    }

    [Fact]
    public Task A_video_too_large_to_send_is_refused_on_the_form_and_removed() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        using var client = Client(config, new FakePortal(HealthyPortal));
        var tooLarge = VideoFile("large.mov", ScreenRecording.MaxBytes + 1);
        FakeRecorder? recorder = null;
        ScreenRecording.PlatformRecorder = () => recorder = new FakeRecorder(tooLarge);
        var window = new TicketWindow(config, client, Computer, screenshot: null);
        window.Show();

        window.OnRecordVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => recorder is { Started: true });
        recorder!.ReachLimit();
        await HeadlessApp.Settle(() => window.VideoError.IsVisible);

        Assert.Equal(TicketForm.VideoTooLarge, window.VideoError.Text);
        Assert.False(window.VideoPanel.IsVisible);
        Assert.False(File.Exists(tooLarge));
        window.Close();
    });

    [Fact]
    public Task A_ticket_whose_video_the_portal_refuses_is_still_created_and_says_the_video_was_left_out() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        config.EnrollmentKey = "cp_key-for-tests";
        var portal = new FakePortal(request => new Uri(request.Url).AbsolutePath.EndsWith("/attachments")
            ? FakePortal.Reply(HttpStatusCode.RequestEntityTooLarge, """{ "error": "That file is too large.", "code": "too_large" }""")
            : HealthyPortal(request));
        using var client = Client(config, portal);
        var file = VideoFile("video.mov", 1024);
        FakeRecorder? recorder = null;
        ScreenRecording.PlatformRecorder = () => recorder = new FakeRecorder(file);
        var window = new TicketWindow(config, client, Computer, screenshot: null);
        window.Show();
        window.OnRecordVideo(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => recorder is { Started: true });
        recorder!.ReachLimit();
        await HeadlessApp.Settle(() => window.VideoPanel.IsVisible);
        window.SummaryBox.Text = "Printer";
        window.DescriptionBox.Text = "Offline.";

        window.OnSubmit(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.DonePanel.IsVisible);

        Assert.Equal("Ticket #4821 created", window.DoneTitle.Text);
        Assert.EndsWith(TicketForm.VideoNotSent, window.DoneMessage.Text);
        Assert.False(File.Exists(file));
        window.Close();
    });

    [Fact]
    public async Task The_video_window_records_as_it_opens_shows_the_time_and_Stop_saves()
    {
        var file = VideoFile("video.mov", 1024);
        var recorder = new FakeRecorder(file);
        Task<RecordingResult>? result = null;
        await HeadlessApp.Run(async () =>
        {
            var config = SampleConfig();
            var window = new RecordVideoWindow(config, recorder);
            result = window.RecordAsync();
            HeadlessApp.Picture(window, "record-video");

            Assert.True(recorder.Started);
            Assert.Equal(VideoForm.Title(config), window.Title);
            Assert.Equal((380, 200 + Glass.TitleBarHeight), (window.Width, window.Height)); // its content, plus the title strip it now runs under
            Assert.True(window.Topmost);
            Assert.Equal(VideoForm.Heading, window.Heading.Text);
            Assert.Equal(VideoForm.Instructions, window.Status.Text);
            Assert.Equal("0:00", window.Elapsed.Text);
            Assert.Equal(VideoForm.CancelLabel, window.CancelButton.Content);
            Assert.Equal(VideoForm.StopLabel, window.StopButton.Content);
            Assert.False(result.IsCompleted);

            window.Stop();
            await HeadlessApp.Settle(() => result.IsCompleted);
            Assert.False(window.IsVisible);
        });

        Assert.Equal(new RecordingResult(Cancelled: false, FilePath: file), await result!);
    }

    [Fact]
    public async Task Closing_the_video_window_cancels_and_stops_the_recorder()
    {
        var recorder = new FakeRecorder(null);
        Task<RecordingResult>? result = null;
        await HeadlessApp.Run(() =>
        {
            var window = new RecordVideoWindow(SampleConfig(), recorder);
            result = window.RecordAsync();
            window.Close();
        });

        Assert.Equal(new RecordingResult(Cancelled: true, FilePath: null), await result!);
        Assert.True(recorder.Abandoned);
    }

    [Fact]
    public Task An_incomplete_ticket_is_not_sent_and_each_missing_field_says_so() => HeadlessApp.Run(() =>
    {
        var config = SampleConfig();
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(config, portal);
        var window = new TicketWindow(config, client, Computer, screenshot: null);
        window.Show();
        window.EmailBox.Text = "not an address";

        window.OnSubmit(window, new Avalonia.Interactivity.RoutedEventArgs());
        HeadlessApp.Picture(window, "ticket-errors");

        var expected = TicketForm.Validate("", "", "Marcus Oyelaran", "not an address");
        Assert.Equal(["contactEmail", "description", "summary"], expected.Keys.Order());
        Assert.True(window.SummaryError.IsVisible);
        Assert.Equal(expected["summary"], window.SummaryError.Text);
        Assert.True(window.DescriptionError.IsVisible);
        Assert.True(window.EmailError.IsVisible);
        Assert.False(window.NameError.IsVisible);
        Assert.False(window.ErrorBar.IsVisible);
        Assert.Empty(portal.Requests);
        window.Close();
    });

    [Fact]
    public Task A_complete_ticket_is_sent_and_the_form_says_which_ticket_was_created() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        config.EnrollmentKey = "cp_key-for-tests";
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(config, portal);
        var screenshot = Jpeg();
        var window = new TicketWindow(config, client, Computer, screenshot);
        window.Show();
        window.SummaryBox.Text = "Printer will not print";
        window.DescriptionBox.Text = "Front desk printer shows offline.";
        window.UrgencyBox.SelectedIndex = 2;
        window.UsersAffectedBox.Text = "3";
        window.PhoneBox.Text = "555-0100";
        window.ScreenshotCheck.IsChecked = true;

        window.OnSubmit(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.DonePanel.IsVisible);
        HeadlessApp.Picture(window, "ticket-done");

        Assert.True(window.DonePanel.IsVisible);
        Assert.False(window.FormPanel.IsVisible);
        Assert.Equal("Ticket #4821 created", window.DoneTitle.Text);
        Assert.True(window.OpenPortalButton.IsVisible);

        var sent = portal.Requests.Single(request => new Uri(request.Url).AbsolutePath == "/api/agent/tickets").Json;
        Assert.Equal("Printer will not print", sent.GetProperty("summary").GetString());
        Assert.Equal("Front desk printer shows offline.", sent.GetProperty("description").GetString());
        Assert.Equal(TicketForm.Urgencies[2].Value, sent.GetProperty("urgency").GetString());
        Assert.Equal("555-0100", sent.GetProperty("phone").GetString());
        Assert.Equal("Marcus Oyelaran", sent.GetProperty("contactName").GetString());
        Assert.Equal("marcus@example.com", sent.GetProperty("contactEmail").GetString());
        Assert.Equal("Front-Desk-iMac", sent.GetProperty("environment").GetProperty("Computer name").GetString());
        Assert.Equal(Convert.ToBase64String(screenshot), sent.GetProperty("screenshot").GetProperty("data").GetString());
        window.Close();
    });

    [Fact]
    public Task A_ticket_the_portal_refuses_shows_the_portals_reasons_on_the_form() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        config.EnrollmentKey = "cp_key-for-tests";
        var portal = new FakePortal(request => new Uri(request.Url).AbsolutePath == "/api/agent/tickets"
            ? FakePortal.Reply(HttpStatusCode.BadRequest, """{ "error": "Check the form.", "code": "validation", "fields": { "summary": "Too long.", "other": "Something else." } }""")
            : HealthyPortal(request));
        using var client = Client(config, portal);
        var window = new TicketWindow(config, client, Computer, screenshot: null);
        window.Show();
        window.SummaryBox.Text = "Printer";
        window.DescriptionBox.Text = "Offline.";

        window.OnSubmit(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.SummaryError.IsVisible || window.ErrorBar.IsVisible);

        Assert.True(window.FormPanel.IsVisible);
        Assert.Equal("Too long.", window.SummaryError.Text);
        Assert.True(window.SummaryError.IsVisible);
        Assert.True(window.ErrorBar.IsVisible); // what has no field of its own is not lost
        Assert.Equal(TicketForm.SendLabel, window.SubmitButton.Content);
        Assert.True(window.SubmitButton.IsEnabled);
        window.Close();
    });

    // ---------- Setup ----------

    [Fact]
    public Task Setup_asks_for_the_portal_address_only_when_the_program_came_without_one() => HeadlessApp.Run(() =>
    {
        var withAddress = SampleConfig();
        using var client = Client(withAddress, new FakePortal(HealthyPortal));
        var window = new SetupWindow(withAddress, client);
        window.Show();
        HeadlessApp.Picture(window, "setup");
        Assert.Equal(SetupForm.Title(withAddress), window.Heading.Text);
        Assert.Equal(SetupForm.Explanation, window.Explanation.Text);
        Assert.False(window.ServerPanel.IsVisible);
        window.Close();

        var without = SampleConfig();
        without.ServerUrl = "";
        using var second = Client(without, new FakePortal(HealthyPortal));
        var asking = new SetupWindow(without, second);
        asking.Show();
        HeadlessApp.Picture(asking, "setup-with-address");
        Assert.True(asking.ServerPanel.IsVisible);
        asking.Close();
    });

    [Fact]
    public Task A_wrong_enrollment_key_is_refused_and_nothing_is_kept() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        config.EnrollmentKey = "";
        using var client = Client(config, new FakePortal(HealthyPortal));
        var window = new SetupWindow(config, client);
        var completed = 0;
        window.Completed += () => completed++;
        window.Show();
        window.KeyBox.Text = "cp_wrong-key-0000";

        window.OnSetUp(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => window.ErrorBar.IsVisible);
        HeadlessApp.Picture(window, "setup-refused");

        Assert.True(window.ErrorBar.IsVisible);
        Assert.Equal(SetupForm.KeyRejected, window.ErrorBarText.Text);
        Assert.Equal("", config.EnrollmentKey);
        Assert.Equal(0, completed);
        Assert.True(window.SetUpButton.IsEnabled);
        window.Close();
    });

    [Fact]
    public Task The_right_enrollment_key_sets_the_computer_up() => HeadlessApp.Run(async () =>
    {
        var config = SampleConfig();
        config.EnrollmentKey = "";
        using var client = Client(config, new FakePortal(HealthyPortal));
        var window = new SetupWindow(config, client);
        var completed = 0;
        var closed = false;
        window.Completed += () => completed++;
        window.Closed += (_, _) => closed = true;
        window.Show();
        window.KeyBox.Text = "  cp_right-key-1234  ";

        window.OnSetUp(window, new Avalonia.Interactivity.RoutedEventArgs());
        await HeadlessApp.Settle(() => closed);

        Assert.True(closed);
        Assert.Equal(1, completed);
        Assert.Equal("cp_right-key-1234", config.EnrollmentKey);
    });

    // ---------- Mail without a mail program ----------

    [Fact]
    public Task The_message_window_starts_from_the_items_subject_and_text_and_names_what_is_attached() => HeadlessApp.Run(() =>
    {
        var config = SampleConfig();
        var item = new MenuItemConfig { Type = ActionType.MailNoClient, Text = "Send to support", SmtpServer = "mail.example.com", MailTo = "help@example.com" };
        var window = new MessageWindow(config, item, "Help from Front-Desk-iMac", "Hello,\n", ["/tmp/ClearPath-screenshot.jpg"]);
        window.Show();
        HeadlessApp.Picture(window, "message");

        Assert.Equal(MessageForm.Title(config, item), window.Title);
        Assert.Equal((520, 520 + Glass.TitleBarHeight), (window.Width, window.Height)); // its content, plus the title strip it now runs under
        Assert.Equal("Send to support", window.Heading.Text);
        Assert.Equal("Help from Front-Desk-iMac", window.SubjectBox.Text);
        Assert.Equal("Hello,\n", window.BodyBox.Text);
        Assert.True(window.AttachmentNote.IsVisible);
        Assert.Equal("Attached: ClearPath-screenshot.jpg", window.AttachmentNote.Text);
        window.Close();
    });

    [Fact]
    public Task An_empty_message_is_not_sent() => HeadlessApp.Run(() =>
    {
        var config = SampleConfig();
        var item = new MenuItemConfig { Type = ActionType.MailNoClient, Text = "Send to support", SmtpServer = "mail.example.com", MailTo = "help@example.com" };
        var window = new MessageWindow(config, item, "Subject", "   ", []);
        window.Show();

        window.OnSend(window, new Avalonia.Interactivity.RoutedEventArgs());

        Assert.True(window.ErrorBar.IsVisible);
        Assert.Equal(MessageForm.EmptyMessage, window.ErrorBarText.Text);
        Assert.False(window.AttachmentNote.IsVisible);
        Assert.True(window.SendButton.IsEnabled);
        window.Close();
    });

    // ---------- Recording ----------

    [Fact]
    public async Task The_recording_window_waits_for_Start_and_closing_it_cancels()
    {
        Task<RecordingResult>? result = null;
        await HeadlessApp.Run(() =>
        {
            var config = SampleConfig();
            var window = new RecordStepsWindow(config);
            result = window.RecordAsync();
            HeadlessApp.Picture(window, "record");

            Assert.Equal(RecordForm.Title(config), window.Title);
            Assert.Equal((360, 190 + Glass.TitleBarHeight), (window.Width, window.Height)); // its content, plus the title strip it now runs under
            Assert.True(window.Topmost);
            Assert.Equal(RecordForm.Heading, window.Heading.Text);
            Assert.Equal(RecordForm.Instructions, window.Status.Text);
            Assert.Equal(RecordForm.StartLabel, window.ActionButton.Content);
            Assert.False(result.IsCompleted);
            window.Close();
        });

        Assert.Equal(new RecordingResult(Cancelled: true, FilePath: null), await result!);
    }

    // ---------- Messages ----------

    [Fact]
    public Task A_message_box_shows_its_text_and_an_OK_button() => HeadlessApp.Run(() =>
    {
        var window = Alerts.Build("BMB Solutions ClearPath", AppSession.NotSetUpText, isError: true);
        window.Show();
        HeadlessApp.Picture(window, "alert");

        Assert.Equal("BMB Solutions ClearPath", window.Title);
        Assert.Contains(AppSession.NotSetUpText, Texts(window));
        var ok = Assert.Single(All<Button>(window));
        Assert.Equal("OK", ok.Content);
        ok.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Assert.False(window.IsVisible);
    });

    // ---------- The pieces around the windows ----------

    [Fact]
    public Task Each_state_of_the_agent_has_its_own_menu_bar_icon() => HeadlessApp.Run(() =>
    {
        foreach (var status in Enum.GetValues<AgentStatus>())
        {
            Assert.NotNull(TrayImages.For(status, customIconPath: null));
        }
        Assert.NotNull(TrayImages.For(AgentStatus.Normal, folder.File("missing.png"))); // a missing custom icon falls back
        Assert.NotNull(TrayImages.WindowIcon());
    });

    [Theory]
    [InlineData("#102030", 0xFF, 0x10, 0x20, 0x30)]
    [InlineData("80102030", 0x80, 0x10, 0x20, 0x30)]
    public void Colours_are_read_the_way_the_Windows_edition_reads_them(string text, byte a, byte r, byte g, byte b) =>
        Assert.Equal(Avalonia.Media.Color.FromArgb(a, r, g, b), WindowHelpers.ParseColor(text));

    [Theory]
    [InlineData("")]
    [InlineData("blue")]
    [InlineData("#12345")]
    public void A_colour_that_cannot_be_read_falls_back_to_the_theme(string text) => Assert.Null(WindowHelpers.ParseColor(text));

    [Fact]
    public void Screenshots_from_several_displays_are_joined_and_kept_under_the_size_limit()
    {
        using var left = new SkiaSharp.SKBitmap(400, 300);
        using var right = new SkiaSharp.SKBitmap(200, 150);
        left.Erase(SkiaSharp.SKColors.Red);
        right.Erase(SkiaSharp.SKColors.Blue);

        using var whole = MacScreenshot.Join([left, right]);

        Assert.Equal((600, 300), (whole.Width, whole.Height));
        Assert.Equal(SkiaSharp.SKColors.Red, whole.GetPixel(10, 10));
        Assert.Equal(SkiaSharp.SKColors.Blue, whole.GetPixel(410, 10));
        Assert.Equal(SkiaSharp.SKColors.Black, whole.GetPixel(410, 200)); // below the smaller display

        var jpeg = MacScreenshot.EncodeToFit(whole)!;
        Assert.Equal([0xFF, 0xD8], jpeg[..2]);
        Assert.True(jpeg.Length <= ScreenCapture.MaxBytes);

        // A limit nothing fits under: the picture is left out rather than sent oversized.
        Assert.Null(MacScreenshot.EncodeToFit(whole, maxBytes: 10));
        // A tight limit is met by the later, smaller attempts.
        var full = MacScreenshot.EncodeToFit(whole, maxBytes: int.MaxValue)!;
        using var noisy = new SkiaSharp.SKBitmap(1200, 900);
        var random = new Random(1);
        for (var y = 0; y < noisy.Height; y++)
            for (var x = 0; x < noisy.Width; x++)
                noisy.SetPixel(x, y, new SkiaSharp.SKColor((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
        var large = MacScreenshot.EncodeToFit(noisy, maxBytes: int.MaxValue)!;
        var squeezed = MacScreenshot.EncodeToFit(noisy, maxBytes: large.Length / 3)!;
        Assert.True(squeezed.Length <= large.Length / 3);
        Assert.NotEmpty(full);
    }
}
