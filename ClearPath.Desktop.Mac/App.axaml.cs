using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

/// <summary>
/// The macOS edition of the tray application. It has no main window: it lives in the menu bar, shows the support
/// popup, and opens other windows as menu items ask for them. What the app does is decided in the shared
/// <see cref="AppSession"/>, which the Windows edition uses too; this class only supplies the windows.
/// </summary>
public partial class App : Application, IAppShell
{
    private AppSession session = null!;
    private IClassicDesktopStyleApplicationLifetime? lifetime;
    private TrayIcon? tray;
    private NativeMenuItem? statusLine;
    private FlyoutWindow? flyout;
    private TicketWindow? ticketWindow;
    private SetupWindow? setupWindow;
    private DispatcherTimer? statusTimer;

    internal AppSession Session => session;
    internal AppConfig Config => session.Config;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Under the tests there is no desktop to live on, and windows are opened one at a time by the test itself.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop && Program.Session is { } started)
        {
            lifetime = desktop;
            session = started;
            Start(Program.Arguments);
        }
        base.OnFrameworkInitializationCompleted();
    }

    private void Start(string[] args)
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Error("Unhandled error", e.Exception);
            e.Handled = true;
        };
        // The picture of the screen is taken by macOS's own tool and put together here; see MacScreenshot.
        if (OperatingSystem.IsMacOS())
        {
            ScreenCapture.PlatformCapture = MacScreenshot.Capture;
            // A video of the screen needs the same permission as a picture of it. The button is offered either way:
            // pressed without the permission, it opens the setting and says what to do (ScreenRecording.PermissionProblem).
            if (MacScreenRecorder.IsAvailable) ScreenRecording.PlatformRecorder = () => new MacScreenRecorder();
            ScreenRecording.IsPermitted = MacScreenAccess.IsAllowed;
            ScreenRecording.AskForPermission = MacScreenAccess.AskAndOpenSettings;
        }

        // Dark or light as the configuration says; otherwise the app follows the system's setting.
        if (ClearPath.Desktop.Core.Design.FixedLook(Config) is { } light) RequestedThemeVariant = light ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;

        tray = new TrayIcon { IsVisible = true, Menu = BuildTrayMenu() };
        // On macOS a click on the icon opens its menu, which is how menu bar icons work there; Open in that menu shows
        // the popup. Started on Windows (for checking), a click toggles the popup as the Windows edition does.
        if (!Platform.IsMac) tray.Clicked += (_, _) => TogglePopup();
        TrayIcon.SetIcons(this, [tray]);
        UpdateTray();

        session.UpdateFound += update => Dispatcher.UIThread.Post(() => OnUpdateFound(update));
        session.StartUpdateChecks();
        session.StartCheckIns();

        if (session.ConfigUnreadable) Alerts.Error("ClearPath", AppSession.ConfigUnreadableText);

        if (Config.MonitorNableAgent)
        {
            RefreshStatus();
            statusTimer = new DispatcherTimer { Interval = AppSession.StatusInterval };
            statusTimer.Tick += (_, _) => RefreshStatus();
            statusTimer.Start();
        }

        // Opening ClearPath again while it is running (from Launchpad or Finder) shows the popup. It is what the
        // Start menu shortcut does on Windows.
        if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activatable)
        {
            activatable.Activated += (_, e) =>
            {
                if (e.Kind == ActivationKind.Reopen) ShowPopup();
            };
        }

        // Windows are opened once the app is running, not while it is still starting. A computer that is recognized
        // by its N-able agent is asked about first.
        Dispatcher.UIThread.Post(async () =>
        {
            switch (await session.StartActionAsync(args))
            {
                case StartAction.Setup: ShowSetup(); break;
                case StartAction.Ticket: HandleItem(AppSession.NewTicketItem()); break;
                case StartAction.Popup: ShowPopup(); break;
            }
        });
    }

    private NativeMenu BuildTrayMenu()
    {
        var menu = new NativeMenu();
        if (Platform.IsMac)
        {
            // The menu bar has no reliable hover text, so the line Windows shows on hover (which is also how a failed
            // agent is reported in words) is the menu's first line.
            statusLine = new NativeMenuItem { IsEnabled = false };
            menu.Items.Add(statusLine);
            menu.Items.Add(new NativeMenuItemSeparator());
        }
        // A newer version is offered above everything else; choosing it opens the popup, where it is installed.
        if (session.Update is { } update)
        {
            var updateItem = new NativeMenuItem { Header = UpdateText.TrayLabel(update.Version) };
            updateItem.Click += (_, _) => ShowPopup();
            menu.Items.Add(updateItem);
            menu.Items.Add(new NativeMenuItemSeparator());
        }
        foreach (var entry in AppSession.TrayMenu)
        {
            if (entry is not { } item)
            {
                menu.Items.Add(new NativeMenuItemSeparator());
                continue;
            }
            var menuItem = new NativeMenuItem { Header = item.Text };
            menuItem.Click += (_, _) => RunTrayCommand(item.Command);
            menu.Items.Add(menuItem);
        }
        return menu;
    }

    private void OnUpdateFound(AvailableUpdate update)
    {
        if (tray is not null)
        {
            tray.Menu = BuildTrayMenu();
            UpdateTray(); // the new menu's first line needs its text again
        }
        flyout?.Build();
        if (session.AnnounceOnce(update)) Notify(UpdateText.NotificationTitle(Config), UpdateText.Notification(update.Version));
    }

    /// <summary>A notification in the corner of the screen, shown by macOS itself.</summary>
    private static void Notify(string title, string text)
    {
        if (!Platform.IsMac) return;
        try
        {
            var start = new System.Diagnostics.ProcessStartInfo("/usr/bin/osascript") { UseShellExecute = false };
            start.ArgumentList.Add("-e");
            start.ArgumentList.Add($"display notification {UpdateInstall.AppleScriptQuoted(text)} with title {UpdateInstall.AppleScriptQuoted(title)}");
            System.Diagnostics.Process.Start(start)?.Dispose();
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Error("The notification could not be shown", exception);
        }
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

    // ---------- Menu bar icon and agent status ----------

    private void RefreshStatus()
    {
        // Asking about the agent starts a system tool; keep it off the UI thread.
        _ = Task.Run(NableAgent.ReadStatus).ContinueWith(task =>
        {
            if (!task.IsCompletedSuccessfully) return;
            Dispatcher.UIThread.Post(() =>
            {
                if (session.SetStatus(task.Result)) UpdateTray();
            });
        }, TaskScheduler.Default);
    }

    private void UpdateTray()
    {
        if (tray is null) return;
        var (hover, iconFile) = session.TrayState();
        tray.ToolTipText = hover;
        if (statusLine is not null) statusLine.Header = hover;
        tray.Icon = TrayImages.For(session.Status, iconFile);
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
        if (tray is not null) tray.IsVisible = false;
        tray?.Dispose();
        tray = null;
        session.Dispose();
        Program.Instance?.Dispose();
        Log.Info("ClearPath exited.");
        lifetime?.Shutdown();
    }

    /// <summary>Carries out one menu item, whether it came from the popup or the icon's menu.</summary>
    internal async void HandleItem(MenuItemConfig item) => await session.RunItemAsync(item, this);

    // ---------- What the shared session asks this edition to show ----------

    void IAppShell.HidePopup() => flyout?.HidePopup();

    void IAppShell.ShowError(string text) => Alerts.Error(Config.AppName, text);

    void IAppShell.ShowInfo(string text) => Alerts.Info(Config.AppName, text);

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
        new MessageWindow(Config, item, subject, body, attachments).BringToFront();
}

/// <summary>The icon in the menu bar for each state of the agent.</summary>
internal static class TrayImages
{
    /// <summary>
    /// The icon file the configuration names, when it can be read; otherwise the built-in one: the BMB mark, with a
    /// red badge when the agent has failed and a grey tile when its state is unknown, so the state is readable
    /// without relying on colour alone. The built-in pictures are made by tools\make-icon.ps1.
    /// </summary>
    public static WindowIcon For(AgentStatus status, string? customIconPath)
    {
        if (!string.IsNullOrWhiteSpace(customIconPath) && File.Exists(customIconPath))
        {
            try
            {
                return new WindowIcon(customIconPath);
            }
            catch (Exception exception)
            {
                Log.Error($"The icon file {customIconPath} could not be loaded", exception);
            }
        }
        var name = status switch
        {
            AgentStatus.Failed => "clearpath-tray-failed.png",
            AgentStatus.Unknown => "clearpath-tray-unknown.png",
            _ => "clearpath-tray.png",
        };
        using var stream = AssetLoader.Open(new Uri($"avares://ClearPath/Assets/{name}"));
        return new WindowIcon(stream);
    }

    public static WindowIcon WindowIcon()
    {
        using var stream = AssetLoader.Open(new Uri("avares://ClearPath/Assets/clearpath.png"));
        return new WindowIcon(stream);
    }
}
