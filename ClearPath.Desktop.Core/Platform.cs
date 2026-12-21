using System.ComponentModel;
using System.Diagnostics;
using System.Xml;
using System.Xml.Linq;

namespace ClearPath.Desktop.Core;

/// <summary>
/// The words that differ between the Windows and the macOS edition. Everything else the two editions say is the same
/// text, kept in this library so it cannot drift apart.
/// </summary>
public static class Platform
{
    public static bool IsMac => OperatingSystem.IsMacOS();

    public static string OsName => IsMac ? "macOS" : "Windows";

    /// <summary>Where the icon lives.</summary>
    public static string TrayName => IsMac ? "menu bar" : "notification area";

    /// <summary>The label for the signed-in account in a ticket's details.</summary>
    public static string UserLabel => IsMac ? "Mac user" : "Windows user";

    public static string ExitLabel => IsMac ? "Quit" : "Exit";

    public static string AdminHint => IsMac ? "Run this with sudo." : "Run this as an administrator.";

    /// <summary>What the "record the problem" step produces: Steps Recorder's zip on Windows, a screen recording on macOS.</summary>
    public static string RecorderName => IsMac ? "Screen recording" : "Steps Recorder";
}

/// <summary>Runs a command-line tool that ships with the operating system and returns what it printed.</summary>
internal static class Tool
{
    /// <summary>Returns the tool's output, or null when it is missing, failed or took too long.</summary>
    public static string? Run(string file, IEnumerable<string> arguments, int timeoutMs = 5000, string? input = null)
    {
        try
        {
            var start = new ProcessStartInfo(file)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = input is not null,
                CreateNoWindow = true,
            };
            foreach (var argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start);
            if (process is null) return null;
            if (input is not null)
            {
                process.StandardInput.Write(input);
                process.StandardInput.Close();
            }
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync(); // read so a chatty tool cannot block on a full pipe
            if (!process.WaitForExit(timeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception)
                {
                    // It ended on its own in the meantime.
                }
                return null;
            }
            var text = output.GetAwaiter().GetResult();
            errors.GetAwaiter().GetResult();
            return process.ExitCode == 0 ? text : null;
        }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>Reads the simple text values out of a macOS property list written as XML.</summary>
internal static class Plist
{
    /// <summary>The key/value pairs of the outermost dictionary whose values are plain text. Empty when the text is not a property list.</summary>
    public static IReadOnlyDictionary<string, string> TopLevelStrings(string plistXml)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        try
        {
            // Property lists name Apple's DTD in a DOCTYPE line. It is skipped, never fetched.
            using var reader = XmlReader.Create(new StringReader(plistXml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null });
            var entries = XDocument.Load(reader).Root?.Element("dict")?.Elements().ToList() ?? [];
            for (var index = 0; index + 1 < entries.Count; index++)
            {
                if (entries[index].Name.LocalName != "key") continue;
                var value = entries[index + 1];
                if (value.Name.LocalName is "string" or "integer" or "real") values[entries[index].Value] = value.Value.Trim();
            }
        }
        catch (XmlException)
        {
            // Not XML (a binary property list, for instance): nothing to report.
        }
        return values;
    }

    public static string Escape(string text) => new XText(text).ToString();
}
