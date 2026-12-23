using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Xml.Linq;
using Microsoft.Win32;

namespace ClearPath.Desktop.Core;

public enum AgentStatus
{
    Normal,
    Failed,
    Unknown,
}

/// <param name="CustomerId">
/// The customer (or site) number the agent was installed for. With the appliance number it lets a computer that has
/// no enrollment key ask the portal to recognize it; see <see cref="ClearPathClient.CanEnrollThroughAgent"/>.
/// </param>
public sealed record NableAgentInfo(AgentStatus Status, string ApplianceId, string ServerAddress, string CustomerId = "");

/// <summary>
/// Reads the state of the N-able (N-central) agent on this computer.
/// Connect2Help asked the agent itself over a private .NET Remoting channel that modern .NET cannot use, so ClearPath
/// reports on the agent's service instead: running is normal, installed but stopped is failed, absent is unknown.
/// On Windows that is the "Windows Agent Service"; on macOS it is the agent's launch daemon (see NableAgent.Mac.cs).
/// </summary>
public static partial class NableAgent
{
    private static readonly NableAgentInfo NotInstalled = new(AgentStatus.Unknown, "", "");

    public static NableAgentInfo Read()
    {
        if (OperatingSystem.IsWindows()) return WindowsAgent.Read();
        if (OperatingSystem.IsMacOS()) return MacAgent.Read();
        return NotInstalled;
    }

    public static AgentStatus ReadStatus()
    {
        if (OperatingSystem.IsWindows()) return WindowsAgent.ReadStatus();
        if (OperatingSystem.IsMacOS()) return MacAgent.ReadStatus();
        return AgentStatus.Unknown;
    }

    /// <summary>The first element with this name in one of the agent's XML configuration files, or "" when it cannot be read.</summary>
    internal static string ReadXmlElement(string path, string elementName)
    {
        try
        {
            if (!File.Exists(path)) return "";
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return XDocument.Load(stream).Descendants()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, elementName, StringComparison.OrdinalIgnoreCase))?.Value.Trim() ?? "";
        }
        catch (Exception)
        {
            return ""; // unreadable or locked: the placeholders simply stay empty
        }
    }

    [SupportedOSPlatform("windows")]
    private static class WindowsAgent
    {
        private const string ServiceName = "Windows Agent Service";

        public static NableAgentInfo Read()
        {
            var folder = AgentFolder();
            return new NableAgentInfo(
                Status: ReadStatus(),
                ApplianceId: folder is null ? "" : ReadXmlElement(Path.Combine(folder, "config", "ApplianceConfig.xml"), "ApplianceID"),
                ServerAddress: folder is null ? "" : ReadXmlElement(Path.Combine(folder, "config", "ServerConfig.xml"), "ServerIP"),
                CustomerId: folder is null ? "" : ReadXmlElement(Path.Combine(folder, "config", "ApplianceConfig.xml"), "CustomerID"));
        }

        public static AgentStatus ReadStatus()
        {
            try
            {
                using var service = new ServiceController(ServiceName);
                return service.Status == ServiceControllerStatus.Running ? AgentStatus.Normal : AgentStatus.Failed;
            }
            catch (InvalidOperationException)
            {
                return AgentStatus.Unknown; // the service is not installed
            }
            catch (Exception exception)
            {
                Log.Error("Could not read the N-able agent service status", exception);
                return AgentStatus.Unknown;
            }
        }

        /// <summary>The agent's install folder, taken from its service registration, with the default location as a fallback.</summary>
        private static string? AgentFolder()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{ServiceName}");
                if (key?.GetValue("ImagePath") is string imagePath)
                {
                    var exe = imagePath.Trim().Trim('"');
                    var bin = Path.GetDirectoryName(exe);
                    var root = bin is null ? null : Directory.GetParent(bin)?.FullName;
                    if (root is not null && Directory.Exists(Path.Combine(root, "config"))) return root;
                }
            }
            catch (Exception)
            {
                // Fall through to the default location.
            }
            var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "N-able Technologies", "Windows Agent");
            return Directory.Exists(Path.Combine(fallback, "config")) ? fallback : null;
        }
    }
}
