using System.Runtime.Versioning;
using Microsoft.Win32;

namespace ClearPath.Desktop.Core;

/// <summary>
/// Starts ClearPath when the current user signs in: a value under the user's Run key on Windows, a launch agent in
/// the user's Library on macOS.
/// </summary>
public static class StartupRegistration
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "ClearPath";

    /// <summary>The app's identifier on macOS, shared by its launch agent and its application bundle.</summary>
    public const string MacIdentifier = "com.bmbsolutions.clearpath";

    public static string MacLaunchAgentPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents", MacIdentifier + ".plist");

    /// <summary>Turns starting at sign-in on or off. Returns the sentence to show the person.</summary>
    public static string Set(bool enable, string? programPath = null)
    {
        programPath ??= Environment.ProcessPath ?? throw new InvalidOperationException("The program's own location is not known.");
        if (OperatingSystem.IsWindows()) SetWindows(enable, programPath);
        else SetMac(enable, programPath, MacLaunchAgentPath);
        return enable
            ? $"ClearPath will start when you sign in to {Platform.OsName}."
            : $"ClearPath will no longer start when you sign in to {Platform.OsName}.";
    }

    [SupportedOSPlatform("windows")]
    private static void SetWindows(bool enable, string programPath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enable) key.SetValue(RunValue, $"\"{programPath}\"");
        else key.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    /// <summary>
    /// macOS reads the file at the next sign-in. It is not loaded straight away, because that would start a second
    /// copy beside the one that is running.
    /// </summary>
    internal static void SetMac(bool enable, string programPath, string launchAgentPath)
    {
        if (!enable)
        {
            File.Delete(launchAgentPath);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(launchAgentPath)!);
        File.WriteAllText(launchAgentPath, LaunchAgent(programPath));
    }

    /// <summary>The launch agent: run the program once at sign-in, in the user's own graphical session.</summary>
    public static string LaunchAgent(string programPath) => $"""
        <?xml version="1.0" encoding="UTF-8"?>
        <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
        <plist version="1.0">
        <dict>
            <key>Label</key>
            <string>{MacIdentifier}</string>
            <key>ProgramArguments</key>
            <array>
                <string>{Plist.Escape(programPath)}</string>
            </array>
            <key>RunAtLoad</key>
            <true/>
            <key>LimitLoadToSessionType</key>
            <string>Aqua</string>
            <key>ProcessType</key>
            <string>Interactive</string>
        </dict>
        </plist>

        """;
}
