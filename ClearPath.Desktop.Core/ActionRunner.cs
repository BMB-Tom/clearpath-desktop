using System.Diagnostics;
using System.Runtime.Versioning;

namespace ClearPath.Desktop.Core;

/// <summary>The menu actions that need no window of their own: opening links, running programs, writing to the system log.</summary>
public static class ActionRunner
{
    /// <summary>Lets the tests see what would be started without starting it.</summary>
    internal static Func<ProcessStartInfo, bool>? StartOverride { get; set; }

    /// <summary>Opens an http, https or mailto address with the default program. Anything else is refused.</summary>
    public static bool OpenLink(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeMailto))
        {
            Log.Error($"Refused to open an address that is not a web or mail link: {address}");
            return false;
        }
        return Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }, address);
    }

    /// <summary>Runs a program named in the configuration (a LocalCommand item), with %VARIABLES% expanded.</summary>
    public static bool RunCommand(string program, string arguments)
    {
        var expandedProgram = Placeholders.ExpandVariables(program);
        if (string.IsNullOrWhiteSpace(expandedProgram)) return false;
        var expandedArguments = Placeholders.ExpandVariables(arguments);
        if (OperatingSystem.IsMacOS()) return Start(MacCommand(expandedProgram, expandedArguments), expandedProgram);
        return Start(new ProcessStartInfo(expandedProgram, expandedArguments)
        {
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden,
        }, expandedProgram);
    }

    /// <summary>
    /// On macOS a "program" may be an application (a .app folder), which is opened through Launch Services, or an
    /// ordinary executable or script, which is started directly.
    /// </summary>
    internal static ProcessStartInfo MacCommand(string program, string arguments)
    {
        var isApplication = program.TrimEnd('/').EndsWith(".app", StringComparison.OrdinalIgnoreCase) || Directory.Exists(program);
        if (!isApplication) return new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true };
        // "open" hands everything after --args to the application. The arguments are split the way they were written.
        var quoted = program.Replace("\"", "\\\"");
        return new ProcessStartInfo("/usr/bin/open", string.IsNullOrWhiteSpace(arguments) ? $"-a \"{quoted}\"" : $"-a \"{quoted}\" --args {arguments}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
    }

    /// <summary>Shows a file in Explorer (Windows) or Finder (macOS) with it selected.</summary>
    public static bool RevealFile(string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            return Start(new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false, CreateNoWindow = true, ArgumentList = { "-R", path } }, path);
        }
        return Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }, path);
    }

    private static bool Start(ProcessStartInfo startInfo, string description)
    {
        if (StartOverride is { } intercept) return intercept(startInfo);
        try
        {
            Process.Start(startInfo)?.Dispose();
            return true;
        }
        catch (Exception exception)
        {
            Log.Error($"Could not start {description}", exception);
            return false;
        }
    }

    /// <summary>
    /// Records a menu click where the RMM can react to it: the Application event log on Windows, the system log on
    /// macOS. If it cannot be written the entry is skipped rather than failing.
    /// </summary>
    public static void WriteEventLog(string source, string message)
    {
        try
        {
            if (OperatingSystem.IsWindows()) WriteWindowsEventLog(source, message);
            else if (OperatingSystem.IsMacOS()) Tool.Run("/usr/bin/logger", ["-t", source, message]);
        }
        catch (Exception exception)
        {
            Log.Error($"Could not write to the system log as \"{source}\"", exception);
        }
    }

    /// <summary>The event source is registered by the installer (it needs administrator rights).</summary>
    [SupportedOSPlatform("windows")]
    private static void WriteWindowsEventLog(string source, string message) =>
        EventLog.WriteEntry(source, message, EventLogEntryType.Information, 1000);
}
