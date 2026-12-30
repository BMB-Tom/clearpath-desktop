using System.Text.RegularExpressions;
using System.Xml.Linq;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>
/// The Windows and macOS editions must offer the same things. These tests read the two projects' source files and
/// fail when the Windows edition has a window, a field, a label or an install option the macOS edition lacks, so a
/// change made to one side cannot quietly be left out of the other.
///
/// They guard what can be read from the files. Behaviour lives in ClearPath.Desktop.Core, which both editions run.
/// </summary>
public sealed partial class EditionParityTests
{
    private static readonly string Desktop = FindDesktopFolder();
    private static readonly string Windows = Path.Combine(Desktop, "ClearPath.Desktop");
    private static readonly string Mac = Path.Combine(Desktop, "ClearPath.Desktop.Mac");
    private static readonly string Tools = Path.Combine(Desktop, "tools");

    internal static string FindDesktopFolder()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "ClearPath.Desktop.slnx"))) return folder.FullName;
        }
        throw new InvalidOperationException("The desktop folder (the one holding ClearPath.Desktop.slnx) was not found above the tests.");
    }

    /// <summary>The Windows edition's windows, by name: "TicketWindow", "SetupWindow" and so on.</summary>
    public static TheoryData<string> WindowNames()
    {
        var names = Directory.EnumerateFiles(Windows, "*Window.xaml").Select(file => Path.GetFileNameWithoutExtension(file)!).Order();
        return new TheoryData<string>(names);
    }

    private static string WindowsMarkup(string window) => File.ReadAllText(Path.Combine(Windows, window + ".xaml"));

    /// <summary>The macOS window's markup and code together: a label may be set in either.</summary>
    private static string MacSource(string window) =>
        File.ReadAllText(Path.Combine(Mac, window + ".axaml")) + "\n" + File.ReadAllText(Path.Combine(Mac, window + ".axaml.cs"));

    [Fact]
    public void There_are_windows_to_compare()
    {
        Assert.Equal(["FlyoutWindow", "MessageWindow", "RecordStepsWindow", "RecordVideoWindow", "SetupWindow", "TicketWindow"], WindowNames().Select(row => row.Data));
    }

    [Theory]
    [MemberData(nameof(WindowNames))]
    public void Every_window_of_the_Windows_edition_exists_in_the_macOS_edition(string window)
    {
        Assert.True(File.Exists(Path.Combine(Mac, window + ".axaml")), $"The macOS edition has no {window}.axaml.");
        Assert.True(File.Exists(Path.Combine(Mac, window + ".axaml.cs")), $"The macOS edition has no {window}.axaml.cs.");
    }

    [Theory]
    [MemberData(nameof(WindowNames))]
    public void Every_label_of_a_Windows_window_is_in_the_macOS_window(string window)
    {
        var labels = LabelAttribute().Matches(WindowsMarkup(window))
            .Select(match => System.Net.WebUtility.HtmlDecode(match.Groups[2].Value))
            .Where(text => text.Length > 0 && !text.StartsWith('{'))
            .Distinct()
            .ToList();
        var mac = MacSource(window);

        var missing = labels.Where(label => !mac.Contains($"\"{label}\"", StringComparison.Ordinal)).ToList();

        Assert.True(missing.Count == 0, $"{window}: the macOS edition is missing the label(s): {string.Join(" | ", missing)}");
    }

    [Theory]
    [MemberData(nameof(WindowNames))]
    public void Every_named_control_of_a_Windows_window_is_in_the_macOS_window(string window)
    {
        var names = ControlName().Matches(WindowsMarkup(window)).Select(match => match.Groups[1].Value).Distinct().ToList();
        var macNames = ControlName().Matches(File.ReadAllText(Path.Combine(Mac, window + ".axaml"))).Select(match => match.Groups[1].Value).ToHashSet();

        var missing = names.Where(name => !macNames.Contains(name)).ToList();

        Assert.True(missing.Count == 0, $"{window}: the macOS edition is missing the control(s): {string.Join(", ", missing)}");
    }

    [Theory]
    [MemberData(nameof(WindowNames))]
    public void The_named_controls_come_in_the_same_order_in_both_editions(string window)
    {
        // The order in the file is the order on the form, top to bottom. A control moved on one edition has to move on the other.
        var windows = ControlName().Matches(WindowsMarkup(window)).Select(match => match.Groups[1].Value).ToList();
        var mac = ControlName().Matches(File.ReadAllText(Path.Combine(Mac, window + ".axaml"))).Select(match => match.Groups[1].Value).Where(windows.Contains).ToList();

        Assert.Equal(windows, mac);
    }

    [Theory]
    [MemberData(nameof(WindowNames))]
    public void Text_limits_are_the_same_in_both_editions(string window)
    {
        static Dictionary<string, string> Limits(string markup) => ElementWithLimit().Matches(markup)
            .Select(match => (Name: ControlName().Match(match.Value), Limit: MaxLength().Match(match.Value)))
            .Where(pair => pair.Name.Success && pair.Limit.Success)
            .ToDictionary(pair => pair.Name.Groups[1].Value, pair => pair.Limit.Groups[1].Value);

        var windows = Limits(WindowsMarkup(window));
        var mac = Limits(File.ReadAllText(Path.Combine(Mac, window + ".axaml")));

        Assert.Equal(windows.OrderBy(pair => pair.Key), mac.OrderBy(pair => pair.Key));
    }

    [Fact]
    public void Both_editions_use_the_shared_session_and_form_rules()
    {
        // What the app does is written once. An edition that stopped using these would have its own copy to drift.
        foreach (var (file, uses) in new[]
        {
            ("App.xaml.cs", "session.RunItemAsync("), ("App.axaml.cs", "session.RunItemAsync("),
            ("App.xaml.cs", "AppSession.TrayMenu"), ("App.axaml.cs", "AppSession.TrayMenu"),
            ("App.xaml.cs", "StartActionAsync("), ("App.axaml.cs", "StartActionAsync("),
            ("App.xaml.cs", "session.StartCheckIns()"), ("App.axaml.cs", "session.StartCheckIns()"),
            ("TicketWindow.xaml.cs", "TicketForm.Validate("), ("TicketWindow.axaml.cs", "TicketForm.Validate("),
            ("TicketWindow.xaml.cs", "TicketForm.BuildRequest("), ("TicketWindow.axaml.cs", "TicketForm.BuildRequest("),
            ("TicketWindow.xaml.cs", "TicketForm.Urgencies"), ("TicketWindow.axaml.cs", "TicketForm.Urgencies"),
            ("TicketWindow.xaml.cs", "TicketForm.SendAsync("), ("TicketWindow.axaml.cs", "TicketForm.SendAsync("),
            ("TicketWindow.xaml.cs", "TicketForm.CheckVideo("), ("TicketWindow.axaml.cs", "TicketForm.CheckVideo("),
            ("TicketWindow.xaml.cs", "ScreenRecording.PlatformRecorder"), ("TicketWindow.axaml.cs", "ScreenRecording.PlatformRecorder"),
            ("TicketWindow.xaml.cs", "ScreenRecording.PermissionProblem()"), ("TicketWindow.axaml.cs", "ScreenRecording.PermissionProblem()"),
            ("RecordVideoWindow.xaml.cs", "VideoForm.Instructions"), ("RecordVideoWindow.axaml.cs", "VideoForm.Instructions"),
            ("RecordVideoWindow.xaml.cs", "recorder.Ended"), ("RecordVideoWindow.axaml.cs", "recorder.Ended"),
            ("SetupWindow.xaml.cs", "SetupForm.Failure("), ("SetupWindow.axaml.cs", "SetupForm.Failure("),
            ("MessageWindow.xaml.cs", "SmtpMail.SendAsync("), ("MessageWindow.axaml.cs", "SmtpMail.SendAsync("),
            ("RecordStepsWindow.xaml.cs", "RecordForm.Instructions"), ("RecordStepsWindow.axaml.cs", "RecordForm.Instructions"),
            ("FlyoutWindow.xaml.cs", "AboutRows()"), ("FlyoutWindow.axaml.cs", "AboutRows()"),
        })
        {
            var folder = file.Contains(".axaml") ? Mac : Windows;
            Assert.True(File.ReadAllText(Path.Combine(folder, file)).Contains(uses, StringComparison.Ordinal), $"{Path.GetFileName(folder)}\\{file} no longer uses {uses}");
        }
    }

    [Fact]
    public void Both_editions_run_the_same_command_line_modes()
    {
        Assert.Contains("CommandLine.TryRun(", File.ReadAllText(Path.Combine(Windows, "Cli.cs")));
        Assert.Contains("CommandLine.TryRun(", File.ReadAllText(Path.Combine(Mac, "Program.cs")));
    }

    [Fact]
    public void Both_editions_are_one_product_with_one_version_and_one_sample_configuration()
    {
        var windows = File.ReadAllText(Path.Combine(Windows, "ClearPath.Desktop.csproj"));
        var mac = File.ReadAllText(Path.Combine(Mac, "ClearPath.Desktop.Mac.csproj"));
        var shared = File.ReadAllText(Path.Combine(Desktop, "Directory.Build.props"));

        Assert.Contains("<Version>", shared);
        Assert.DoesNotContain("<Version>", windows);
        Assert.DoesNotContain("<Version>", mac);
        Assert.Contains("<AssemblyName>ClearPath</AssemblyName>", windows);
        Assert.Contains("<AssemblyName>ClearPath</AssemblyName>", mac);
        Assert.Contains(@"..\ClearPath.Desktop\clearpath.sample.json", mac); // the same file, not a copy
        Assert.False(File.Exists(Path.Combine(Mac, "clearpath.sample.json")));
    }

    // ---------- Installing ----------

    private static string WindowsInstaller => File.ReadAllText(Path.Combine(Tools, "Install-ClearPath.ps1"));
    private static string MacInstaller => File.ReadAllText(Path.Combine(Tools, "install-clearpath.sh"));

    [Fact]
    public void Every_option_of_the_Windows_install_script_exists_in_the_macOS_one()
    {
        var block = ParamBlock().Match(WindowsInstaller).Groups[1].Value;
        var options = ParamName().Matches(block).Select(match => match.Groups[1].Value).ToList();
        Assert.Contains("EnrollmentKey", options);

        // -EnrollmentKey on Windows is --enrollment-key on macOS.
        var missing = options.Select(option => "--" + Kebab().Replace(option, "$1-$2").ToLowerInvariant())
            .Where(option => !MacInstaller.Contains($"{option})", StringComparison.Ordinal))
            .ToList();

        Assert.True(missing.Count == 0, $"install-clearpath.sh is missing the option(s): {string.Join(", ", missing)}");
    }

    [Fact]
    public void Both_install_scripts_report_the_same_exit_codes()
    {
        static string ExitCodes(string script) => ExitCodeLine().Match(script.ReplaceLineEndings(" ")).Groups[1].Value
            .Replace("#", "").Replace("an administrator", "ROOT").Replace("root", "ROOT");

        var windows = Regex.Replace(ExitCodes(WindowsInstaller), @"\s+", " ").Trim();
        var mac = Regex.Replace(ExitCodes(MacInstaller), @"\s+", " ").Trim();

        Assert.StartsWith("0 installed, 2 no usable enrollment key", windows);
        Assert.Equal(windows, mac);
    }

    [Fact]
    public void Both_install_scripts_accept_the_same_enrollment_keys_and_default_portal()
    {
        const string pattern = "^[A-Za-z0-9_-]{8,200}$";
        Assert.Contains($"'{pattern}'", WindowsInstaller);
        Assert.Contains($"'{pattern}'", MacInstaller);

        var windowsPortal = Regex.Match(WindowsInstaller, @"\[string\]\$ServerUrl = '([^']*)'").Groups[1].Value;
        var macPortal = Regex.Match(MacInstaller, @"(?m)^SERVER_URL='([^']*)'").Groups[1].Value;
        Assert.NotEqual("", windowsPortal);
        Assert.Equal(windowsPortal, macPortal);
    }

    [Fact]
    public void The_macOS_scripts_can_run_on_a_Mac_as_they_are()
    {
        foreach (var name in new[] { "install-clearpath.sh", "install-local-mac.sh" })
        {
            var text = File.ReadAllText(Path.Combine(Tools, name));
            Assert.StartsWith("#!/bin/bash", text);
            Assert.DoesNotContain(text, character => character > 127); // plain ASCII, like the Windows script
        }
        // A Windows line ending would stop the script on a Mac. Git must hand it out with Unix ones, and the packaged copy is rewritten to be sure.
        Assert.Contains("*.sh text eol=lf", File.ReadAllText(Path.Combine(Desktop, ".gitattributes")));
        Assert.Contains("-replace \"`r`n\", \"`n\"", File.ReadAllText(Path.Combine(Tools, "package-mac.ps1")));
    }

    [Fact]
    public void The_app_is_known_to_macOS_by_one_identifier_everywhere()
    {
        var plist = XDocument.Parse(DocType().Replace(File.ReadAllText(Path.Combine(Mac, "Info.plist")), "")).Root!.Element("dict")!;
        string Value(string key) => plist.Elements("key").Single(element => element.Value == key).ElementsAfterSelf().First().Value;

        Assert.Equal(StartupRegistration.MacIdentifier, Value("CFBundleIdentifier"));
        Assert.Equal("ClearPath", Value("CFBundleExecutable"));
        Assert.Equal("{VERSION}", Value("CFBundleShortVersionString")); // filled in from Directory.Build.props when published
        Assert.Contains($"LABEL='{StartupRegistration.MacIdentifier}'", MacInstaller);
        Assert.Contains($"LABEL='{StartupRegistration.MacIdentifier}'", File.ReadAllText(Path.Combine(Tools, "install-local-mac.sh")));
    }

    [Fact]
    public void The_launch_agent_written_by_the_install_script_matches_the_one_the_app_writes()
    {
        static string Squash(string text) => Regex.Replace(text, @"\s+", "");
        var fromApp = Squash(StartupRegistration.LaunchAgent("$EXE")).Replace(StartupRegistration.MacIdentifier, "$LABEL");
        var script = Squash(MacInstaller);

        Assert.Contains(fromApp, script);
    }

    [Fact]
    public void Both_packages_are_built_the_same_way()
    {
        var windows = File.ReadAllText(Path.Combine(Tools, "package.ps1"));
        var mac = File.ReadAllText(Path.Combine(Tools, "package-mac.ps1"));

        foreach (var step in new[] { "$settings.serverUrl = $ServerUrl", "$settings.PSObject.Properties.Remove('enrollmentKey')", "--self-contained true", "-c Release" })
        {
            Assert.Contains(step, windows);
            Assert.Contains(step, mac);
        }
    }

    [GeneratedRegex(@"\b(Header|Content|Text|PlaceholderText|Title|AutomationProperties\.Name)=""([^""]*)""")]
    private static partial Regex LabelAttribute();

    [GeneratedRegex(@"x:Name=""([^""]+)""")]
    private static partial Regex ControlName();

    [GeneratedRegex(@"<[A-Za-z:.]+\b[^<>]*\bMaxLength=[^<>]*>")]
    private static partial Regex ElementWithLimit();

    [GeneratedRegex(@"MaxLength=""(\d+)""")]
    private static partial Regex MaxLength();

    [GeneratedRegex(@"(?s)\bparam\((.*?)\r?\n\)")]
    private static partial Regex ParamBlock();

    [GeneratedRegex(@"(?m)^\s*\[(?:string|switch)\]\$([A-Za-z]+)")]
    private static partial Regex ParamName();

    [GeneratedRegex("([a-z])([A-Z])")]
    private static partial Regex Kebab();

    [GeneratedRegex(@"Exit codes:\s*(.*?5 no rights as (?:an administrator|root) [(]not given, or nobody there to ask[)])")]
    private static partial Regex ExitCodeLine();

    [GeneratedRegex(@"<!DOCTYPE[^>]*>")]
    private static partial Regex DocType();
}
