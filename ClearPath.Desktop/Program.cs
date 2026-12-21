using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace ClearPath.Desktop;

public static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // Command-line modes (import, self-test, startup registration) finish here without starting the UI.
        if (Cli.TryRun(args) is { } exitCode) return exitCode;

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(callbackParams =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            var app = new App(args);
            GC.KeepAlive(app);
        });
        return 0;
    }
}
