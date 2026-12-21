using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

/// <summary>
/// The command-line modes for installers and support staff. They are the same in both editions and live in the shared
/// <see cref="CommandLine"/>; all that is Windows-specific is borrowing a console to print to.
/// </summary>
internal static class Cli
{
    /// <summary>Runs a command-line mode and returns its exit code, or null when the tray app should start instead.</summary>
    public static int? TryRun(string[] args)
    {
        if (!CommandLine.IsCommand(args)) return null;
        // A Windows-subsystem program has no console of its own; borrow the caller's so output is visible.
        if (!Console.IsOutputRedirected) NativeMethods.AttachConsole(NativeMethods.ATTACH_PARENT_PROCESS);
        return CommandLine.TryRun(args, AppContext.BaseDirectory);
    }
}
