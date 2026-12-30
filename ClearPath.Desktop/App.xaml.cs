using ClearPath.Desktop.Core;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ClearPath.Desktop;

/// <summary>
/// The tray application. It has no main window: it lives in the notification area, shows the support popup on a click,
/// and opens other windows as menu items ask for them. What the app does is decided in the shared
/// <see cref="AppSession"/>, which the macOS edition uses too; this class only supplies the Windows windows.
/// </summary>
public partial class App : Application, IAppShell
{
    private readonly string[] args;
    private readonly DispatcherQueue dispatcher = DispatcherQueue.GetForCurrentThread();
    private AppSession session = null!;
    private TrayIcon? tray;
    private FlyoutWindow? flyout;
    private TicketWindow? ticketWindow;
    private SetupWindow? setupWindow;
    private DispatcherQueueTimer? statusTimer;
    private SingleInstance? instance;

    public App(string[] args)
    {
        this.args = args;
        InitializeComponent();
        // Closing the ticket window must not end the app; only "Exit" on the tray menu does.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled error", e.Exception);
            e.Handled = true;
        };
    }

    internal AppSession Session => session;
    internal AppConfig Config => session.Config;

    protected override void OnLaunched(LaunchActivatedEventArgs launchArgs)
    {
        session = new AppSession(AppContext.BaseDirectory);
        ScreenRecording.PlatformRecorder = () => new ScreenVideoRecorder();
        Glass.FixedTheme = Design.FixedLook(Config) switch { true => ElementTheme.Light, false => ElementTheme.Dark, _ => ElementTheme.Default };
        if (session.ConfigUnreadable) MessageBoxes.Error("ClearPath", AppSession.ConfigUnreadableText);

        if (Config.PreventMultipleInstances)
        {
            instance = SingleInstance.TryAcquire();
            if (instance is null)
            {
                Log.Info("Another copy is already running in this session; exiting.");
                Exit();
                return;
            }
        }

        tray = new TrayIcon();
        tray.Clicked += TogglePopup;
        tray.NotificationClicked += ShowPopup;
        SetTrayMenu();
        UpdateTray();

        session.UpdateFound += update => dispatcher.TryEnqueue(() => OnUpdateFound(update));
        session.StartUpdateChecks();
        session.StartCheckIns();

        if (Config.MonitorNableAgent)
        {
            RefreshStatus();
            statusTimer = dispatcher.CreateTimer();
            statusTimer.Interval = AppSession.StatusInterval;
            statusTimer.Tick += (_, _) => RefreshStatus();
            statusTimer.Start();
        }

        RunStartAction();
    }

    /// <summary>Opens what the start calls for. A computer that is recognized by its N-able agent is asked about first.</summary>
    private async void RunStartAction()
    {
        switch (await session.StartActionAsync(args))
        {
            case StartAction.Setup: ShowSetup(); break;
            case StartAction.Ticket: HandleItem(AppSession.NewTicketItem()); break;
            case StartAction.Popup: ShowPopup(); break;
        }
    }

    private void SetTrayMenu()
    {
        var entries = AppSession.TrayMenu.Select(entry => entry is { } item ? ((string, Action)?)(item.Text, () => RunTrayCommand(item.Command)) : null).ToList();
        // A newer version is offered first, above everything else; choosing it opens the popup, where it is installed.
        if (session.Update is { } update) entries.InsertRange(0, [(UpdateText.TrayLabel(update.Version), ShowPopup), null]);
        tray?.SetMenu(entries);
    }

    private void OnUpdateFound(AvailableUpdate update)
    {
        SetTrayMenu();
        flyout?.Refresh();
        if (session.AnnounceOnce(update)) tray?.Notify(UpdateText.NotificationTitle(Config), UpdateText.Notification(update.Version));
    }

    private void RunTrayCommand(TrayCommand command)
    {
        switch (command)
        {
            case TrayCommand.Open: ShowPopup(); break;
            case TrayCommand.NewTicket: HandleItem(AppSession.NewTicketItem()); break;
            case TrayCommand.Exit: Quit(); break;
        }
    }

    // ---------- Tray icon and agent status ----------

    private void RefreshStatus()
    {
        // Asking the service manager can take a moment; keep it off the UI thread.
        _ = Task.Run(NableAgent.ReadStatus).ContinueWith(task =>
        {
            if (!task.IsCompletedSuccessfully) return;
            dispatcher.TryEnqueue(() =>
            {
                if (session.SetStatus(task.Result)) UpdateTray();
            });
        }, TaskScheduler.Default);
    }

    private void UpdateTray()
    {
        var (hover, iconFile) = session.TrayState();
        tray?.Update(session.Status, hover, iconFile);
    }

    // ---------- Popup ----------

    private void TogglePopup()
    {
        flyout ??= new FlyoutWindow(this);
        flyout.Toggle();
    }

    private void ShowPopup()
    {
        flyout ??= new FlyoutWindow(this);
        flyout.ShowPopup();
    }

    private void Quit()
    {
        statusTimer?.Stop();
        tray?.Dispose();
        tray = null;
        session.Dispose();
        instance?.Dispose();
        Log.Info("ClearPath exited.");
        Exit();
    }

    /// <summary>Carries out one menu item, whether it came from the popup or the tray menu.</summary>
    internal async void HandleItem(MenuItemConfig item) => await session.RunItemAsync(item, this);

    // ---------- What the shared session asks this edition to show ----------

    void IAppShell.HidePopup() => flyout?.HidePopup();

    void IAppShell.ShowError(string text) => MessageBoxes.Error(Config.AppName, text);

    void IAppShell.ShowInfo(string text) => MessageBoxes.Info(Config.AppName, text);

    bool IAppShell.BringTicketToFront()
    {
        if (ticketWindow is null) return false;
        ticketWindow.BringToFront();
        return true;
    }

    void IAppShell.ShowSetup() => ShowSetup();

    private void ShowSetup()
    {
        if (setupWindow is null)
        {
            setupWindow = new SetupWindow(Config, session.Client);
            setupWindow.Completed += session.SaveTypedKey;
            setupWindow.Closed += (_, _) => setupWindow = null;
        }
        setupWindow.BringToFront();
    }

    void IAppShell.ShowTicket(SystemInfo info, byte[]? screenshot)
    {
        ticketWindow = new TicketWindow(Config, session.Client, info, screenshot);
        ticketWindow.Closed += (_, _) => ticketWindow = null;
        ticketWindow.BringToFront();
    }

    Task<RecordingResult> IAppShell.RecordStepsAsync() => new RecordStepsWindow(Config).RecordAsync();

    void IAppShell.ShowMessage(MenuItemConfig item, string subject, string body, IReadOnlyList<string> attachments) =>
        new MessageWindow(Config, item, subject, body, attachments).Show();
}

internal static class MessageBoxes
{
    public static void Info(string caption, string text) =>
        NativeMethods.MessageBoxW(IntPtr.Zero, text, caption, NativeMethods.MB_OK | NativeMethods.MB_ICONINFORMATION | NativeMethods.MB_SETFOREGROUND | NativeMethods.MB_TOPMOST);

    public static void Error(string caption, string text) =>
        NativeMethods.MessageBoxW(IntPtr.Zero, text, caption, NativeMethods.MB_OK | NativeMethods.MB_ICONERROR | NativeMethods.MB_SETFOREGROUND | NativeMethods.MB_TOPMOST);
}
