using Avalonia;
using Avalonia.Controls;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

public static class Program
{
    /// <summary>The running app without its windows, made before the windowing system starts. See <see cref="App"/>.</summary>
    internal static AppSession? Session { get; private set; }

    internal static SingleInstance? Instance { get; private set; }

    internal static string[] Arguments { get; private set; } = [];

    [STAThread]
    public static int Main(string[] args)
    {
        // Command-line modes (import, set the enrollment key, self-test, start-up registration) finish here without
        // starting the UI. They are the same modes, from the same code, as the Windows edition.
        if (CommandLine.TryRun(args, AppContext.BaseDirectory) is { } exitCode) return exitCode;

        Arguments = args;
        Session = new AppSession(AppContext.BaseDirectory);
        if (Session.Config.PreventMultipleInstances)
        {
            Instance = SingleInstance.TryAcquire();
            if (Instance is null)
            {
                Log.Info("Another copy is already running for this user; exiting.");
                return 0;
            }
        }

        // Closing the ticket window must not end the app; only the icon's Quit does.
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        // No Dock icon and no menu of its own: ClearPath lives in the menu bar. The packaged app says the same in its
        // Info.plist (LSUIElement); this covers a copy started straight from a build folder.
        .With(new MacOSPlatformOptions { ShowInDock = false, DisableDefaultApplicationMenuItems = true })
        .LogToTrace();
}
