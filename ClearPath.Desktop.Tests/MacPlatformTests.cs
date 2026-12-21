using System.Security.Cryptography;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>
/// The parts of the shared library that only run on a Mac, tested here on what can be tested without one: how they
/// read what macOS's tools print, and what they would hand to those tools. Whether macOS answers as expected can
/// only be seen on a Mac.
/// </summary>
public sealed class MacPlatformTests : IDisposable
{
    private readonly TempFolder folder = new();

    public void Dispose() => folder.Dispose();

    // ---------- Facts about the computer ----------

    [Theory]
    [InlineData("Toms-MacBook-Pro.local", "Toms-MacBook-Pro")]
    [InlineData("front-desk", "front-desk")]
    [InlineData("", "")]
    public void The_computer_name_drops_the_network_suffix(string hostName, string expected) =>
        Assert.Equal(expected, SystemInfo.MacFacts.ShortHostName(hostName));

    [Fact]
    public void The_hardware_id_is_read_from_ioreg()
    {
        const string output = """
            +-o J314sAP  <class IOPlatformExpertDevice, id 0x100000254, registered, matched, active, busy 0 (0 ms), retain 40>
                {
                  "IOPolledInterface" = "AppleARMWatchdogTimerHibernateHandler is not serializable"
                  "IOPlatformSerialNumber" = "C02XXXXXXXXX"
                  "IOPlatformUUID" = "9C2A6F0E-11B4-5D2C-8A77-0F3B6E1D4C55"
                  "manufacturer" = <"Apple Inc.">
                }
            """;

        Assert.Equal("9C2A6F0E-11B4-5D2C-8A77-0F3B6E1D4C55", SystemInfo.MacFacts.ParsePlatformUuid(output));
        Assert.Equal("", SystemInfo.MacFacts.ParsePlatformUuid("nothing useful"));
    }

    [Theory]
    [InlineData("EMailAddress: marcus@example.com\n", "marcus@example.com")]
    [InlineData("EMailAddress:\n marcus@example.com\n", "marcus@example.com")]
    [InlineData("No such key: EMailAddress\n", "EMailAddress")] // not an address: the caller keeps it only if it has an @
    [InlineData("", "")]
    public void The_users_email_is_read_from_dscl(string output, string expected) =>
        Assert.Equal(expected, SystemInfo.MacFacts.ParseDsclValue(output));

    [Fact]
    public void The_macOS_version_is_described_from_the_systems_version_file()
    {
        const string plist = """
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>ProductBuildVersion</key>
                <string>24C101</string>
                <key>ProductName</key>
                <string>macOS</string>
                <key>ProductVersion</key>
                <string>15.2</string>
                <key>iOSSupportVersion</key>
                <string>18.2</string>
            </dict>
            </plist>
            """;

        Assert.Equal("macOS 15.2 (build 24C101)", SystemInfo.MacFacts.DescribeSystemVersion(plist));
        Assert.Equal("", SystemInfo.MacFacts.DescribeSystemVersion("<plist version=\"1.0\"><dict/></plist>"));
    }

    // ---------- The N-able agent ----------

    private string AgentRoot() => Directory.CreateDirectory(folder.File("disk")).FullName;

    [Fact]
    public void A_Mac_without_the_agent_reports_unknown()
    {
        var root = AgentRoot();

        Assert.Equal(AgentStatus.Unknown, NableAgent.MacAgent.ReadStatus(root, () => true));
        Assert.Equal(new NableAgentInfo(AgentStatus.Unknown, "", ""), NableAgent.MacAgent.Read(root, () => true));
    }

    [Fact]
    public void An_installed_agent_is_normal_when_running_and_failed_when_not()
    {
        var root = AgentRoot();
        Directory.CreateDirectory(Path.Combine(root, "Library", "N-central Agent"));

        Assert.Equal(AgentStatus.Normal, NableAgent.MacAgent.ReadStatus(root, () => true));
        Assert.Equal(AgentStatus.Failed, NableAgent.MacAgent.ReadStatus(root, () => false));
    }

    [Fact]
    public void An_agent_known_only_by_its_launch_daemon_counts_as_installed()
    {
        var root = AgentRoot();
        var daemons = Directory.CreateDirectory(Path.Combine(root, "Library", "LaunchDaemons")).FullName;
        File.WriteAllText(Path.Combine(daemons, "com.n-central.agent.plist"), "<plist/>");

        Assert.Equal(AgentStatus.Failed, NableAgent.MacAgent.ReadStatus(root, () => false));
    }

    [Fact]
    public void The_device_id_and_server_are_read_from_the_agents_settings()
    {
        var root = AgentRoot();
        var agent = Directory.CreateDirectory(Path.Combine(root, "Library", "N-central Agent")).FullName;
        File.WriteAllText(Path.Combine(agent, "nagent.conf"), """
            [main]
            logfilename=/var/log/N-able/N-agent/nagent.log
            [soap]
            applianceid = 1234567890
            serverport=443
            server=ncentral.example.com
            protocol=https
            """);

        var info = NableAgent.MacAgent.Read(root, () => true);

        Assert.Equal(new NableAgentInfo(AgentStatus.Normal, "1234567890", "ncentral.example.com"), info);
    }

    [Fact]
    public void The_older_agents_settings_folder_is_read_too()
    {
        var root = AgentRoot();
        var etc = Directory.CreateDirectory(Path.Combine(root, "Applications", "Mac_Agent.app", "Contents", "Daemon", "etc")).FullName;
        File.WriteAllText(Path.Combine(etc, "nagent.conf"), "[soap]\r\napplianceid=42\r\nserver_ro=\"rmm.example.com\"\r\n");

        var info = NableAgent.MacAgent.Read(root, () => false);

        Assert.Equal(new NableAgentInfo(AgentStatus.Failed, "42", "rmm.example.com"), info);
    }

    [Fact]
    public void A_setting_that_is_missing_or_empty_is_left_out()
    {
        Assert.Equal("", NableAgent.MacAgent.ReadKeyValue("applianceid=\nother=1\n", key => key == "applianceid"));
        Assert.Equal("", NableAgent.MacAgent.ReadKeyValue("# applianceid is set by the installer\n", key => key == "applianceid"));
        Assert.Equal("7", NableAgent.MacAgent.ReadKeyValue("applianceid=\napplianceid=7\n", key => key == "applianceid"));
    }

    // ---------- The stored device token ----------

    [Fact]
    public void A_token_protected_for_this_computer_and_user_is_read_back()
    {
        var token = Encoding.UTF8.GetBytes("token-123");

        var stored = PortableProtection.Protect(token, "machine-1|marcus");

        Assert.Equal(token, PortableProtection.Unprotect(stored, "machine-1|marcus"));
        Assert.DoesNotContain("token-123", Encoding.UTF8.GetString(stored));
        Assert.NotEqual(stored, PortableProtection.Protect(token, "machine-1|marcus")); // a fresh nonce each time
    }

    [Fact]
    public void A_token_copied_to_another_computer_or_user_cannot_be_read()
    {
        var stored = PortableProtection.Protect(Encoding.UTF8.GetBytes("token-123"), "machine-1|marcus");

        Assert.ThrowsAny<CryptographicException>(() => PortableProtection.Unprotect(stored, "machine-2|marcus"));
        Assert.ThrowsAny<CryptographicException>(() => PortableProtection.Unprotect(stored, "machine-1|dana"));
        Assert.ThrowsAny<CryptographicException>(() => PortableProtection.Unprotect([1, 2, 3], "machine-1|marcus"));
    }

    // ---------- Starting at sign-in ----------

    [Fact]
    public void The_launch_agent_starts_the_program_at_sign_in()
    {
        var text = StartupRegistration.LaunchAgent("/Applications/Smith & Sons/ClearPath.app/Contents/MacOS/ClearPath");

        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(text), settings);
        var dict = XDocument.Load(reader).Root!.Element("dict")!;
        var keys = dict.Elements("key").Select(key => key.Value).ToList();
        XElement ValueOf(string key) => dict.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First();

        Assert.Equal(["Label", "ProgramArguments", "RunAtLoad", "LimitLoadToSessionType", "ProcessType"], keys);
        Assert.Equal("com.bmbsolutions.clearpath", ValueOf("Label").Value);
        Assert.Equal(["/Applications/Smith & Sons/ClearPath.app/Contents/MacOS/ClearPath"], ValueOf("ProgramArguments").Elements("string").Select(e => e.Value));
        Assert.Equal("true", ValueOf("RunAtLoad").Name.LocalName);
        Assert.Equal("Aqua", ValueOf("LimitLoadToSessionType").Value);
    }

    [Fact]
    public void Turning_start_at_sign_in_on_and_off_writes_and_removes_the_launch_agent()
    {
        var path = Path.Combine(folder.Path, "Library", "LaunchAgents", "com.bmbsolutions.clearpath.plist");

        StartupRegistration.SetMac(true, "/Applications/ClearPath.app/Contents/MacOS/ClearPath", path);
        Assert.Contains("<string>/Applications/ClearPath.app/Contents/MacOS/ClearPath</string>", File.ReadAllText(path));

        StartupRegistration.SetMac(false, "/Applications/ClearPath.app/Contents/MacOS/ClearPath", path);
        Assert.False(File.Exists(path));
        StartupRegistration.SetMac(false, "/Applications/ClearPath.app/Contents/MacOS/ClearPath", path); // already off: no error
    }

    // ---------- Placeholders and commands written for Windows ----------

    [Fact]
    public void Windows_style_variables_in_a_configuration_are_answered_on_a_Mac()
    {
        string? Lookup(string name) => Placeholders.WindowsStyleVariable(name, "FRONT-01");

        Assert.Equal("Computer: FRONT-01", Placeholders.ExpandWith("Computer: %COMPUTERNAME%", Lookup));
        Assert.Equal("Computer: FRONT-01", Placeholders.ExpandWith("Computer: %computername%", Lookup));
        Assert.Equal($"{Environment.UserName} here", Placeholders.ExpandWith("%USERNAME% here", Lookup));
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Placeholders.ExpandWith("%USERPROFILE%", Lookup));
        Assert.DoesNotContain("%", Placeholders.ExpandWith("%TEMP%", Lookup));
    }

    [Fact]
    public void An_unknown_variable_and_a_lone_percent_sign_are_left_as_written()
    {
        string? Lookup(string name) => Placeholders.WindowsStyleVariable(name, "FRONT-01");

        Assert.Equal("%NOT_A_VARIABLE% and 50% off", Placeholders.ExpandWith("%NOT_A_VARIABLE% and 50% off", Lookup));
    }

    [Fact]
    public void A_local_command_that_names_an_application_is_opened_through_macOS()
    {
        var start = ActionRunner.MacCommand("/Applications/TeamViewer QuickSupport.app", "");
        Assert.Equal("/usr/bin/open", start.FileName);
        Assert.Equal("-a \"/Applications/TeamViewer QuickSupport.app\"", start.Arguments);
        Assert.False(start.UseShellExecute);

        var withArguments = ActionRunner.MacCommand("/Applications/Safari.app", "https://example.com");
        Assert.Equal("-a \"/Applications/Safari.app\" --args https://example.com", withArguments.Arguments);
    }

    [Fact]
    public void A_local_command_that_names_a_program_is_started_directly()
    {
        var start = ActionRunner.MacCommand("/usr/local/bin/support-tool", "--collect logs");

        Assert.Equal("/usr/local/bin/support-tool", start.FileName);
        Assert.Equal("--collect logs", start.Arguments);
        Assert.False(start.UseShellExecute);
    }

    // ---------- Mail with attachments ----------

    [Theory]
    [InlineData("/System/Applications/Mail.app", true)]
    [InlineData("/System/Applications/Mail.app/", true)]
    [InlineData("/Applications/Microsoft Outlook.app", true)]
    [InlineData("/Applications/Thunderbird.app", false)]
    [InlineData("", false)]
    public void Only_mail_programs_ClearPath_can_drive_get_a_script(string program, bool expected) =>
        Assert.Equal(expected, MacMail.ScriptFor(program) is not null);

    [Fact]
    public void Each_mail_program_gets_its_own_script()
    {
        Assert.Same(MacMail.AppleMailScript, MacMail.ScriptFor("/System/Applications/Mail.app"));
        Assert.Same(MacMail.OutlookScript, MacMail.ScriptFor("/Applications/Microsoft Outlook.app"));
        Assert.Contains("\"Mail\"", MacMail.AppleMailScript);
        Assert.Contains("\"Microsoft Outlook\"", MacMail.OutlookScript);
    }

    [Fact]
    public void The_message_is_handed_to_the_script_as_arguments_never_as_script_text()
    {
        var arguments = MacMail.Arguments(
            to: "help@example.com; second@example.com",
            cc: "",
            bcc: "audit@example.com",
            subject: "Help \"now\"",
            body: "Line one\r\nLine two",
            attachmentPaths: ["/tmp/screenshot.jpg", "/tmp/recording.mov"]);

        Assert.Equal(
            ["Help \"now\"", "Line one\nLine two", "help@example.com\nsecond@example.com", "", "audit@example.com", "/tmp/screenshot.jpg", "/tmp/recording.mov"],
            arguments);
    }

    // ---------- The screen video for a ticket ----------

    private string Video(string name, int bytes)
    {
        Directory.CreateDirectory(folder.Path);
        var path = folder.File(name);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    [Fact]
    public void A_video_that_already_fits_is_sent_as_it_was_recorded()
    {
        var recorded = Video("video.mov", 900);
        var asked = 0;

        var result = MacScreenRecorder.FitUnderLimit(recorded, 1000, (_, _, _) => { asked++; return true; });

        Assert.Equal(recorded, result);
        Assert.Equal(0, asked);
        Assert.True(File.Exists(recorded));
    }

    [Fact]
    public void A_video_that_is_too_large_is_made_smaller_step_by_step_until_it_fits()
    {
        var recorded = Video("video.mov", 5000);
        var sizes = new Dictionary<string, int> { ["Preset1280x720"] = 3000, ["Preset960x540"] = 1500, ["Preset640x480"] = 800 };
        var tried = new List<string>();

        var result = MacScreenRecorder.FitUnderLimit(recorded, 1000, (source, preset, output) =>
        {
            Assert.Equal(recorded, source);
            tried.Add(preset);
            File.WriteAllBytes(output, new byte[sizes[preset]]);
            return true;
        });

        Assert.Equal(["Preset1280x720", "Preset960x540", "Preset640x480"], tried);
        Assert.Equal(folder.File("video-Preset640x480.mov"), result);
        Assert.Equal(800, new FileInfo(result!).Length);
        Assert.Equal("video/quicktime", ScreenRecording.ContentType(result!));
        // Only the file that is sent is left behind.
        Assert.Equal([result!], Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void A_video_that_cannot_be_made_small_enough_is_not_sent_and_nothing_is_left_behind()
    {
        var recorded = Video("video.mov", 5000);
        var tried = new List<string>();

        var result = MacScreenRecorder.FitUnderLimit(recorded, 1000, (_, preset, output) =>
        {
            tried.Add(preset);
            if (preset == "Preset960x540") return false; // the converter failed on this one
            File.WriteAllBytes(output, new byte[2000]);
            return true;
        });

        Assert.Null(result);
        Assert.Equal(MacScreenRecorder.ShrinkPresets, tried);
        Assert.Empty(Directory.GetFiles(folder.Path));
    }

    [Fact]
    public void The_video_is_kept_within_the_limits_the_portal_sets_for_both_editions()
    {
        Assert.False(MacScreenRecorder.IsAvailable); // these tests run on Windows
        Assert.Throws<InvalidOperationException>(() => new MacScreenRecorder().Start());
        var unused = new MacScreenRecorder();
        unused.Abandon(); // nothing was started: no error, and whoever is waiting is released
        Assert.True(unused.Ended.IsCompleted);
    }

    // ---------- Property lists ----------

    [Fact]
    public void Text_put_into_a_property_list_is_escaped()
    {
        Assert.Equal("Smith &amp; Sons &lt;IT&gt;", Plist.Escape("Smith & Sons <IT>"));
    }

    [Fact]
    public void Only_the_top_level_text_values_of_a_property_list_are_read()
    {
        var values = Plist.TopLevelStrings("""
            <plist version="1.0"><dict>
              <key>Name</key><string>ClearPath</string>
              <key>Flag</key><true/>
              <key>Nested</key><dict><key>Inner</key><string>hidden</string></dict>
              <key>After</key><string>seen</string>
            </dict></plist>
            """);

        Assert.Equal("ClearPath", values["Name"]);
        Assert.Equal("seen", values["After"]);
        Assert.False(values.ContainsKey("Inner"));
        Assert.False(values.ContainsKey("Flag"));
    }
}
