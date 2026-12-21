using System.Diagnostics;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>Records what the shared session asks an edition's windows to do.</summary>
internal sealed class FakeShell : IAppShell
{
    public List<string> Calls { get; } = [];
    public bool TicketIsOpen { get; set; }
    public RecordingResult Recording { get; set; } = new(Cancelled: false, FilePath: null);
    public (MenuItemConfig Item, string Subject, string Body, IReadOnlyList<string> Attachments)? Message { get; private set; }

    public void HidePopup() => Calls.Add("HidePopup");
    public void ShowError(string text) => Calls.Add($"ShowError: {text}");
    public void ShowInfo(string text) => Calls.Add($"ShowInfo: {text}");

    public bool BringTicketToFront()
    {
        Calls.Add("BringTicketToFront");
        return TicketIsOpen;
    }

    public void ShowSetup() => Calls.Add("ShowSetup");
    public void ShowTicket(SystemInfo info, byte[]? screenshot) => Calls.Add($"ShowTicket: screenshot {(screenshot is null ? "none" : $"{screenshot.Length} bytes")}");

    public Task<RecordingResult> RecordStepsAsync()
    {
        Calls.Add("RecordSteps");
        return Task.FromResult(Recording);
    }

    public void ShowMessage(MenuItemConfig item, string subject, string body, IReadOnlyList<string> attachments)
    {
        Calls.Add("ShowMessage");
        Message = (item, subject, body, attachments);
    }
}

/// <summary>
/// What the app does when a menu item is chosen. Both editions run this same code and only draw the windows it asks
/// for, so a behaviour tested here holds for Windows and macOS alike.
/// </summary>
[Collection("Session")] // these tests swap process-wide hooks, so they do not run beside each other
public sealed class AppSessionTests : IDisposable
{
    private readonly TempFolder folder = new();
    private readonly List<ProcessStartInfo> started = [];
    private readonly FakeShell shell = new();
    private bool startSucceeds = true;

    public AppSessionTests()
    {
        Directory.CreateDirectory(folder.Path);
        ActionRunner.StartOverride = start =>
        {
            started.Add(start);
            return startSucceeds;
        };
        ScreenCapture.PlatformCapture = () => [0xFF, 0xD8, 0xFF, 0xD9];
    }

    public void Dispose()
    {
        ActionRunner.StartOverride = null;
        ScreenCapture.PlatformCapture = null;
        folder.Dispose();
    }

    private AppSession Session(AppConfig? config = null)
    {
        config ??= new AppConfig { ServerUrl = "https://clearpath.example.com", EnrollmentKey = "cp_key-for-tests" };
        var client = new ClearPathClient(config, new DeviceTokenStore(folder.File("device.dat")), new FakePortal(_ => FakePortal.Reply(System.Net.HttpStatusCode.NotFound, "{}")));
        return new AppSession(folder.Path, config, client);
    }

    [Fact]
    public void The_icons_menu_is_the_same_three_commands_on_both_editions()
    {
        var menu = AppSession.TrayMenu;

        Assert.Equal(4, menu.Count);
        Assert.Equal(("Open", TrayCommand.Open), menu[0]);
        Assert.Equal(("New support ticket", TrayCommand.NewTicket), menu[1]);
        Assert.Null(menu[2]);
        Assert.Equal(TrayCommand.Exit, menu[3]!.Value.Command);
        Assert.Equal(Platform.ExitLabel, menu[3]!.Value.Text);
    }

    [Fact]
    public void The_hover_text_follows_the_agents_state()
    {
        var config = new AppConfig { AppName = "Support", HoverText = "All well", HoverFailedText = "Agent failed", HoverUnknownText = "", MonitorNableAgent = true };
        using var session = Session(config);

        Assert.Equal(AgentStatus.Unknown, session.Status);
        Assert.Equal("Support", session.TrayState().Hover); // nothing configured for this state: the app's name

        Assert.True(session.SetStatus(AgentStatus.Failed));
        Assert.False(session.SetStatus(AgentStatus.Failed)); // unchanged: the icon is left alone
        Assert.Equal("Agent failed", session.TrayState().Hover);

        Assert.True(session.SetStatus(AgentStatus.Normal));
        Assert.Equal("All well", session.TrayState().Hover);
    }

    [Fact]
    public void An_icon_file_named_in_the_configuration_is_found_beside_it()
    {
        File.WriteAllBytes(folder.File("failed.png"), [1, 2, 3]);
        var config = new AppConfig { FailedIcon = "failed.png", Icon = "missing.png", MonitorNableAgent = true };
        using var session = Session(config);

        session.SetStatus(AgentStatus.Failed);
        Assert.Equal(Path.GetFullPath(folder.File("failed.png")), session.TrayState().IconFile);

        session.SetStatus(AgentStatus.Normal);
        Assert.Null(session.TrayState().IconFile); // not found: the built-in icon is used
    }

    [Fact]
    public async Task A_web_link_hides_the_popup_and_opens_the_address()
    {
        using var session = Session();

        await session.RunItemAsync(new MenuItemConfig { Type = ActionType.WebLink, Text = "PIN", Url = "https://startcontrol.com/pin.php" }, shell);

        Assert.Equal(["HidePopup"], shell.Calls);
        Assert.Equal("https://startcontrol.com/pin.php", Assert.Single(started).FileName);
        Assert.True(started[0].UseShellExecute);
    }

    [Fact]
    public async Task Opening_the_portal_goes_to_the_configured_address()
    {
        using var session = Session();

        await session.RunItemAsync(new MenuItemConfig { Type = ActionType.OpenPortal, Text = "Portal" }, shell);

        Assert.Equal("https://clearpath.example.com/", Assert.Single(started).FileName);
    }

    [Fact]
    public async Task Opening_the_portal_before_setup_says_so()
    {
        using var session = Session(new AppConfig());

        await session.RunItemAsync(new MenuItemConfig { Type = ActionType.OpenPortal, Text = "Portal" }, shell);

        Assert.Empty(started);
        Assert.Equal(["HidePopup", $"ShowError: {AppSession.NotSetUpText}"], shell.Calls);
    }

    [Fact]
    public async Task A_mail_link_starts_a_message_with_the_computers_name_filled_in()
    {
        using var session = Session();
        var item = new MenuItemConfig { Type = ActionType.MailLink, Text = "Email", MailTo = "help@example.com", MailSubject = "Computer: %COMPUTERNAME%", MailMessage = "Details:" };

        await session.RunItemAsync(item, shell);

        var address = Assert.Single(started).FileName;
        Assert.StartsWith("mailto:help@example.com?", address);
        Assert.Contains(Uri.EscapeDataString(SystemInfo.Collect().ComputerName), address);
        Assert.DoesNotContain("COMPUTERNAME", address);
    }

    [Fact]
    public async Task A_link_that_cannot_be_opened_is_reported()
    {
        using var session = Session();
        startSucceeds = false;

        await session.RunItemAsync(new MenuItemConfig { Type = ActionType.WebLink, Text = "PIN", Url = "https://example.com" }, shell);

        Assert.Equal(["HidePopup", "ShowError: That link could not be opened."], shell.Calls);
    }

    [Fact]
    public async Task A_separator_does_nothing()
    {
        using var session = Session();

        await session.RunItemAsync(new MenuItemConfig { Type = ActionType.Separator }, shell);

        Assert.Empty(shell.Calls);
        Assert.Empty(started);
    }

    [Fact]
    public async Task A_new_ticket_takes_the_screenshot_and_then_shows_the_form()
    {
        using var session = Session();

        await session.RunItemAsync(AppSession.NewTicketItem(), shell);

        Assert.Equal(["HidePopup", "BringTicketToFront", "ShowTicket: screenshot 4 bytes"], shell.Calls);
    }

    [Fact]
    public async Task A_second_request_for_a_ticket_brings_the_open_form_forward()
    {
        using var session = Session();
        shell.TicketIsOpen = true;

        await session.RunItemAsync(AppSession.NewTicketItem(), shell);

        Assert.Equal(["HidePopup", "BringTicketToFront"], shell.Calls);
    }

    [Fact]
    public async Task A_ticket_on_a_computer_without_its_key_asks_for_the_key_instead()
    {
        using var session = Session(new AppConfig { ServerUrl = "https://clearpath.example.com" });

        await session.RunItemAsync(AppSession.NewTicketItem(), shell);

        Assert.Equal(["HidePopup", "BringTicketToFront", "ShowSetup"], shell.Calls);
    }

    [Fact]
    public async Task A_message_without_a_mail_program_carries_the_screenshot_to_the_message_window()
    {
        using var session = Session();
        var item = new MenuItemConfig { Type = ActionType.MailNoClient, Text = "Send to support", MailSubject = "Help from %COMPUTERNAME%", MailMessage = "Hello", IncludeScreenshot = true };

        await session.RunItemAsync(item, shell);

        Assert.Equal(["HidePopup", "ShowMessage"], shell.Calls);
        var message = shell.Message!.Value;
        Assert.Same(item, message.Item);
        Assert.Equal($"Help from {SystemInfo.Collect().ComputerName}", message.Subject);
        Assert.Equal("Hello", message.Body);
        var file = Assert.Single(message.Attachments);
        try
        {
            Assert.Equal([0xFF, 0xD8, 0xFF, 0xD9], File.ReadAllBytes(file));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public async Task Cancelling_the_recording_cancels_the_message()
    {
        if (!ProblemStepsRecorder.IsAvailable) return; // no recorder on this computer: the item sends a screenshot instead
        using var session = Session();
        shell.Recording = new RecordingResult(Cancelled: true, FilePath: null);
        var item = new MenuItemConfig { Type = ActionType.MailNoClient, Text = "Send to support", IncludeProblemSteps = true };

        await session.RunItemAsync(item, shell);

        Assert.Equal(["HidePopup", "RecordSteps"], shell.Calls);
    }

    [Fact]
    public async Task A_recording_is_attached_to_the_message()
    {
        if (!ProblemStepsRecorder.IsAvailable) return;
        using var session = Session();
        shell.Recording = new RecordingResult(Cancelled: false, FilePath: folder.File("steps.zip"));
        var item = new MenuItemConfig { Type = ActionType.MailNoClient, Text = "Send to support", IncludeProblemSteps = true };

        await session.RunItemAsync(item, shell);

        Assert.Equal(["HidePopup", "RecordSteps", "ShowMessage"], shell.Calls);
        Assert.Equal([folder.File("steps.zip")], shell.Message!.Value.Attachments);
    }

    [Theory]
    [InlineData(new string[0], StartAction.Nothing)]
    [InlineData(new[] { "--show-popup" }, StartAction.Popup)]
    [InlineData(new[] { "--show-ticket" }, StartAction.Ticket)]
    [InlineData(new[] { "--show-ticket", "--show-popup" }, StartAction.Ticket)]
    public void What_is_shown_at_start_follows_the_command_line(string[] args, StartAction expected)
    {
        using var session = Session(); // has its key, so setup is not offered

        Assert.Equal(expected, session.StartActionFor(args));
    }
}
