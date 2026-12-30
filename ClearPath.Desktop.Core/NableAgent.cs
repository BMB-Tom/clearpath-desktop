using System.Runtime.Versioning;
using System.ServiceProcess;
using System.Text.Json;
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

    /// <summary>
    /// The file an installer leaves beside the machine-wide configuration with the agent's appliance and customer
    /// numbers. The agent keeps its own files from ordinary users (on Windows they are for administrators and the
    /// system account), and this program runs as the person at the desk. So whoever installs it, with the rights to
    /// read them, copies the two numbers here; see <see cref="SaveIdentity"/>.
    /// </summary>
    public const string SavedIdentityFileName = "nable-agent.json";

    private static string SavedIdentityPath => Path.Combine(Path.GetDirectoryName(AppConfig.MachineConfigPath)!, SavedIdentityFileName);

    /// <summary>What the agent says of itself, with the numbers an installer saved where its own files cannot be read.</summary>
    public static NableAgentInfo Read() => WithSavedIdentity(ReadFromAgent(), SavedIdentityPath);

    private static NableAgentInfo ReadFromAgent()
    {
        if (OperatingSystem.IsWindows()) return WindowsAgent.Read();
        if (OperatingSystem.IsMacOS()) return MacAgent.Read();
        return NotInstalled;
    }

    /// <summary>An appliance or customer number: a positive whole number. An agent that has not registered yet holds -1.</summary>
    internal static bool IsIdNumber(string? value) =>
        value?.Trim() is { Length: > 0 and <= 10 } text && text.All(char.IsAsciiDigit) && text.Any(digit => digit != '0');

    /// <summary>
    /// What was read from the agent when it gave its appliance number; otherwise what an installer saved, if anything.
    /// The appliance number is what counts. The customer number is often not there at all: an agent set up with an
    /// activation key keeps -1 in its place, and the portal then asks the RMM server whose the appliance is.
    /// </summary>
    internal static NableAgentInfo WithSavedIdentity(NableAgentInfo read, string savedPath)
    {
        if (IsIdNumber(read.ApplianceId)) return read;
        try
        {
            if (!File.Exists(savedPath)) return read;
            var saved = JsonSerializer.Deserialize<SavedIdentity>(File.ReadAllText(savedPath), SavedIdentityJson);
            return IsIdNumber(saved?.ApplianceId)
                ? read with { ApplianceId = saved!.ApplianceId!.Trim(), CustomerId = IsIdNumber(saved.CustomerId) ? saved.CustomerId!.Trim() : "" }
                : read;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return read;
        }
    }

    /// <summary>
    /// For an installer, which runs with the rights to read the agent's files: copies the agent's appliance number,
    /// and its customer number when it holds one, beside the machine-wide configuration, for every user of the
    /// computer. Returns the file written, or null when the agent gave no appliance number (it is not installed, has
    /// not registered, or this is not an administrator): a file from an earlier install is then left as it is.
    /// </summary>
    /// <param name="folder">Where the machine-wide configuration is kept. Null: its usual place.</param>
    public static string? SaveIdentity(string? folder = null) => SaveIdentity(ReadFromAgent(), folder ?? Path.GetDirectoryName(AppConfig.MachineConfigPath)!);

    internal static string? SaveIdentity(NableAgentInfo read, string folder)
    {
        if (!IsIdNumber(read.ApplianceId)) return null;
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, SavedIdentityFileName);
        var customerId = IsIdNumber(read.CustomerId) ? read.CustomerId.Trim() : "";
        File.WriteAllText(path, JsonSerializer.Serialize(new SavedIdentity(read.ApplianceId.Trim(), customerId), SavedIdentityJson));
        return path;
    }

    private sealed record SavedIdentity(string? ApplianceId, string? CustomerId);

    private static readonly JsonSerializerOptions SavedIdentityJson = new(JsonSerializerDefaults.Web);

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
