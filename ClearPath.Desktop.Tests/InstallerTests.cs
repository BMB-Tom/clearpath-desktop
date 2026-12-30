using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>
/// The Windows installer (desktop\installer, a .msi) is one file for every company, so the company's enrollment key
/// travels in the name the portal saves it under. These cover reading the key back out of that name, and that the
/// installer puts things where the install script does, so either can update a computer the other set up.
/// </summary>
public sealed class InstallerTests : IDisposable
{
    private static readonly string Desktop = EditionParityTests.FindDesktopFolder();
    private static readonly string Package = File.ReadAllText(Path.Combine(Desktop, "installer", "Package.wxs"));

    private readonly TempFolder folder = new();

    public InstallerTests() => Directory.CreateDirectory(folder.Path);

    public void Dispose() => folder.Dispose();

    [Theory]
    [InlineData(@"C:\Users\pat\Downloads\ClearPath-Northwind-Dental-Group.cp_Ab3-_xyz9.msi", "cp_Ab3-_xyz9")]
    [InlineData("ClearPath-P-C-Sons.cp_0123456789abcdefABCDEF-_0123456789.msi", "cp_0123456789abcdefABCDEF-_0123456789")]
    [InlineData(@"C:\Users\pat\Downloads\ClearPath-Northwind.cp_Ab3-_xyz9 (1).msi", "cp_Ab3-_xyz9")] // saved a second time
    [InlineData(@"C:\Users\pat\Downloads\ClearPath-Northwind.cp_Ab3-_xyz9(2).msi", "cp_Ab3-_xyz9")]
    [InlineData("/Users/pat/Downloads/ClearPath-Northwind.cp_Ab3-_xyz9.msi", "cp_Ab3-_xyz9")]
    public void The_key_is_read_from_the_name_the_portal_gives_the_installer(string path, string expected)
    {
        Assert.Equal(expected, CommandLine.KeyFromFileName(path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(@"C:\Windows\Installer\1a2b3c.msi")] // the copy Windows keeps, used for a repair
    [InlineData("ClearPath-x64.msi")]
    [InlineData("ClearPath-Northwind.msi")]
    [InlineData("ClearPath-Northwind.cp_short.msi")] // too short to be a key
    [InlineData("ClearPath-Northwind.cp_Ab3 xyz9abc.msi")]
    [InlineData(@"C:\cp_folder.cp_Ab3-_xyz9\ClearPath-x64.msi")] // only the file's own name counts
    [InlineData("ClearPath-Northwind.xx_Ab3-_xyz9.msi")]
    public void A_name_without_a_key_gives_none(string? path)
    {
        Assert.Null(CommandLine.KeyFromFileName(path));
    }

    [Fact]
    public void The_installer_saves_the_key_from_its_own_name()
    {
        var target = folder.File("clearpath.json");

        var exitCode = CommandLine.TryRun(
            ["--set-enrollment-key-from", @"C:\Users\pat\Downloads\ClearPath-Northwind.cp_Ab3-_xyz9.msi", "--server-url", "https://clearpath.example.com", "--out", target],
            folder.Path);

        Assert.Equal(0, exitCode);
        var saved = AppConfig.Parse(File.ReadAllText(target));
        Assert.Equal("cp_Ab3-_xyz9", saved.EnrollmentKey);
        Assert.Equal("https://clearpath.example.com", saved.ServerUrl);
    }

    [Fact]
    public void An_installer_without_a_key_in_its_name_leaves_the_installed_key_alone()
    {
        var target = folder.File("clearpath.json");
        File.WriteAllText(target, new AppConfig { ServerUrl = "https://clearpath.example.com", EnrollmentKey = "cp_already-here" }.ToJson());
        var before = File.ReadAllText(target);

        // An empty address is what the installer passes when SERVERURL was not given.
        var exitCode = CommandLine.TryRun(["--set-enrollment-key-from", @"C:\Windows\Installer\1a2b3c.msi", "--server-url", "", "--out", target], folder.Path);

        Assert.Equal(0, exitCode); // not a failure: the install goes on
        Assert.Equal(before, File.ReadAllText(target));
    }

    [Fact]
    public void The_mode_is_one_of_the_command_line_modes()
    {
        Assert.True(CommandLine.IsCommand(["--set-enrollment-key-from", "x.msi"]));
    }

    [Fact]
    public void The_installer_and_the_install_script_put_things_in_the_same_places()
    {
        var script = File.ReadAllText(Path.Combine(Desktop, "tools", "Install-ClearPath.ps1"));

        // Program Files\ClearPath
        Assert.Contains("Join-Path $env:ProgramFiles 'ClearPath'", script);
        Assert.Contains("<StandardDirectory Id=\"ProgramFiles64Folder\">", Package);
        Assert.Contains("<Directory Id=\"INSTALLFOLDER\" Name=\"ClearPath\" />", Package);
        // Start at sign-in, for everyone
        Assert.Contains(@"'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'", script);
        Assert.Contains("Set-ItemProperty $runKey -Name ClearPath", script);
        Assert.Contains(@"Root=""HKLM"" Key=""Software\Microsoft\Windows\CurrentVersion\Run"" Name=""ClearPath""", Package);
        // The Start menu shortcut opens the popup
        Assert.Contains("$link.Arguments = '--show-popup'", script);
        Assert.Contains(@"Name=""ClearPath"" Arguments=""--show-popup""", Package);
        // The key is saved by the program itself
        Assert.Contains("'--set-enrollment-key', $EnrollmentKey", script);
        Assert.Contains("--set-enrollment-key &quot;[ENROLLMENTKEY]&quot;", Package);
        Assert.Contains("--set-enrollment-key-from &quot;[OriginalDatabase]&quot;", Package);
    }

    [Fact]
    public void Both_ways_of_installing_list_ClearPath_among_the_installed_apps_once()
    {
        var script = File.ReadAllText(Path.Combine(Desktop, "tools", "Install-ClearPath.ps1"));

        // The script adds its own entry, with an Uninstall that is this script's -Uninstall, kept in the program's folder.
        Assert.Contains(@"$appsKey = 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall'", script);
        Assert.Contains("Set-ItemProperty $key -Name DisplayName -Value 'ClearPath'", script);
        Assert.Contains("Set-ItemProperty $key -Name Publisher -Value 'BMB Solutions'", script);
        Assert.Contains("-File `\"$uninstaller`\" -Uninstall", script);
        Assert.Contains("$uninstaller = Join-Path $InstallDir 'Uninstall-ClearPath.ps1'", script);
        // Removing ClearPath removes the entry, and a test install into another folder never touches the list.
        Assert.Contains("Remove-Item (Join-Path $appsKey 'ClearPath') -Recurse -Force", script);
        Assert.Contains("try { Register-InstalledApp }", script);
        // The package lists itself (Windows Installer does that), under the same name and publisher.
        Assert.Contains("<Package Name=\"ClearPath\" Manufacturer=\"BMB Solutions\"", Package);
        // Never twice: the script adds nothing where the package is installed, and the package removes the script's entry.
        Assert.Contains("$_.DisplayName -eq 'ClearPath' -and $_.WindowsInstaller -eq 1", script);
        Assert.Contains(@"<RemoveRegistryKey Root=""HKLM"" Key=""Software\Microsoft\Windows\CurrentVersion\Uninstall\ClearPath"" Action=""removeOnInstall"" />", Package);
        Assert.Contains(@"<RemoveFile Id=""ScriptUninstaller"" Name=""Uninstall-ClearPath.ps1"" On=""both"" />", Package);
    }

    [Fact]
    public void The_install_script_reports_what_the_program_said_and_saves_the_agents_numbers_where_the_program_did_not()
    {
        // An install pushed by the RMM is watched by nobody: its output is all there is to go by afterwards.
        var script = File.ReadAllText(Path.Combine(Desktop, "tools", "Install-ClearPath.ps1"));

        Assert.Contains("-RedirectStandardOutput $said", script);
        Assert.Contains("Write-Host \"ClearPath.exe: $_\"", script);
        // The same file, in the same place and form, as NableAgent.SaveIdentity writes.
        Assert.Contains($"$saved = Join-Path $configDir '{NableAgent.SavedIdentityFileName}'", script);
        Assert.Contains("\"{`\"applianceId`\":`\"$appliance`\",`\"customerId`\":`\"$customer`\"}\"", script);
        Assert.Contains("if (-not $EnrollmentKey) { try { Save-AgentNumbers }", script);
    }

    [Fact]
    public void The_install_script_never_stops_half_way_because_a_file_is_in_use()
    {
        // Windows will not delete a program's file that is still open. The script used to delete first and copy
        // after, and stopped at the first such file with half the program gone.
        var script = File.ReadAllText(Path.Combine(Desktop, "tools", "Install-ClearPath.ps1"));

        // Everything running from the folder is stopped, however its path has to be found, until none is left.
        Assert.Contains("Get-CimInstance Win32_Process -Filter \"Name = 'ClearPath.exe'\"", script);
        Assert.Contains("for ($round = 0; $round -lt 8; $round++)", script);
        // What cannot be deleted is tried again, then moved aside (allowed for a file in use), never left in the way.
        Assert.Contains("$aside = \"$InstallDir.old\"", script);
        Assert.Contains("Move-Item -LiteralPath $file.FullName -Destination (Join-Path $to \"$number-$($file.Name)\") -Force", script);
        Assert.DoesNotContain("Get-ChildItem -LiteralPath $InstallDir -Force | Remove-Item -Recurse -Force -Confirm:$false\r\n  Copy-Item", script);
        Assert.Contains("  Clear-InstallDir\r\n  Copy-Item (Join-Path $package '*') $InstallDir -Recurse -Force", script);
    }

    [Fact]
    public void Every_way_of_installing_starts_ClearPath_for_whoever_is_signed_in()
    {
        // None of them runs as the person at the desk (an administrator, or the system account from the RMM), so
        // each hands the start to the program, which does it in the signed-in people's own sessions.
        var script = File.ReadAllText(Path.Combine(Desktop, "tools", "Install-ClearPath.ps1"));

        Assert.Contains("-ArgumentList '--start-for-signed-in-users'", script);
        Assert.Contains("ClearPath.exe&quot; --start-for-signed-in-users", Package);
        Assert.Contains(@"Action=""StartClearPath"" Before=""InstallFinalize"" Condition=""NOT (REMOVE=&quot;ALL&quot;) AND NOT NOLAUNCH""", Package);
        Assert.DoesNotContain("UILevel", Package); // a silent install starts it too
        Assert.Contains("launchctl bootstrap \"gui/", File.ReadAllText(Path.Combine(Desktop, "tools", "install-clearpath.sh")));
    }

    [Fact]
    public void A_person_without_rights_is_asked_for_them_and_a_script_with_nobody_to_ask_stops()
    {
        var windows = File.ReadAllText(Path.Combine(Desktop, "tools", "Install-ClearPath.ps1"));
        var mac = File.ReadAllText(Path.Combine(Desktop, "tools", "install-clearpath.sh"));

        Assert.Contains("if (-not $personPresent -or -not $PSCommandPath) { Stop-WithMessage 'Run this as an administrator.' 5 }", windows);
        Assert.Contains("Start-Process powershell.exe -ArgumentList $again -Verb RunAs -Wait -PassThru", windows);
        Assert.Contains("exec sudo bash \"$0\"", mac);
        Assert.Contains("stop_with_message 'Run this with sudo.' 5", mac);
    }

    [Fact]
    public void The_start_task_runs_as_the_signed_in_people_with_ordinary_rights()
    {
        var xml = System.Xml.Linq.XDocument.Parse(SignedInStart.TaskXml(@"C:\Program Files\ClearPath\ClearPath.exe"));
        System.Xml.Linq.XNamespace task = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        var principal = xml.Root!.Element(task + "Principals")!.Element(task + "Principal")!;
        var action = xml.Root!.Element(task + "Actions")!.Element(task + "Exec")!;

        Assert.Equal("S-1-5-32-545", principal.Element(task + "GroupId")!.Value); // the Users group, by id so the language does not matter
        Assert.Equal("LeastPrivilege", principal.Element(task + "RunLevel")!.Value);
        Assert.Null(xml.Root!.Element(task + "Triggers")); // run once by the installer, never on its own
        Assert.Equal(@"C:\Program Files\ClearPath\ClearPath.exe", action.Element(task + "Command")!.Value);
        // The program is started on its own, so it does not end when the task is removed.
        Assert.Equal("--start-detached", action.Element(task + "Arguments")!.Value);
    }

    [Fact]
    public void A_path_with_awkward_characters_survives_in_the_task()
    {
        var xml = System.Xml.Linq.XDocument.Parse(SignedInStart.TaskXml(@"C:\Tools & <Things>\ClearPath.exe"));

        Assert.Contains(@"C:\Tools & <Things>\ClearPath.exe", xml.Root!.Value);
    }

    [Fact]
    public void Starting_for_signed_in_people_without_the_program_says_so()
    {
        Assert.True(CommandLine.IsCommand(["--start-for-signed-in-users"]));
        Assert.True(CommandLine.IsCommand(["--start-detached"]));
        Assert.Equal(3, CommandLine.TryRun(["--start-for-signed-in-users"], folder.Path)); // an empty folder: nothing to start
    }

    [Fact]
    public void The_key_is_kept_out_of_the_installers_log()
    {
        Assert.Contains(@"<Property Id=""ENROLLMENTKEY"" Hidden=""yes"" />", Package);
        Assert.Equal(2, Package.Split(@"HideTarget=""yes""").Length - 1);
    }

    [Fact]
    public void The_portal_no_longer_puts_the_key_in_the_installers_name_and_the_program_still_reads_an_old_name()
    {
        var source = Path.Combine(Desktop, "..", "portal", "src", "backend", "staff", "installScript.ts");
        if (!File.Exists(source)) return; // the desktop folder on its own, without the portal beside it
        var portal = File.ReadAllText(source);

        // Since 23 December 2026 the portal hands the installer out under a name without a key. A file saved before
        // that still carries one between its last two dots, and is still read.
        Assert.Contains("`ClearPath-${companySlug(companyName)}.msi`", portal);
        Assert.DoesNotContain("${key}.msi", portal);
        Assert.Contains(@"\.(cp_[A-Za-z0-9_-]{8,200})", File.ReadAllText(Path.Combine(Desktop, "ClearPath.Desktop.Core", "CommandLine.cs")));
    }

    [Fact]
    public void The_installer_is_built_with_a_WiX_version_that_asks_no_fee()
    {
        // From version 6 the WiX binaries come with a yearly maintenance fee for anyone earning money with them.
        // Moving up is a billing decision, so it is Tom's to make, not a routine update.
        var project = File.ReadAllText(Path.Combine(Desktop, "installer", "ClearPath.Installer.wixproj"));

        Assert.Contains("Sdk=\"WixToolset.Sdk/5.", project);
        Assert.Contains("Include=\"WixToolset.Util.wixext\" Version=\"5.", project);
    }

    [Fact]
    public void The_package_script_builds_the_installer_from_the_same_files_as_the_zip()
    {
        var package = File.ReadAllText(Path.Combine(Desktop, "tools", "package.ps1"));

        Assert.Contains("ClearPath.Installer.wixproj", package);
        Assert.Contains("-p:SourceDir=$staging", package);
        Assert.Contains("'ClearPath-x64.msi'", package);
    }
}
