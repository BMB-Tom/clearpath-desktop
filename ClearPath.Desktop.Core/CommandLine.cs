using System.Text.RegularExpressions;

namespace ClearPath.Desktop.Core;

/// <summary>
/// Command-line modes for installers and support staff, the same in both editions. Each returns an exit code (0 = success).
///   --import-tray-xml &lt;tray.xml&gt; [--out &lt;clearpath.json&gt;] [--server-url &lt;url&gt;] [--enrollment-key &lt;key&gt;]
///   --set-enrollment-key &lt;key&gt; [--server-url &lt;url&gt;] [--out &lt;clearpath.json&gt;]     for an install script
///   --set-enrollment-key-from &lt;installer file&gt; [--server-url &lt;url&gt;] [--out &lt;clearpath.json&gt;]     for the MSI
///   --start-for-signed-in-users     for an installer: starts the program for whoever is signed in (see SignedInStart)
///   --start-detached     starts the program on its own and returns at once
///   --selftest [--create-ticket]     checks the configuration, the agent status and the connection to the portal
///   --register-startup | --unregister-startup     start at sign-in for the current user
/// </summary>
public static partial class CommandLine
{
    private static readonly string[] Modes =
        ["--import-tray-xml", "--set-enrollment-key", "--set-enrollment-key-from", "--set-server-url", "--start-for-signed-in-users", "--start-detached", "--selftest", "--register-startup", "--unregister-startup", "--help", "/?"];

    public static bool Has(string[] args, string name) => args.Any(arg => string.Equals(arg, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the arguments ask for one of the modes above rather than for the app itself.</summary>
    public static bool IsCommand(string[] args) => Modes.Any(mode => Has(args, mode));

    /// <summary>Runs the mode the arguments ask for. Returns null when they ask for none, and the app should start.</summary>
    public static int? TryRun(string[] args, string applicationFolder)
    {
        if (!IsCommand(args)) return null; // the app itself reads --show-ticket and --show-popup
        string? Option(string name)
        {
            var index = Array.FindIndex(args, arg => string.Equals(arg, name, StringComparison.OrdinalIgnoreCase));
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
        }

        try
        {
            if (Has(args, "--import-tray-xml")) return ImportTrayXml(applicationFolder, Option("--import-tray-xml"), Option("--out"), Option("--server-url"), Option("--enrollment-key"));
            if (Has(args, "--set-enrollment-key-from")) return SetEnrollmentKeyFrom(applicationFolder, Option("--set-enrollment-key-from"), Option("--server-url"), Option("--out"));
            if (Has(args, "--set-server-url")) return SetServerUrl(applicationFolder, Option("--set-server-url"), Option("--out"));
            if (Has(args, "--set-enrollment-key")) return SetEnrollmentKey(applicationFolder, Option("--set-enrollment-key"), Option("--server-url"), Option("--out"));
            if (Has(args, "--start-for-signed-in-users")) return SignedInStart.StartForSignedInUsers(applicationFolder);
            if (Has(args, "--start-detached")) return SignedInStart.StartDetached(applicationFolder);
            if (Has(args, "--selftest")) return SelfTest(applicationFolder, Has(args, "--create-ticket"));
            if (Has(args, "--register-startup")) return RegisterStartup(true);
            if (Has(args, "--unregister-startup")) return RegisterStartup(false);
            return Help();
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine($"Failed: {exception.Message}");
            Log.Error("Command-line mode failed", exception);
            return 1;
        }
    }

    private static int Help()
    {
        Console.WriteLine($"""
            ClearPath desktop app
              (no arguments)         start in the {Platform.TrayName}
              --show-popup           start and open the support popup
              --show-ticket          start and open the new ticket form
              --import-tray-xml <tray.xml> [--out <clearpath.json>] [--server-url <url>] [--enrollment-key <key>]
                                     convert a Connect2Help configuration
              --set-enrollment-key <key> [--server-url <url>] [--out <clearpath.json>]
                                     save this company's enrollment key for every user of this computer
              --set-enrollment-key-from <installer file> [--server-url <url>] [--out <clearpath.json>]
                                     the same, with the key read from the installer's file name
              --set-server-url <url> [--out <clearpath.json>]
                                     for an install without a key: save the portal's address and keep any key
                                     already installed; the computer is then recognized through its N-able agent
              --start-for-signed-in-users
                                     for an installer: start ClearPath for the people who are signed in
              --selftest [--create-ticket]
                                     check configuration, agent status and the portal connection
              --register-startup     start when the current user signs in to {Platform.OsName}
              --unregister-startup   stop starting at sign-in
            """);
        return 0;
    }

    private static int ImportTrayXml(string applicationFolder, string? source, string? destination, string? serverUrl, string? enrollmentKey)
    {
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            Console.Error.WriteLine("Give the path to an existing tray.xml file.");
            return 2;
        }
        var config = TrayXmlImporter.Import(File.ReadAllText(source), serverUrl ?? "", enrollmentKey ?? "");
        var target = destination ?? Path.Combine(applicationFolder, AppConfig.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        File.WriteAllText(target, config.ToJson());
        Console.WriteLine($"Wrote {target} with {config.Items.Count} menu items.");
        if (config.ApiBaseUri() is null) Console.WriteLine("Note: serverUrl is not set yet, so tickets cannot be sent until it is.");
        return 0;
    }

    /// <summary>
    /// Every install passes through one of the modes below, with an administrator's or the system account's rights.
    /// That is the moment the N-able agent's own files can be read, which the person at the desk may not do: the
    /// agent's two numbers are copied beside the configuration, so the program can ask the portal to recognize the
    /// computer. It never fails an install: without the numbers the program asks for an enrollment key, as before.
    /// </summary>
    private static void SaveAgentIdentity(string configurationFile)
    {
        try
        {
            var written = NableAgent.SaveIdentity(Path.GetDirectoryName(Path.GetFullPath(configurationFile)));
            Console.WriteLine(written is null
                ? "The N-able agent gave no appliance and customer number here."
                : $"Saved the N-able agent's appliance and customer number in {written}");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Console.WriteLine($"The N-able agent's numbers could not be saved: {exception.Message}");
        }
    }

    /// <summary>What an install script calls. Needs administrator rights, because the file is machine-wide.</summary>
    private static int SetEnrollmentKey(string applicationFolder, string? enrollmentKey, string? serverUrl, string? destination)
    {
        if (string.IsNullOrWhiteSpace(enrollmentKey) || enrollmentKey.StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Give the enrollment key.");
            return 2;
        }
        try
        {
            var written = AppConfig.SaveConnection(applicationFolder, enrollmentKey, serverUrl, destination);
            Console.WriteLine($"Wrote {written}");
            SaveAgentIdentity(written);
            return 0;
        }
        catch (InvalidDataException exception)
        {
            Console.Error.WriteLine($"{exception.Message} Pass --server-url.");
            return 2;
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Access denied. {Platform.AdminHint}");
            return 5;
        }
    }

    /// <summary>
    /// What an install without an enrollment key calls: the portal's address is saved for every user of the computer
    /// and nothing else changes. The program then asks the portal to recognize the computer by its N-able agent, and
    /// asks the person for a key only if that is refused.
    /// </summary>
    private static int SetServerUrl(string applicationFolder, string? serverUrl, string? destination)
    {
        if (string.IsNullOrWhiteSpace(serverUrl) || serverUrl.StartsWith("--", StringComparison.Ordinal))
        {
            Console.Error.WriteLine("Give the portal's address.");
            return 2;
        }
        try
        {
            var written = AppConfig.SaveConnection(applicationFolder, enrollmentKey: null, serverUrl, destination);
            Console.WriteLine($"Wrote {written}");
            SaveAgentIdentity(written);
            return 0;
        }
        catch (InvalidDataException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 2;
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Access denied. {Platform.AdminHint}");
            return 5;
        }
    }

    /// <summary>
    /// What the MSI calls when it was not given a key outright. The portal hands staff the installer under a name
    /// that carries the company's key ("ClearPath-Northwind-Dental.cp_….msi"), because the file itself is the same
    /// for every company and cannot hold one. A name with no key in it changes nothing: an update keeps the key
    /// that is installed, and a new computer asks for it when the program first starts.
    /// </summary>
    private static int SetEnrollmentKeyFrom(string applicationFolder, string? installerPath, string? serverUrl, string? destination)
    {
        if (KeyFromFileName(installerPath) is not { } enrollmentKey)
        {
            Console.WriteLine("That file name carries no enrollment key. The settings were left as they are.");
            SaveAgentIdentity(destination ?? AppConfig.MachineConfigPath);
            return 0;
        }
        return SetEnrollmentKey(applicationFolder, enrollmentKey, serverUrl, destination);
    }

    /// <summary>
    /// The enrollment key in an installer's file name: the part between the last two dots, as in
    /// "ClearPath-Northwind-Dental.cp_Ab3….msi". A browser's " (1)" for a second download is allowed for. Null when
    /// there is none.
    /// </summary>
    internal static string? KeyFromFileName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var name = path[(path.LastIndexOfAny(['\\', '/']) + 1)..];
        var match = KeyInFileName().Match(name);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\.(cp_[A-Za-z0-9_-]{8,200})(?: ?\(\d+\))?\.[A-Za-z0-9]{1,5}$")]
    private static partial Regex KeyInFileName();

    private static int SelfTest(string applicationFolder, bool createTicket)
    {
        var (config, path) = AppConfig.Load(applicationFolder);
        Console.WriteLine($"Configuration: {path ?? "(none found; using defaults)"}");
        Console.WriteLine($"Menu items:    {config.Items.Count}");
        var info = SystemInfo.Collect();
        var agent = NableAgent.Read();
        Console.WriteLine($"Computer:      {info.ComputerName}  ({info.OsVersion})");
        Console.WriteLine($"User:          {info.UserName}");
        Console.WriteLine($"Addresses:     {string.Join(", ", info.IPv4Addresses)}");
        Console.WriteLine($"N-able agent:  {agent.Status}{(agent.ApplianceId.Length > 0 ? $" (device {agent.ApplianceId}{(agent.CustomerId.Length > 0 ? $", customer {agent.CustomerId}" : "")})" : "")}");
        Console.WriteLine($"{Platform.RecorderName} available: {ProblemStepsRecorder.IsAvailable}");

        using var client = new ClearPathClient(config);
        if (!client.IsConfigured)
        {
            Console.WriteLine("ClearPath:     not set up (serverUrl is required, and an enrollment key or an N-able agent the portal recognizes)");
            return 3;
        }
        var portal = client.GetPortalInfoAsync().GetAwaiter().GetResult();
        Console.WriteLine($"ClearPath:     connected as a computer of \"{portal.CompanyName}\"  ({portal.PortalUrl})");

        if (createTicket)
        {
            var result = client.SubmitTicketAsync(new TicketRequest(
                Summary: $"ClearPath self-test from {info.ComputerName}",
                Description: "This ticket was created by the ClearPath desktop app's self-test. It can be closed.",
                Urgency: "low",
                UsersAffected: null,
                Phone: null,
                ContactName: info.UserDisplayName.Length > 0 ? info.UserDisplayName : info.UserName,
                ContactEmail: info.UserEmail.Contains('@') ? info.UserEmail : "selftest@clearpath.invalid",
                Environment: info.ToTicketEnvironment(agent),
                Screenshot: null)).GetAwaiter().GetResult();
            Console.WriteLine($"Ticket:        {result.Status}  {result.Message}");
        }
        return 0;
    }

    private static int RegisterStartup(bool enable)
    {
        Console.WriteLine(StartupRegistration.Set(enable));
        return 0;
    }
}
