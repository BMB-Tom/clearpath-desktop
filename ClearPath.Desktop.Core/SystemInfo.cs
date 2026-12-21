using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace ClearPath.Desktop.Core;

/// <summary>Facts about this computer and the signed-in user, as shown in "About this computer" and sent with tickets.</summary>
public sealed partial record SystemInfo(
    string ComputerName,
    IReadOnlyList<string> IPv4Addresses,
    IReadOnlyList<string> IPv6Addresses,
    string LogonServer,
    string UserName,
    string UserDisplayName,
    string UserEmail,
    string OsVersion,
    string MachineId,
    string AppVersion)
{
    /// <summary>The facts that come from the operating system, which each edition finds in its own way.</summary>
    internal sealed record OsFacts(string ComputerName, string LogonServer, string UserName, string UserDisplayName, string UserEmail, string OsVersion, string MachineId);

    public static SystemInfo Collect()
    {
        var ipv4 = new List<string>();
        var ipv6 = new List<string>();
        try
        {
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                if (adapter.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                foreach (var address in adapter.GetIPProperties().UnicastAddresses)
                {
                    var ip = address.Address;
                    if (ip.AddressFamily == AddressFamily.InterNetwork) ipv4.Add(ip.ToString());
                    else if (ip.AddressFamily == AddressFamily.InterNetworkV6 && !ip.IsIPv6LinkLocal) ipv6.Add(ip.ToString());
                }
            }
        }
        catch (NetworkInformationException)
        {
            // Leave the lists empty; the rest is still useful.
        }

        var os = OperatingSystem.IsWindows() ? WindowsFacts.Read()
            : OperatingSystem.IsMacOS() ? MacFacts.Read()
            : new OsFacts(Environment.MachineName, "", Environment.UserName, "", "", RuntimeInformation.OSDescription, Environment.MachineName);

        return new SystemInfo(
            ComputerName: os.ComputerName,
            IPv4Addresses: ipv4,
            IPv6Addresses: ipv6,
            LogonServer: os.LogonServer,
            UserName: os.UserName,
            UserDisplayName: os.UserDisplayName,
            UserEmail: os.UserEmail,
            OsVersion: os.OsVersion,
            MachineId: os.MachineId,
            AppVersion: Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0");
    }

    /// <summary>The details attached to a ticket, in the order a technician would want to read them.</summary>
    public IReadOnlyDictionary<string, string> ToTicketEnvironment(NableAgentInfo agent)
    {
        var details = new Dictionary<string, string>
        {
            ["Computer name"] = ComputerName,
            [Platform.UserLabel] = UserName,
            ["IP address"] = string.Join(", ", IPv4Addresses),
            ["IPv6 address"] = string.Join(", ", IPv6Addresses),
            ["Logon server"] = LogonServer,
            ["Operating system"] = OsVersion,
            ["ClearPath app version"] = AppVersion,
        };
        if (agent.ApplianceId.Length > 0) details["N-central device ID"] = agent.ApplianceId;
        if (agent.Status != AgentStatus.Unknown) details["N-able agent"] = agent.Status == AgentStatus.Normal ? "Running" : "Not running";
        return details.Where(pair => pair.Value.Length > 0).ToDictionary(pair => pair.Key, pair => pair.Value);
    }

    /// <summary>The rows of the popup's "About this computer" block. A row with nothing to show is left out.</summary>
    public IReadOnlyList<(string Label, string Value)> AboutRows()
    {
        var rows = new List<(string Label, string Value)>
        {
            ("Name", ComputerName),
            ("IP address", string.Join(", ", IPv4Addresses.Count > 0 ? IPv4Addresses : IPv6Addresses)),
            ("Logon server", LogonServer),
            ("User", UserName),
        };
        return rows.Where(row => row.Value.Length > 0).ToList();
    }

    [SupportedOSPlatform("windows")]
    private static class WindowsFacts
    {
        public static OsFacts Read() => new(
            ComputerName: Environment.MachineName,
            LogonServer: (Environment.GetEnvironmentVariable("LOGONSERVER") ?? "").TrimStart('\\'),
            UserName: CurrentUserName(),
            UserDisplayName: NameInFormat(ExtendedNameFormat.Display),
            UserEmail: NameInFormat(ExtendedNameFormat.UserPrincipal),
            OsVersion: OsDescription(),
            MachineId: MachineGuid());

        private static string CurrentUserName()
        {
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                return identity.Name;
            }
            catch (Exception)
            {
                return Environment.UserName;
            }
        }

        private static string OsDescription()
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
                var product = key?.GetValue("ProductName") as string ?? "Windows";
                var display = key?.GetValue("DisplayVersion") as string;
                var build = Environment.OSVersion.Version.Build;
                // The registry still says "Windows 10" on Windows 11; the build number is what tells them apart.
                if (build >= 22000) product = product.Replace("Windows 10", "Windows 11");
                return $"{product} {display} (build {build})".Replace("  ", " ");
            }
            catch (Exception)
            {
                return RuntimeInformation.OSDescription;
            }
        }

        private static string MachineGuid()
        {
            try
            {
                using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
                using var key = hive.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
                if (key?.GetValue("MachineGuid") is string guid && guid.Length > 0) return guid;
            }
            catch (Exception)
            {
                // Fall through to the computer name.
            }
            return Environment.MachineName;
        }

        private enum ExtendedNameFormat
        {
            Display = 3,
            UserPrincipal = 8,
        }

        [DllImport("secur32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.U1)]
        private static extern bool GetUserNameExW(ExtendedNameFormat nameFormat, [Out] char[] buffer, ref uint size);

        /// <summary>The user's display name or sign-in address, when Windows knows it (domain and Entra accounts). Empty otherwise.</summary>
        private static string NameInFormat(ExtendedNameFormat format)
        {
            try
            {
                var buffer = new char[512];
                var size = (uint)buffer.Length;
                return GetUserNameExW(format, buffer, ref size) ? new string(buffer, 0, (int)size) : "";
            }
            catch (Exception)
            {
                return "";
            }
        }
    }

    /// <summary>
    /// macOS has no registry to ask, so these come from the system's own tools and files. The answers do not change
    /// while the app runs (apart from the computer's name, which is cheap to ask again), so they are found once.
    /// </summary>
    internal static partial class MacFacts
    {
        private static readonly Lazy<(string DisplayName, string Email, string OsVersion, string MachineId)> Fixed = new(() => (
            DisplayName: (Tool.Run("/usr/bin/id", ["-F"]) ?? "").Trim(),
            Email: ParseDsclValue(Tool.Run("/usr/bin/dscl", [".", "-read", $"/Users/{Environment.UserName}", "EMailAddress"]) ?? ""),
            OsVersion: ReadOsVersion(),
            MachineId: ParsePlatformUuid(Tool.Run("/usr/sbin/ioreg", ["-rd1", "-c", "IOPlatformExpertDevice"]) ?? "")));

        public static OsFacts Read()
        {
            var name = (Tool.Run("/usr/sbin/scutil", ["--get", "ComputerName"]) ?? "").Trim();
            if (name.Length == 0) name = ShortHostName(Environment.MachineName);
            var facts = Fixed.Value;
            return new OsFacts(
                ComputerName: name,
                LogonServer: "", // a Mac has no logon server; the row is simply not shown
                UserName: Environment.UserName,
                UserDisplayName: facts.DisplayName,
                UserEmail: facts.Email.Contains('@') ? facts.Email : "",
                OsVersion: facts.OsVersion,
                MachineId: facts.MachineId.Length > 0 ? facts.MachineId : name);
        }

        internal static string ShortHostName(string hostName)
        {
            var dot = hostName.IndexOf('.');
            return dot > 0 ? hostName[..dot] : hostName;
        }

        /// <summary>The hardware's own identifier, from the line  "IOPlatformUUID" = "…"  of ioreg's output.</summary>
        internal static string ParsePlatformUuid(string ioregOutput)
        {
            var match = PlatformUuid().Match(ioregOutput);
            return match.Success ? match.Groups[1].Value : "";
        }

        /// <summary>dscl prints "EMailAddress: someone@example.com", or the value on the following line when it is long.</summary>
        internal static string ParseDsclValue(string dsclOutput)
        {
            var colon = dsclOutput.IndexOf(':');
            if (colon < 0) return "";
            return dsclOutput[(colon + 1)..].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
        }

        private static string ReadOsVersion()
        {
            try
            {
                return DescribeSystemVersion(File.ReadAllText("/System/Library/CoreServices/SystemVersion.plist")) is { Length: > 0 } text
                    ? text
                    : RuntimeInformation.OSDescription;
            }
            catch (Exception)
            {
                return RuntimeInformation.OSDescription;
            }
        }

        /// <summary>Turns the system's version file into, for example, "macOS 15.2 (build 24C101)".</summary>
        internal static string DescribeSystemVersion(string plistXml)
        {
            var values = Plist.TopLevelStrings(plistXml);
            string Value(string key) => values.GetValueOrDefault(key, "");
            var version = Value("ProductVersion");
            if (version.Length == 0) return "";
            var name = Value("ProductName") is { Length: > 0 } product ? product : "macOS";
            var build = Value("ProductBuildVersion");
            return build.Length > 0 ? $"{name} {version} (build {build})" : $"{name} {version}";
        }

        [GeneratedRegex("\"IOPlatformUUID\"\\s*=\\s*\"([0-9A-Fa-f-]{36})\"")]
        private static partial Regex PlatformUuid();
    }
}
