using System.Text.RegularExpressions;

namespace ClearPath.Desktop.Core;

public static partial class NableAgent
{
    /// <summary>
    /// The N-central agent for macOS. It runs as a launch daemon, so its state is read the way the Windows edition
    /// reads the service: its files present and its process running is normal, present but not running is failed,
    /// absent is unknown. The device ID and server address come from the agent's own configuration files.
    /// </summary>
    internal static partial class MacAgent
    {
        // N-able has shipped three generations of this agent, each in its own place. All three are looked for.
        //   current (N-central 2022.6 on):  /Library/N-central Agent,       daemon com.n-central.agent
        //   before that (12.1 on):          /Applications/Mac_Agent.app,    daemon com.n-able.agent-macos10_4ppc
        //   oldest (10.1 to 12.0):          /Applications/N-agent.app,      daemon com.n-able.agent-macosx
        // Sources: N-able's own Intune install script and its "required logs" and "restart the Mac agent" articles.

        /// <summary>Where the agent is installed. Any one of these existing means it is installed.</summary>
        internal static readonly string[] InstallFolders =
        [
            "/Library/N-central Agent",
            "/Applications/Mac_Agent.app",
            "/Applications/N-agent.app",
        ];

        /// <summary>The agent's launch daemons, by the name of their file in /Library/LaunchDaemons.</summary>
        internal static readonly string[] LaunchDaemons =
        [
            "com.n-central.agent.plist",
            "com.n-able.agent-macos10_4ppc.plist",
            "com.n-able.agent.macos10_4ppc.plist",
            "com.n-able.agent-macosx.plist",
        ];

        /// <summary>The name the agent's process runs under, in every generation.</summary>
        internal static readonly string[] ProcessNames = ["nagent"];

        /// <summary>Where nagent.conf is kept, newest generation first.</summary>
        internal static readonly string[] ConfigFolders =
        [
            "/Library/N-central Agent",
            "/Applications/Mac_Agent.app/Contents/Daemon/etc",
            "/Applications/N-agent.app/Contents/Daemon/etc",
        ];

        public static NableAgentInfo Read() => Read("/");

        public static AgentStatus ReadStatus() => ReadStatus("/", IsRunning);

        /// <param name="root">The disk to look at. Always "/" outside the tests.</param>
        internal static NableAgentInfo Read(string root, Func<bool>? isRunning = null)
        {
            var applianceId = "";
            var customerId = "";
            var server = "";
            foreach (var folder in ConfigFolders.Select(folder => InRoot(root, folder)).Where(Directory.Exists))
            {
                if (applianceId.Length == 0) applianceId = ReadSetting(folder, "ApplianceID", key => key.Equals("applianceid", StringComparison.OrdinalIgnoreCase));
                if (customerId.Length == 0) customerId = ReadSetting(folder, "CustomerID", key => key.Equals("customerid", StringComparison.OrdinalIgnoreCase));
                // The server's key has had more than one name (server, serverip, server_ro); the first that names a host is taken.
                if (server.Length == 0) server = ReadSetting(folder, "ServerIP", key => key.StartsWith("server", StringComparison.OrdinalIgnoreCase) && !key.Contains("port", StringComparison.OrdinalIgnoreCase));
            }
            return new NableAgentInfo(ReadStatus(root, isRunning ?? IsRunning), applianceId, server, customerId);
        }

        internal static AgentStatus ReadStatus(string root, Func<bool> isRunning)
        {
            var installed = InstallFolders.Any(folder => Directory.Exists(InRoot(root, folder)))
                || LaunchDaemons.Any(file => File.Exists(InRoot(root, "/Library/LaunchDaemons/" + file)));
            if (!installed) return AgentStatus.Unknown;
            return isRunning() ? AgentStatus.Normal : AgentStatus.Failed;
        }

        private static bool IsRunning() => ProcessNames.Any(name => Tool.Run("/usr/bin/pgrep", ["-x", name]) is { Length: > 0 });

        private static string InRoot(string root, string path) => Path.Combine(root, path.TrimStart('/'));

        /// <summary>
        /// Finds a setting in the agent's files: nagent.conf, which is "name=value" lines under [section] headings, or
        /// an XML file as on Windows. Returns "" when it is not there, or when the file cannot be read by an ordinary
        /// user (the agent's files may be for root only, in which case the device ID is simply left out).
        /// </summary>
        internal static string ReadSetting(string folder, string xmlElement, Func<string, bool> isKey)
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder).OrderBy(file => file, StringComparer.Ordinal))
                {
                    var extension = Path.GetExtension(file).ToLowerInvariant();
                    if (extension == ".xml")
                    {
                        if (ReadXmlElement(file, xmlElement) is { Length: > 0 } fromXml) return fromXml;
                    }
                    else if (extension == ".conf")
                    {
                        if (ReadKeyValue(File.ReadAllText(file), isKey) is { Length: > 0 } fromLines) return fromLines;
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // Not readable by this user: the placeholders simply stay empty.
            }
            return "";
        }

        /// <summary>The value of the first "name=value" line whose name is wanted and whose value is not empty.</summary>
        internal static string ReadKeyValue(string text, Func<string, bool> isKey)
        {
            foreach (Match match in KeyValueLine().Matches(text))
            {
                var value = match.Groups[2].Value.Trim().Trim('"');
                if (value.Length > 0 && isKey(match.Groups[1].Value)) return value;
            }
            return "";
        }

        [GeneratedRegex(@"^[ \t]*([A-Za-z_][A-Za-z0-9_.-]*)[ \t]*=[ \t]*([^\r\n]*?)[ \t]*\r?$", RegexOptions.Multiline)]
        private static partial Regex KeyValueLine();
    }
}
