using System.Text.RegularExpressions;

namespace ClearPath.Desktop.Core;

/// <summary>
/// Fills in the markers a menu item may contain: Connect2Help's [***PCNAME***], [***UNIQUEID***] and [***NCENTRAL***],
/// plus environment variables written the Windows way, such as %COMPUTERNAME%.
/// </summary>
public static partial class Placeholders
{
    /// <param name="forUrl">Escape the substituted values so they are safe inside a web address.</param>
    public static string Expand(string text, string computerName, NableAgentInfo agent, bool forUrl)
    {
        if (string.IsNullOrEmpty(text)) return "";
        string Value(string value) => forUrl ? Uri.EscapeDataString(value) : value;
        var expanded = text
            .Replace("[***PCNAME***]", Value(computerName), StringComparison.OrdinalIgnoreCase)
            .Replace("[***UNIQUEID***]", Value(agent.ApplianceId), StringComparison.OrdinalIgnoreCase)
            .Replace("[***NCENTRAL***]", Value(agent.ServerAddress), StringComparison.OrdinalIgnoreCase);
        return ExpandVariables(expanded, computerName);
    }

    /// <summary>
    /// Expands %NAME% markers. On Windows that is the system's own expansion. On macOS the same configuration file
    /// must keep working, so the variables a Windows configuration is likely to use (%COMPUTERNAME%, %USERNAME%,
    /// %USERPROFILE%, %TEMP%) are answered there too. An unknown name is left as it was written, as Windows does.
    /// </summary>
    public static string ExpandVariables(string text, string? computerName = null)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (OperatingSystem.IsWindows() || !text.Contains('%')) return Environment.ExpandEnvironmentVariables(text);
        return ExpandWith(text, name => Environment.GetEnvironmentVariable(name) ?? WindowsStyleVariable(name, computerName));
    }

    internal static string ExpandWith(string text, Func<string, string?> lookup) =>
        Variable().Replace(text, match => lookup(match.Groups[1].Value) ?? match.Value);

    internal static string? WindowsStyleVariable(string name, string? computerName) => name.ToUpperInvariant() switch
    {
        "COMPUTERNAME" => computerName ?? SystemInfo.Collect().ComputerName,
        "USERNAME" => Environment.UserName,
        "USERPROFILE" or "HOMEPATH" => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "TEMP" or "TMP" => Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar),
        _ => null,
    };

    [GeneratedRegex("%([A-Za-z_][A-Za-z0-9_]*)%")]
    private static partial Regex Variable();
}
