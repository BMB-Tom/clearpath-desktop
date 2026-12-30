namespace ClearPath.Desktop.Core;

/// <summary>
/// What each edition must be able to show. The decisions about when to show it are made once, in
/// <see cref="AppSession"/>, so the Windows and macOS apps cannot come to behave differently.
/// </summary>
public interface IAppShell
{
    void HidePopup();
    void ShowError(string text);
    void ShowInfo(string text);

    /// <summary>Brings an open ticket form to the front. Returns false when none is open.</summary>
    bool BringTicketToFront();

    /// <summary>Opens the window that asks for the company's enrollment key.</summary>
    void ShowSetup();

    /// <summary>Opens the ticket form. The screenshot was taken just before, and is only sent if the person ticks the box.</summary>
    void ShowTicket(SystemInfo info, byte[]? screenshot);

    /// <summary>Shows the small Start/Stop window and completes when the person has finished or cancelled.</summary>
    Task<RecordingResult> RecordStepsAsync();

    /// <summary>Opens the window for a message that is sent straight to a mail server.</summary>
    void ShowMessage(MenuItemConfig item, string subject, string body, IReadOnlyList<string> attachments);
}

/// <summary>The entries of the icon's own menu.</summary>
public enum TrayCommand
{
    Open,
    NewTicket,
    Exit,
}

/// <summary>What the app does straight after starting.</summary>
public enum StartAction
{
    Nothing,
    Setup,
    Ticket,
    Popup,
}

/// <summary>
/// The running app without its windows: the configuration, the connection to the portal, the agent's state, and what
/// every menu item does. Both editions hold one of these and supply an <see cref="IAppShell"/> for the windows.
/// </summary>
public sealed class AppSession : IDisposable
{
    public const string ConfigUnreadableText = "The ClearPath configuration file could not be read. Contact your IT support.";
    public const string NotSetUpText = "ClearPath is not set up on this computer yet. Contact your IT support.";
    public const string ItemFailedText = "That did not work. Please try again, or contact your IT support another way.";
    public const string AttachFileText = "A new message has been started. Attach the highlighted file to it before sending.";
    public const string AboutHeading = "About this computer";

    private readonly string applicationFolder;
    private bool busyWithItem;

    public AppSession(string applicationFolder)
    {
        this.applicationFolder = applicationFolder;
        ConfigFolder = applicationFolder;
        try
        {
            var (loaded, path) = AppConfig.Load(applicationFolder);
            Config = loaded;
            ConfigPath = path;
            if (path is not null) ConfigFolder = Path.GetDirectoryName(path) ?? ConfigFolder;
            Log.Info($"ClearPath started. Configuration: {path ?? "defaults"}");
        }
        catch (Exception exception)
        {
            Log.Error("The configuration file could not be read; using defaults", exception);
            ConfigUnreadable = true;
        }
        Client = new ClearPathClient(Config);
        Status = Config.MonitorNableAgent ? AgentStatus.Unknown : AgentStatus.Normal;
    }

    /// <summary>For the tests: a session over a given configuration, without looking for files on this computer.</summary>
    internal AppSession(string applicationFolder, AppConfig config, ClearPathClient? client = null)
    {
        this.applicationFolder = applicationFolder;
        ConfigFolder = applicationFolder;
        Config = config;
        Client = client ?? new ClearPathClient(config);
        Status = config.MonitorNableAgent ? AgentStatus.Unknown : AgentStatus.Normal;
    }

    public AppConfig Config { get; } = AppConfig.Default();
    public string? ConfigPath { get; private set; }
    public string ConfigFolder { get; }
    public ClearPathClient Client { get; }
    public AgentStatus Status { get; private set; }

    /// <summary>True when the file exists but could not be read, and the defaults are in use. The person is told once.</summary>
    public bool ConfigUnreadable { get; }

    /// <summary>How often the agent's state is looked at again.</summary>
    public static TimeSpan StatusInterval { get; } = TimeSpan.FromSeconds(60);

    public static MenuItemConfig NewTicketItem() => new() { Type = ActionType.NewTicket, Text = "New support ticket" };

    /// <summary>The icon's own menu. A null entry is a separator.</summary>
    public static IReadOnlyList<(string Text, TrayCommand Command)?> TrayMenu { get; } =
    [
        ("Open", TrayCommand.Open),
        ("New support ticket", TrayCommand.NewTicket),
        null,
        (Platform.ExitLabel, TrayCommand.Exit),
    ];

    // ---------- Starting ----------

    /// <summary>
    /// What to show at start. A computer that was installed without its enrollment key asks for it, once per user;
    /// after that the question only comes back when they try to create a ticket, so it does not nag at every sign-in.
    /// </summary>
    public StartAction StartActionFor(string[] args)
    {
        if (Client.NeedsEnrollmentKey && FirstTimeSetupIsOffered()) return StartAction.Setup;
        if (CommandLine.Has(args, "--show-ticket")) return StartAction.Ticket;
        if (CommandLine.Has(args, "--show-popup")) return StartAction.Popup;
        return StartAction.Nothing;
    }

    /// <summary>
    /// What to show at start, decided once a computer that has no key but has an N-able agent has asked the portal to
    /// recognize it. Recognized, it needs nothing more; refused, it is asked for its key now, as a computer without an
    /// agent is. A computer with a key, or one this user has already enrolled, does not wait for anything.
    /// </summary>
    public async Task<StartAction> StartActionAsync(string[] args)
    {
        await Client.TryEnrollThroughAgentAsync();
        return StartActionFor(args);
    }

    private static bool FirstTimeSetupIsOffered()
    {
        var marker = Path.Combine(Log.Folder, "setup-asked");
        try
        {
            if (File.Exists(marker)) return false;
            Directory.CreateDirectory(Log.Folder);
            File.WriteAllText(marker, "");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("Could not record that setup was offered", exception);
        }
        return true;
    }

    /// <summary>
    /// Keeps the typed key for the other people who use this computer, where this user is allowed to write the
    /// configuration. Where they are not, this user stays set up (the portal's token is theirs) and the next person is asked.
    /// </summary>
    public void SaveTypedKey()
    {
        var target = ConfigPath ?? AppConfig.MachineConfigPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, Config.ToJson());
            ConfigPath = target;
            Log.Info($"Saved the enrollment key to {target}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Info($"The enrollment key was not saved to {target} ({exception.GetType().Name}); it applies to this user only.");
        }
    }

    // ---------- Icon and agent status ----------

    /// <summary>Records the agent's state as just read. Returns true when it changed and the icon needs updating.</summary>
    public bool SetStatus(AgentStatus value)
    {
        if (value == Status) return false;
        Status = value;
        Log.Info($"N-able agent status: {Status}");
        // The portal is told now rather than at the next regular check-in.
        if (checkInNow.CurrentCount == 0) checkInNow.Release();
        return true;
    }

    // ---------- Check-ins ----------

    /// <summary>How long after starting the portal is first told that ClearPath is running here, and how often after that.</summary>
    public static TimeSpan FirstCheckIn { get; } = TimeSpan.FromSeconds(30);
    public static TimeSpan CheckInInterval { get; } = TimeSpan.FromMinutes(30);

    private readonly SemaphoreSlim checkInNow = new(0, 1);

    /// <summary>For the tests: the waits to use instead of the real ones.</summary>
    internal (TimeSpan First, TimeSpan Interval)? CheckInTimes { get; set; }

    /// <summary>
    /// Starts telling the portal, every half hour and whenever the N-able agent's state changes, that ClearPath is
    /// running here and how the agent is doing. That is what BMB's staff see on the portal's Devices page. Each
    /// computer waits a little differently, so an office full of them does not check in at the same moment.
    /// </summary>
    public void StartCheckIns()
    {
        var cancellation = updateChecks.Token;
        var (first, interval) = CheckInTimes ?? (FirstCheckIn + TimeSpan.FromSeconds(Random.Shared.Next(0, 30)), CheckInInterval);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(first, cancellation);
                while (true)
                {
                    // A change of state noted before this check-in is carried by it.
                    checkInNow.Wait(0, cancellation);
                    await CheckInAsync(cancellation);
                    var wait = CheckInTimes is null ? interval + TimeSpan.FromSeconds(Random.Shared.Next(0, 300)) : interval;
                    await checkInNow.WaitAsync(wait, cancellation);
                }
            }
            catch (OperationCanceledException)
            {
                // the app is closing
            }
        }, cancellation);
    }

    /// <summary>Checks in once. Returns whether the portal took it. It never throws for a portal that is away or says no.</summary>
    public async Task<bool> CheckInAsync(CancellationToken cancellation = default)
    {
        try
        {
            return await Client.CheckInAsync(Config.MonitorNableAgent ? Status : null, cancellation);
        }
        catch (Exception exception) when (exception is ClearPathException or IOException or InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>The icon's hover text and, when the configuration names one, its icon file for the current state.</summary>
    public (string Hover, string? IconFile) TrayState()
    {
        var (hover, iconFile) = Status switch
        {
            AgentStatus.Failed => (Config.HoverFailedText, Config.FailedIcon),
            AgentStatus.Unknown => (Config.HoverUnknownText, Config.UnknownIcon),
            _ => (Config.HoverText, Config.Icon),
        };
        return (hover.Length > 0 ? hover : Config.AppName, ResolveFile(iconFile));
    }

    // ---------- What the popup shows (static, so a window can be drawn from a configuration alone) ----------

    /// <summary>
    /// The small label at the top of the popup saying whether this computer is being looked after. Null when the
    /// configuration does not ask for the agent to be watched, so nothing is claimed that is not known.
    /// </summary>
    public static (string Label, AgentStatus Status)? StatusChip(AppConfig config, AgentStatus status) => !config.MonitorNableAgent ? null : status switch
    {
        AgentStatus.Normal => (MonitoringOn, status),
        AgentStatus.Failed => (MonitoringStopped, status),
        _ => (MonitoringUnknown, status),
    };

    public (string Label, AgentStatus Status)? StatusChip() => StatusChip(Config, Status);

    public const string MonitoringOn = "Monitoring on";
    public const string MonitoringStopped = "Monitoring stopped";
    public const string MonitoringUnknown = "Monitoring not found";

    /// <summary>The quiet line at the foot of the popup: which program this is and its version, for when support asks.</summary>
    public static string FooterText(AppConfig config, SystemInfo info) => info.AppVersion.Length > 0 ? $"{config.AppName} {info.AppVersion}" : config.AppName;

    /// <summary>The popup's title: the configured header, or the program's name when there is none.</summary>
    public static string PopupTitle(AppConfig config) => config.HeaderText.Trim().Length > 0 ? config.HeaderText.Trim() : config.AppName;

    /// <summary>
    /// How wide the popup is. The configuration's width comes from Connect2Help, whose popup was a plain list; the
    /// cards need a little more room, so anything narrower is widened to the design's width.
    /// </summary>
    public static int PopupWidth(AppConfig config) => Math.Clamp(config.Width, Design.PopupWidth, 600);

    /// <summary>
    /// The menu as the popup lays it out: the ticket item stands alone as the main button, the other items sit
    /// together in cards, and a separator in the configuration starts a new card.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<MenuItemConfig>> PopupGroups(AppConfig config)
    {
        var groups = new List<IReadOnlyList<MenuItemConfig>>();
        var open = new List<MenuItemConfig>();
        void Close()
        {
            if (open.Count > 0) groups.Add(open);
            open = [];
        }
        foreach (var item in config.Items)
        {
            if (item.Type == ActionType.Separator)
            {
                Close();
            }
            else if (item.Type == ActionType.NewTicket)
            {
                Close();
                groups.Add([item]);
            }
            else
            {
                open.Add(item);
            }
        }
        Close();
        return groups;
    }

    /// <summary>Icon and logo files named in the configuration may be absolute or relative to the configuration file.</summary>
    public string? ResolveFile(string file)
    {
        if (string.IsNullOrWhiteSpace(file)) return null;
        var expanded = Placeholders.ExpandVariables(file);
        foreach (var candidate in new[] { expanded, Path.Combine(ConfigFolder, expanded), Path.Combine(applicationFolder, expanded) })
        {
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        return null;
    }

    // ---------- Menu actions ----------

    /// <summary>Carries out one menu item. Every action type goes through here, whether it came from the popup or the icon's menu.</summary>
    public async Task RunItemAsync(MenuItemConfig item, IAppShell shell)
    {
        if (item.Type == ActionType.Separator || busyWithItem) return;
        busyWithItem = true;
        try
        {
            shell.HidePopup();
            var info = SystemInfo.Collect();
            if (item.WriteToEventLog)
            {
                ActionRunner.WriteEventLog(Config.AppName, $"\"{item.Text}\" was selected by {info.UserName} on {info.ComputerName}.");
            }
            await RunAsync(item, info, shell);
        }
        catch (Exception exception)
        {
            Log.Error($"Menu item \"{item.Text}\" failed", exception);
            shell.ShowError(ItemFailedText);
        }
        finally
        {
            busyWithItem = false;
        }
    }

    private async Task RunAsync(MenuItemConfig item, SystemInfo info, IAppShell shell)
    {
        string Fill(string text, bool forUrl = false) => Placeholders.Expand(text, info.ComputerName, NableAgent.Read(), forUrl);

        switch (item.Type)
        {
            case ActionType.WebLink:
                if (!ActionRunner.OpenLink(Fill(item.Url, forUrl: true))) shell.ShowError("That link could not be opened.");
                break;

            case ActionType.OpenPortal:
                if (!ActionRunner.OpenLink(Config.ServerUrl.Trim())) shell.ShowError(NotSetUpText);
                break;

            case ActionType.MailLink:
                if (!ActionRunner.OpenLink(Mailto.Build(item.MailTo, item.MailCc, item.MailBcc, Fill(item.MailSubject), Fill(item.MailMessage))))
                    shell.ShowError("No mail program could be opened.");
                break;

            case ActionType.LocalCommand:
                if (!ActionRunner.RunCommand(Fill(item.Url), Fill(item.CommandArgs))) shell.ShowError("That program could not be started.");
                break;

            case ActionType.NewTicket:
                await ShowTicketAsync(info, shell);
                break;

            case ActionType.MailAttach:
            {
                var attachments = await CollectAttachmentsAsync(item, shell);
                if (attachments is null) return; // cancelled
                var subject = Fill(item.MailSubject);
                var body = Fill(item.MailMessage);
                if (await MailCompose.ComposeAsync(item.MailTo, item.MailCc, item.MailBcc, subject, body, attachments)) return;
                // The mail program cannot be handed the file: start an ordinary message and show the person the file to attach.
                ActionRunner.OpenLink(Mailto.Build(item.MailTo, item.MailCc, item.MailBcc, subject, body));
                if (attachments.Count > 0)
                {
                    ActionRunner.RevealFile(attachments[0]);
                    shell.ShowInfo(AttachFileText);
                }
                break;
            }

            case ActionType.MailNoClient:
            {
                var attachments = await CollectAttachmentsAsync(item, shell);
                if (attachments is null) return;
                shell.ShowMessage(item, Fill(item.MailSubject), Fill(item.MailMessage), attachments);
                break;
            }
        }
    }

    private async Task ShowTicketAsync(SystemInfo info, IAppShell shell)
    {
        if (shell.BringTicketToFront()) return;
        if (Client.NeedsEnrollmentKey)
        {
            shell.ShowSetup();
            return;
        }
        // Take the picture before the form appears, so it shows the problem and not the form. It is only sent if the
        // person ticks the box.
        await Task.Delay(250);
        var screenshot = await Task.Run(ScreenCapture.CaptureJpeg);
        shell.ShowTicket(info, screenshot);
    }

    /// <summary>
    /// Gathers the screenshot and/or problem recording a mail item asks for, as files. Returns null if the person
    /// cancelled the recording.
    /// </summary>
    private static async Task<IReadOnlyList<string>?> CollectAttachmentsAsync(MenuItemConfig item, IAppShell shell)
    {
        var files = new List<string>();
        var wantScreenshot = item.IncludeScreenshot;
        if (item.IncludeProblemSteps)
        {
            if (ProblemStepsRecorder.IsAvailable)
            {
                var recording = await shell.RecordStepsAsync();
                if (recording.Cancelled) return null;
                if (recording.FilePath is not null) files.Add(recording.FilePath);
                else wantScreenshot = true; // nothing was saved: send a picture instead
            }
            else
            {
                wantScreenshot = true; // there is no recorder on this computer
            }
        }
        if (wantScreenshot)
        {
            await Task.Delay(250); // let the popup finish disappearing
            if (await Task.Run(ScreenCapture.CaptureJpeg) is { } jpeg) files.Insert(0, ScreenCapture.SaveToTempFile(jpeg));
        }
        return files;
    }

    // ---------- Updates ----------

    /// <summary>How long after starting the first look for a newer version is taken, and how often after that.</summary>
    public static TimeSpan FirstUpdateCheck { get; } = TimeSpan.FromSeconds(45);
    public static TimeSpan UpdateCheckInterval { get; } = TimeSpan.FromHours(6);

    private readonly CancellationTokenSource updateChecks = new();
    private Updater? updater;
    private bool installingUpdate;
    private string? updateStatus;

    /// <summary>The newer version that was found, if any.</summary>
    public AvailableUpdate? Update { get; private set; }

    /// <summary>Raised when a newer version is found (once for each version). Not on the window thread.</summary>
    public event Action<AvailableUpdate>? UpdateFound;

    /// <summary>For the tests: where to look for releases instead of GitHub.</summary>
    internal HttpMessageHandler? UpdateHandler { get; set; }

    private Updater Updater => updater ??= new Updater(Config.UpdateRepository, SystemInfo.Collect().AppVersion, handler: UpdateHandler);

    /// <summary>
    /// Starts looking for newer versions: shortly after the app starts, then a few times a day. Each computer waits
    /// a little differently, so an office full of them does not ask at the same moment.
    /// </summary>
    public void StartUpdateChecks()
    {
        if (!Config.CheckForUpdates) return;
        var cancellation = updateChecks.Token;
        // An installer that replaced the app could not tidy up after itself: remove what earlier updates left behind.
        _ = Task.Run(() =>
        {
            try
            {
                foreach (var folder in Directory.EnumerateDirectories(Path.GetTempPath(), "ClearPath-update-*"))
                {
                    if (Directory.GetCreationTimeUtc(folder) < DateTime.UtcNow.AddDays(-1)) Updater.Discard(folder);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // nothing to tidy
            }
        });
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(FirstUpdateCheck + TimeSpan.FromSeconds(Random.Shared.Next(0, 60)), cancellation);
                while (true)
                {
                    await CheckForUpdateAsync(cancellation);
                    await Task.Delay(UpdateCheckInterval + TimeSpan.FromMinutes(Random.Shared.Next(0, 30)), cancellation);
                }
            }
            catch (OperationCanceledException)
            {
                // the app is closing
            }
        }, cancellation);
    }

    /// <summary>Looks once. Returns the newer version, or null.</summary>
    public async Task<AvailableUpdate?> CheckForUpdateAsync(CancellationToken cancellation = default)
    {
        var found = await Updater.CheckAsync(cancellation);
        if (found is null || found.Version == Update?.Version) return Update;
        Update = found;
        Log.Info($"Version {found.Version} is available.");
        UpdateFound?.Invoke(found);
        return found;
    }

    /// <summary>What the popup shows about the newer version; null when there is none.</summary>
    public UpdateOffer? UpdateOffer => Update is { } update ? new UpdateOffer(update, UpdateInstall.CanInstallFrom(applicationFolder), installingUpdate, updateStatus, InstallUpdateAsync) : null;

    /// <summary>
    /// Whether to tell the person about this version with a notification. True once for each version and user, so the
    /// notification does not come back every time the app starts; the popup goes on showing the update regardless.
    /// </summary>
    public bool AnnounceOnce(AvailableUpdate update, string? stateFile = null)
    {
        var file = stateFile ?? Path.Combine(Log.Folder, "update-announced.txt");
        try
        {
            if (File.Exists(file) && File.ReadAllText(file).Trim() == update.Version) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, update.Version);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("Could not note that an update was announced", exception);
        }
        return true;
    }

    /// <summary>Downloads the update, checks it and hands it to the system's installer. Returns what to tell the person when it did not work.</summary>
    public async Task<string?> InstallUpdateAsync(IProgress<string> progress)
    {
        if (Update is not { } update || installingUpdate) return updateStatus;
        installingUpdate = true;
        string? folder = null;
        void Stage(string text)
        {
            updateStatus = text;
            progress.Report(text);
        }
        try
        {
            Stage(UpdateText.Downloading);
            var downloaded = await Updater.DownloadAsync(update);
            folder = Path.GetDirectoryName(downloaded.PackagePath);
            Stage(UpdateText.Installing);
            var problem = await RunInstaller(downloaded, Config.ServerUrl);
            updateStatus = problem;
            // Still here: either the installer did not replace the app (the person said no, or it failed), or it is done.
            return problem;
        }
        catch (Exception exception) when (exception is HttpRequestException or IOException or InvalidDataException or OperationCanceledException or UnauthorizedAccessException)
        {
            Log.Error($"Version {update.Version} could not be downloaded", exception);
            return updateStatus = UpdateText.Failed;
        }
        finally
        {
            installingUpdate = false;
            Updater.Discard(folder);
        }
    }

    /// <summary>For the tests: what stands in for the system's installer.</summary>
    internal Func<DownloadedUpdate, string, Task<string?>> RunInstaller { get; set; } = (update, serverUrl) => UpdateInstall.RunAsync(update, serverUrl);

    public void Dispose()
    {
        updateChecks.Cancel();
        updater?.Dispose();
        Client.Dispose();
    }
}
