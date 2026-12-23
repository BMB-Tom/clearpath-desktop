using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace ClearPath.Desktop.Core;

/// <summary>What a menu item does when clicked. The first six match Connect2Help's action types.</summary>
public enum ActionType
{
    /// <summary>Opens a web address in the default browser.</summary>
    WebLink,
    /// <summary>Opens a new message in the default mail program (a mailto link).</summary>
    MailLink,
    /// <summary>Opens a new message in the mail program with a screenshot and/or problem-steps recording attached.</summary>
    MailAttach,
    /// <summary>Asks for a message and sends it directly through an SMTP server, with no mail program involved.</summary>
    MailNoClient,
    /// <summary>Runs a program on this computer.</summary>
    LocalCommand,
    /// <summary>A dividing line between groups of items.</summary>
    Separator,
    /// <summary>New in ClearPath: opens the support ticket form, which files the ticket through the ClearPath portal.</summary>
    NewTicket,
    /// <summary>New in ClearPath: opens the ClearPath portal in the default browser.</summary>
    OpenPortal,
}

public sealed class MenuItemConfig
{
    public ActionType Type { get; set; } = ActionType.WebLink;
    public string Text { get; set; } = "";

    /// <summary>WebLink: the address. LocalCommand: the program to run.</summary>
    public string Url { get; set; } = "";
    /// <summary>LocalCommand: its arguments.</summary>
    public string CommandArgs { get; set; } = "";
    /// <summary>Also record the click in the Windows Application event log (the system log on macOS), where the RMM can pick it up.</summary>
    public bool WriteToEventLog { get; set; }

    // Mail items
    public string MailTo { get; set; } = "";
    public string MailCc { get; set; } = "";
    public string MailBcc { get; set; } = "";
    public string MailSubject { get; set; } = "";
    public string MailMessage { get; set; } = "";
    public bool IncludeScreenshot { get; set; }
    public bool IncludeProblemSteps { get; set; }

    // MailNoClient only
    public string SmtpServer { get; set; } = "";
    public int SmtpPort { get; set; } = 25;
    public string SmtpFrom { get; set; } = "";
    public bool SmtpEnableSsl { get; set; }
    public bool SmtpUseDefaultCredentials { get; set; }
    public string SmtpUsername { get; set; } = "";
    public string SmtpPassword { get; set; } = "";
}

/// <summary>Optional colour overrides (hex, e.g. #094AB2). Anything left empty follows the system's light or dark theme.</summary>
public sealed class ColorConfig
{
    public string Background { get; set; } = "";
    public string Header { get; set; } = "";
    public string SubHeader { get; set; } = "";
    public string SectionHeader { get; set; } = "";
    public string SectionData { get; set; } = "";
    public string Border { get; set; } = "";
    public string ItemBackground { get; set; } = "";
    public string ItemFont { get; set; } = "";
    public string ItemHighlight { get; set; } = "";
}

/// <summary>
/// Everything that customises the tray app for one MSP and one customer. It plays the role of Connect2Help's tray.xml,
/// with the ClearPath connection settings added.
/// </summary>
public sealed class AppConfig
{
    public const string FileName = "clearpath.json";

    // --- ClearPath connection ---
    /// <summary>Address of the ClearPath portal, e.g. https://clearpath.example.com. Tickets are sent to {ServerUrl}/api.</summary>
    public string ServerUrl { get; set; } = "";
    /// <summary>The key that ties this installation to one customer company. Issued by staff in the portal.</summary>
    public string EnrollmentKey { get; set; } = "";

    // --- Identity and tray icon ---
    public string AppName { get; set; } = "ClearPath";
    public string Publisher { get; set; } = "";
    public string HoverText { get; set; } = "Support";
    public string HoverFailedText { get; set; } = "Support - Agent Failed - Please submit a support request to repair.";
    public string HoverUnknownText { get; set; } = "Support";
    /// <summary>Custom icon files for the three states (.ico on Windows; .png or .ico on macOS). Empty means the built-in ClearPath icon.</summary>
    public string Icon { get; set; } = "";
    public string FailedIcon { get; set; } = "";
    public string UnknownIcon { get; set; } = "";
    /// <summary>Watch the N-able agent on this computer and show the failed icon when it is not running.</summary>
    public bool MonitorNableAgent { get; set; } = true;
    public bool PreventMultipleInstances { get; set; } = true;

    // --- Updates ---
    /// <summary>Look for a newer version and offer it in the popup. Turn off where updates are only ever pushed by the RMM.</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>The GitHub repository releases come from, as "owner/name". Empty for the usual one.</summary>
    public string UpdateRepository { get; set; } = "";

    // --- Popup ---
    /// <summary>"dark" or "light" to keep the app in one look. Empty, it follows the system's setting.</summary>
    public string Theme { get; set; } = "";
    public int Width { get; set; } = 350;
    public string HeaderText { get; set; } = "";
    public string SubHeaderText { get; set; } = "Support Information";
    public string CustomHeaderText { get; set; } = "";
    public string CustomMessageText { get; set; } = "";
    public string LogoImage { get; set; } = "";
    /// <summary>Show the "About this computer" block (name, addresses, logon server, user).</summary>
    public bool IncludeEnvInfo { get; set; } = true;
    public ColorConfig Colors { get; set; } = new();

    public List<MenuItemConfig> Items { get; set; } = [];

    public static JsonSerializerOptions JsonOptions { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { OmitUnchangedSettings } },
    };

    /// <summary>
    /// Keeps a saved file short by leaving out every text, number and on/off setting that still has the value a new
    /// object starts with. That is the value it gets back on loading, so nothing is lost. (The serializer's own
    /// "ignore defaults" option will not do: it drops every false and 0, and several settings here start as true.)
    /// </summary>
    private static void OmitUnchangedSettings(JsonTypeInfo type)
    {
        if (type.Kind != JsonTypeInfoKind.Object || type.CreateObject is null) return;
        var untouched = type.CreateObject();
        foreach (var property in type.Properties)
        {
            if (property.Get is null) continue;
            if (property.PropertyType != typeof(string) && property.PropertyType != typeof(bool) && property.PropertyType != typeof(int)) continue;
            var initial = property.Get(untouched);
            property.ShouldSerialize = (_, value) => !Equals(value, initial);
        }
    }

    public static AppConfig Parse(string json) =>
        JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? throw new InvalidDataException("The configuration file is empty.");

    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    /// <summary>The machine-wide file, which an installer or the RMM manages. It wins over the file beside the program.</summary>
    public static string MachineConfigPath => OperatingSystem.IsMacOS()
        ? Path.Combine("/Library/Application Support", "ClearPath", FileName) // .NET's own "common application data" on macOS is /usr/share, which nothing may write to
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ClearPath", FileName);

    /// <summary>
    /// Where the configuration is looked for, in order: a machine-wide file an installer or RMM can manage, then a file
    /// beside the program.
    /// </summary>
    public static IReadOnlyList<string> SearchPaths(string applicationFolder) =>
    [
        MachineConfigPath,
        Path.Combine(applicationFolder, FileName),
    ];

    /// <summary>
    /// For an installer: writes the machine-wide file with this company's enrollment key (and the portal address, when
    /// one is given). Everything else comes from the file shipped beside the program, so a newer package brings its
    /// menu and branding with it; without one, the existing machine-wide file is kept as it is. Returns the file written.
    /// </summary>
    /// <param name="enrollmentKey">
    /// The company's key. Null for an install without one (the computer is then recognized through its N-able agent, or
    /// asks for its key): the portal address is saved and a key that is already installed is kept.
    /// </param>
    public static string SaveConnection(string applicationFolder, string? enrollmentKey, string? serverUrl = null, string? target = null)
    {
        target ??= MachineConfigPath;
        var shipped = Path.Combine(applicationFolder, FileName);
        var installed = File.Exists(target) ? Parse(File.ReadAllText(target)) : null;
        var basis = File.Exists(shipped) ? Parse(File.ReadAllText(shipped)) : installed ?? Default();
        basis.EnrollmentKey = (enrollmentKey ?? installed?.EnrollmentKey ?? "").Trim();
        if (!string.IsNullOrWhiteSpace(serverUrl)) basis.ServerUrl = serverUrl.Trim();
        if (basis.ApiBaseUri() is null) throw new InvalidDataException("The portal address is missing or is not an https address.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(target))!);
        File.WriteAllText(target, basis.ToJson());
        return target;
    }

    /// <summary>Loads the first configuration file found. Returns the path it came from, or null when the defaults were used.</summary>
    public static (AppConfig Config, string? Path) Load(string applicationFolder)
    {
        foreach (var path in SearchPaths(applicationFolder))
        {
            if (!File.Exists(path)) continue;
            return (Parse(File.ReadAllText(path)), path);
        }
        return (Default(), null);
    }

    /// <summary>A usable starting point when no file exists yet: the ClearPath items only, no MSP branding.</summary>
    public static AppConfig Default() => new()
    {
        Items =
        [
            new MenuItemConfig { Type = ActionType.NewTicket, Text = "Create Support Ticket" },
            new MenuItemConfig { Type = ActionType.OpenPortal, Text = "Open ClearPath Portal" },
        ],
    };

    /// <summary>The API base address, or null when no usable server address is configured.</summary>
    public Uri? ApiBaseUri()
    {
        if (!Uri.TryCreate(ServerUrl.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)) return null;
        return new Uri(uri, "api/");
    }
}
