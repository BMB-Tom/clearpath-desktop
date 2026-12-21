using System.Net;
using System.Security.Cryptography;
using System.Text;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>Finding, fetching and handing over a newer version. GitHub is played by a handler that answers from memory.</summary>
public sealed class UpdaterTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), $"clearpath-updater-tests-{Guid.NewGuid():N}");

    public UpdaterTests() => Directory.CreateDirectory(folder);

    public void Dispose()
    {
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
    }

    /// <summary>A pretend release: the files by address, and every address that was asked for.</summary>
    private sealed class Releases : HttpMessageHandler
    {
        public Dictionary<string, byte[]> Files { get; } = [];
        public List<string> Asked { get; } = [];

        /// <summary>Moves the files to the address of version 99.0.0, which is newer than any real build under test.</summary>
        public Releases Tagged99()
        {
            foreach (var address in Files.Keys.Where(key => key.Contains("/download/v0.2.0/", StringComparison.Ordinal)).ToList())
            {
                Files[address.Replace("/download/v0.2.0/", "/download/v99.0.0/", StringComparison.Ordinal)] = Files[address];
                Files.Remove(address);
            }
            return this;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var address = request.RequestUri!.ToString();
            Asked.Add(address);
            // Nothing about the computer or its company goes to GitHub.
            Assert.False(request.Headers.Contains("x-clearpath-device"));
            Assert.Null(request.Content);
            return Task.FromResult(Files.TryGetValue(address, out var content)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content) }
                : new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }

    private const string Latest = "https://github.com/BMB-Tom/clearpath-desktop/releases/latest/download/clearpath-update.json";
    private const string Tagged = "https://github.com/BMB-Tom/clearpath-desktop/releases/download/v0.2.0/";

    private static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    private static string Manifest(string version, byte[] package, byte[]? installer = null, string system = "windows-x64", string packageName = "ClearPath-x64.msi") => $$"""
        {
          "version": "{{version}}",
          "notes": "Screenshots and videos on tickets.",
          "systems": {
            "{{system}}": {
              "package": { "name": "{{packageName}}", "sha256": "{{Sha(package)}}", "size": {{package.Length}} }{{(installer is null ? "" : $$""", "installer": { "name": "install-clearpath.sh", "sha256": "{{Sha(installer)}}", "size": {{installer.Length}} }""")}}
            }
          }
        }
        """;

    private static Releases Release(string version, byte[] package, byte[]? installer = null, string system = "windows-x64", string packageName = "ClearPath-x64.msi")
    {
        var releases = new Releases();
        releases.Files[Latest] = Encoding.UTF8.GetBytes(Manifest(version, package, installer, system, packageName));
        releases.Files[Tagged + packageName] = package;
        if (installer is not null) releases.Files[Tagged + "install-clearpath.sh"] = installer;
        return releases;
    }

    [Theory]
    [InlineData("0.2.0", 0, 2, 0)]
    [InlineData("v1.4.12", 1, 4, 12)]
    [InlineData("1.2", 1, 2, 0)]
    [InlineData("2.0.1-beta.3", 2, 0, 1)]
    [InlineData(" 3.1.4.9 ", 3, 1, 4)]
    public void A_version_is_read_with_or_without_its_trimmings(string text, int major, int minor, int build) =>
        Assert.Equal(new Version(major, minor, build), Updater.ParseVersion(text));

    [Theory]
    [InlineData("")]
    [InlineData("latest")]
    [InlineData("1")]
    [InlineData("1.x")]
    public void Anything_else_is_not_a_version(string text) => Assert.Null(Updater.ParseVersion(text));

    [Fact]
    public void Releases_come_from_GitHub_unless_a_test_address_is_given()
    {
        Assert.Equal("https://github.com/BMB-Tom/clearpath-desktop/releases/", Updater.SourceFor("")!.ToString());
        Assert.Equal("https://github.com/someone/their-fork/releases/", Updater.SourceFor(" someone/their-fork ")!.ToString());
        Assert.Equal("https://updates.example.com/clearpath/", Updater.SourceFor("https://updates.example.com/clearpath")!.ToString());
        Assert.Equal("http://localhost:8123/", Updater.SourceFor("http://localhost:8123/")!.ToString());
        Assert.Null(Updater.SourceFor("http://updates.example.com/")); // not over plain http
        Assert.Null(Updater.SourceFor("someone/their fork"));
        Assert.Null(Updater.SourceFor("../../etc"));
    }

    [Fact]
    public async Task A_newer_release_is_found_and_an_equal_or_older_one_is_not()
    {
        var package = "the installer"u8.ToArray();
        using (var updater = new Updater("", "0.1.0", "windows-x64", Release("0.2.0", package)))
        {
            var update = await updater.CheckAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(update);
            Assert.Equal("0.2.0", update.Version);
            Assert.Equal("Screenshots and videos on tickets.", update.Notes);
            Assert.Equal(new UpdateFile("ClearPath-x64.msi", Sha(package), package.Length), update.Package);
            Assert.Null(update.Installer);
            Assert.Equal(Tagged, update.DownloadFolder.ToString());
        }
        foreach (var running in new[] { "0.2.0", "0.2.1", "1.0.0" })
        {
            using var updater = new Updater("", running, "windows-x64", Release("0.2.0", package));
            Assert.Null(await updater.CheckAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task No_release_no_files_for_this_computer_or_a_broken_list_all_mean_no_update()
    {
        var package = "x"u8.ToArray();
        using (var none = new Updater("", "0.1.0", "windows-x64", new Releases()))
        {
            Assert.Null(await none.CheckAsync(TestContext.Current.CancellationToken));
        }
        using (var otherSystem = new Updater("", "0.1.0", "mac-arm64", Release("0.2.0", package)))
        {
            Assert.Null(await otherSystem.CheckAsync(TestContext.Current.CancellationToken));
        }
        var broken = new Releases();
        broken.Files[Latest] = "<html>Not the list</html>"u8.ToArray();
        using (var updater = new Updater("", "0.1.0", "windows-x64", broken))
        {
            Assert.Null(await updater.CheckAsync(TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData("..\\\\evil.msi")]
    [InlineData("a/b.msi")]
    [InlineData("..")]
    [InlineData("x..msi")]
    [InlineData("")]
    [InlineData("-rf")]
    public void A_file_name_that_is_not_a_plain_name_is_refused(string name)
    {
        var json = Manifest("0.2.0", "x"u8.ToArray(), packageName: name);
        Assert.Throws<FormatException>(() => Updater.ReadManifest(json, "0.1.0", "windows-x64", _ => new Uri(Tagged)));
    }

    [Fact]
    public void A_list_without_a_checksum_or_a_size_is_refused()
    {
        var good = Manifest("0.2.0", "x"u8.ToArray());
        Assert.NotNull(Updater.ReadManifest(good, "0.1.0", "windows-x64", _ => new Uri(Tagged)));
        Assert.Throws<FormatException>(() => Updater.ReadManifest(good.Replace(Sha("x"u8.ToArray()), "abc"), "0.1.0", "windows-x64", _ => new Uri(Tagged)));
        Assert.Throws<FormatException>(() => Updater.ReadManifest(good.Replace("\"size\": 1", "\"size\": 0"), "0.1.0", "windows-x64", _ => new Uri(Tagged)));
        Assert.Throws<FormatException>(() => Updater.ReadManifest(good.Replace("\"0.2.0\"", "\"soon\""), "0.1.0", "windows-x64", _ => new Uri(Tagged)));
    }

    [Fact]
    public async Task The_files_are_fetched_from_that_versions_release_and_checked()
    {
        var package = RandomNumberGenerator.GetBytes(200_000);
        var installer = "#!/bin/bash\n"u8.ToArray();
        var releases = Release("0.2.0", package, installer, "mac-arm64", "ClearPath-mac-arm64.tar.gz");
        using var updater = new Updater("", "0.1.0", "mac-arm64", releases);
        var update = await updater.CheckAsync(TestContext.Current.CancellationToken);
        var downloaded = await updater.DownloadAsync(update!, Path.Combine(folder, "good"), TestContext.Current.CancellationToken);

        Assert.Equal(package, File.ReadAllBytes(downloaded.PackagePath));
        Assert.Equal(installer, File.ReadAllBytes(downloaded.InstallerPath!));
        Assert.Equal([Latest, Tagged + "ClearPath-mac-arm64.tar.gz", Tagged + "install-clearpath.sh"], releases.Asked);
    }

    [Fact]
    public async Task A_file_that_is_not_the_one_described_is_thrown_away()
    {
        var package = RandomNumberGenerator.GetBytes(50_000);
        foreach (var served in new[] { RandomNumberGenerator.GetBytes(50_000), package[..40_000], [.. package, 1, 2, 3] })
        {
            var releases = Release("0.2.0", package);
            releases.Files[Tagged + "ClearPath-x64.msi"] = served;
            using var updater = new Updater("", "0.1.0", "windows-x64", releases);
            var update = await updater.CheckAsync(TestContext.Current.CancellationToken);
            var target = Path.Combine(folder, $"bad-{served.Length}-{served[0]}");
            await Assert.ThrowsAsync<InvalidDataException>(() => updater.DownloadAsync(update!, target, TestContext.Current.CancellationToken));
            Assert.False(Directory.Exists(target));
        }
    }

    // ---------- The session: finding, announcing, installing ----------

    private AppSession Session(HttpMessageHandler releases, AppConfig? config = null) =>
        new(folder, config ?? new AppConfig { ServerUrl = "https://portal.example.com" }) { UpdateHandler = releases };

    [Fact]
    public async Task The_session_reports_a_newer_version_once_and_offers_it()
    {
        using var session = Session(Release("99.0.0", "x"u8.ToArray()).Tagged99());
        var found = new List<AvailableUpdate>();
        session.UpdateFound += found.Add;
        Assert.Null(session.UpdateOffer);

        await session.CheckForUpdateAsync(TestContext.Current.CancellationToken);
        await session.CheckForUpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("99.0.0", Assert.Single(found).Version);
        var offer = session.UpdateOffer!;
        Assert.Equal("99.0.0", offer.Update.Version);
        Assert.False(offer.CanInstall); // this copy runs from a test folder, not from where ClearPath is installed
        Assert.False(offer.Busy);
        Assert.Null(offer.Status);
    }

    [Fact]
    public void The_notification_comes_once_for_each_version()
    {
        using var session = Session(new Releases());
        var state = Path.Combine(folder, "announced.txt");
        var first = new AvailableUpdate("0.2.0", "", new UpdateFile("a.msi", new string('a', 64), 1), null, new Uri(Tagged));
        Assert.True(session.AnnounceOnce(first, state));
        Assert.False(session.AnnounceOnce(first, state));
        Assert.True(session.AnnounceOnce(first with { Version = "0.3.0" }, state));
        Assert.False(session.AnnounceOnce(first with { Version = "0.3.0" }, state));
    }

    [Fact]
    public async Task Installing_downloads_the_checked_files_hands_them_over_and_tidies_up()
    {
        var package = RandomNumberGenerator.GetBytes(10_000);
        using var session = Session(Release("99.0.0", package).Tagged99());
        await session.CheckForUpdateAsync(TestContext.Current.CancellationToken);

        (string Path, byte[] Content, string ServerUrl)? handed = null;
        session.RunInstaller = (update, serverUrl) =>
        {
            handed = (update.PackagePath, File.ReadAllBytes(update.PackagePath), serverUrl);
            return Task.FromResult<string?>(UpdateText.NotInstalled); // the person said no at the administrator prompt
        };
        var stages = new List<string>();
        var problem = await session.InstallUpdateAsync(new Immediate(stages.Add));

        Assert.Equal(UpdateText.NotInstalled, problem);
        Assert.Equal([UpdateText.Downloading, UpdateText.Installing], stages);
        Assert.Equal(package, handed!.Value.Content);
        Assert.Equal("https://portal.example.com", handed.Value.ServerUrl); // so an update cannot move the app to another portal
        Assert.False(File.Exists(handed.Value.Path));
        Assert.Equal(UpdateText.NotInstalled, session.UpdateOffer!.Status);
        Assert.False(session.UpdateOffer.Busy);
    }

    [Fact]
    public async Task A_download_that_fails_its_check_never_reaches_the_installer()
    {
        var releases = Release("99.0.0", "the real one"u8.ToArray()).Tagged99();
        releases.Files["https://github.com/BMB-Tom/clearpath-desktop/releases/download/v99.0.0/ClearPath-x64.msi"] = "an impostor!!"u8.ToArray();
        using var session = Session(releases);
        await session.CheckForUpdateAsync(TestContext.Current.CancellationToken);
        var ran = false;
        session.RunInstaller = (_, _) =>
        {
            ran = true;
            return Task.FromResult<string?>(null);
        };
        Assert.Equal(UpdateText.Failed, await session.InstallUpdateAsync(new Immediate(_ => { })));
        Assert.False(ran);
    }

    [Fact]
    public async Task Updates_can_be_turned_off_in_the_configuration()
    {
        var releases = Release("99.0.0", "x"u8.ToArray()).Tagged99();
        using var session = Session(releases, new AppConfig { CheckForUpdates = false });
        session.StartUpdateChecks();
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.Empty(releases.Asked);
        Assert.True(new AppConfig().CheckForUpdates);
    }

    private sealed class Immediate(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    // ---------- Handing over to the system's installer ----------

    [Fact]
    public void Only_the_copy_in_the_usual_place_updates_itself()
    {
        Assert.True(UpdateInstall.IsInstalledIn(@"C:\Program Files\ClearPath\", @"C:\Program Files\ClearPath"));
        Assert.False(UpdateInstall.IsInstalledIn(@"C:\Users\someone\AppData\Local\Programs\ClearPath", @"C:\Program Files\ClearPath"));
        Assert.False(UpdateInstall.CanInstallFrom(folder));
    }

    [Fact]
    public void On_Windows_the_installer_package_is_run_with_its_progress_window()
    {
        var update = new DownloadedUpdate(new AvailableUpdate("0.2.0", "", new UpdateFile("ClearPath-x64.msi", new string('a', 64), 1), null, new Uri(Tagged)), @"C:\Temp\ClearPath update\ClearPath-x64.msi", null);
        var start = UpdateInstall.WindowsCommand(update);
        Assert.EndsWith("msiexec.exe", start.FileName);
        Assert.Equal(["/i", @"C:\Temp\ClearPath update\ClearPath-x64.msi", "/passive", "/norestart"], start.ArgumentList);
        Assert.DoesNotContain("/qn", start.ArgumentList); // silent would not start ClearPath again
    }

    [Fact]
    public void On_a_Mac_the_install_script_is_run_as_root_in_a_group_of_its_own()
    {
        var update = new DownloadedUpdate(
            new AvailableUpdate("0.2.0", "", new UpdateFile("ClearPath-mac-arm64.tar.gz", new string('a', 64), 1), new UpdateFile("install-clearpath.sh", new string('b', 64), 1), new Uri(Tagged)),
            "/tmp/ClearPath-update-0.2.0/it's here/ClearPath-mac-arm64.tar.gz", "/tmp/ClearPath-update-0.2.0/it's here/install-clearpath.sh");
        var start = UpdateInstall.MacCommand(update, "https://portal.example.com");
        Assert.Equal("/bin/bash", start.FileName);
        Assert.Equal("-c", start.ArgumentList[0]);
        var command = start.ArgumentList[1];
        Assert.StartsWith("set -m; /usr/bin/osascript -e '", command);
        Assert.EndsWith(" >/dev/null 2>&1 & wait $!", command);
        Assert.Contains("with administrator privileges", command);
        Assert.Contains("--server-url", command);
        Assert.DoesNotContain("--enrollment-key", command); // the installed key is kept
        Assert.DoesNotContain("--no-launch", command); // the script starts ClearPath again

        // The path's apostrophe is quoted for the shell the script runs in, and that again for the shell that starts osascript.
        Assert.Equal("'it'\\''s'", UpdateInstall.ShellQuoted("it's"));
        Assert.Equal("\"say \\\"hi\\\" \\\\ there\"", UpdateInstall.AppleScriptQuoted("say \"hi\" \\ there"));
    }
}
