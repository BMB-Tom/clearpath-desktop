using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ClearPath.Desktop.Core;

/// <summary>One file of a release: its name there, how big it is and its SHA-256, so a download can be checked.</summary>
public sealed record UpdateFile(string Name, string Sha256, long Size);

/// <summary>
/// A newer version that can be installed on this computer.
/// </summary>
/// <param name="Version">The version, as "1.2.3".</param>
/// <param name="Notes">A line or two about what changed. May be empty.</param>
/// <param name="Package">The program: the Windows installer, or the Mac archive.</param>
/// <param name="Installer">The script that installs the package, where one is needed (the Mac).</param>
/// <param name="DownloadFolder">The address the files are fetched from, ending in a slash.</param>
public sealed record AvailableUpdate(string Version, string Notes, UpdateFile Package, UpdateFile? Installer, Uri DownloadFolder);

/// <summary>An update whose files are on this computer and have been checked against the release's list.</summary>
public sealed record DownloadedUpdate(AvailableUpdate Update, string PackagePath, string? InstallerPath);

/// <summary>What the popup needs to offer an update: which one, whether it can be installed from here, and how.</summary>
/// <param name="Busy">It is being downloaded or installed right now.</param>
/// <param name="Status">The stage it is at, or why the last try did not work. Null before the first try.</param>
/// <param name="Install">Downloads and installs it, reporting each stage. Returns null when the installer has taken over (the app is about to be closed and started again), or what to tell the person when it did not work.</param>
public sealed record UpdateOffer(AvailableUpdate Update, bool CanInstall, bool Busy, string? Status, Func<IProgress<string>, Task<string?>> Install);

/// <summary>The words for updates, the same in both editions.</summary>
public static class UpdateText
{
    public const string Heading = "Update available";
    public const string InstallLabel = "Update now";
    public const string Downloading = "Downloading the update...";
    public const string Installing = "Installing. ClearPath will close and open again.";
    public const string Failed = "The update could not be installed. Try again later, or contact your IT support.";
    public const string NotInstalled = "The update was not installed.";
    /// <summary>Shown instead of the button where this copy cannot update itself (it is not in the usual place).</summary>
    public const string AskSupport = "Your IT support can install it.";

    public static string Ready(string version) => $"Version {version} is ready to install.";
    public static string TrayLabel(string version) => $"Update to {version}";
    public static string NotificationTitle(AppConfig config) => $"{config.AppName} update";
    public static string Notification(string version) => $"Version {version} is available. Open ClearPath to install it.";
}

/// <summary>
/// Finds out whether a newer ClearPath has been released, and fetches it.
///
/// Releases are on GitHub. Each carries a small list, clearpath-update.json, naming the version and, for each kind of
/// computer, the files with their sizes and SHA-256. The list of the newest release is read from
/// <c>releases/latest/download/</c> (an ordinary download, so GitHub's limit on API calls does not come into it) and
/// the files from that version's own release, so a release published in the middle of a download cannot mix two
/// versions. Nothing about this computer or its company is sent: these are plain downloads.
/// </summary>
public sealed partial class Updater : IDisposable
{
    /// <summary>The public repository the desktop app is released from.</summary>
    public const string DefaultRepository = "BMB-Tom/clearpath-desktop";
    public const string ManifestName = "clearpath-update.json";

    private const int LargestManifest = 64 * 1024;
    private const long LargestFile = 600L * 1024 * 1024;

    private readonly HttpClient http;
    private readonly Uri? source;
    private readonly string currentVersion;
    private readonly string system;

    /// <param name="repository">"owner/name" on GitHub. For testing it may be a whole address instead, which is used as the folder holding the list and the files.</param>
    /// <param name="currentVersion">The version that is running.</param>
    /// <param name="system">Which files to take: see <see cref="SystemKey"/>.</param>
    public Updater(string repository, string currentVersion, string? system = null, HttpMessageHandler? handler = null)
    {
        this.currentVersion = currentVersion;
        this.system = system ?? SystemKey;
        source = SourceFor(repository);
        http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        http.Timeout = Timeout.InfiniteTimeSpan; // each request sets its own limit
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ClearPath", ParseVersion(currentVersion)?.ToString() ?? "0.0.0"));
    }

    /// <summary>The name this computer's files go by in a release's list.</summary>
    public static string SystemKey => OperatingSystem.IsMacOS()
        ? RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "mac-arm64" : "mac-x64"
        : "windows-x64";

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9._-]{1,100}$")]
    private static partial Regex RepositoryPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._-]{0,120}$")]
    private static partial Regex FileNamePattern();

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Pattern();

    /// <summary>Where a repository's (or a test address's) newest list is. Null when the setting is not usable.</summary>
    internal static Uri? SourceFor(string repository)
    {
        var value = repository.Trim();
        if (value.Length == 0) value = DefaultRepository;
        if (RepositoryPattern().IsMatch(value)) return new Uri($"https://github.com/{value}/releases/");
        // A whole address: only for testing. It must be https, or this computer itself.
        if (Uri.TryCreate(value.TrimEnd('/') + "/", UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || (address.Scheme == Uri.UriSchemeHttp && address.IsLoopback))) return address;
        return null;
    }

    private bool IsGitHub => source is { Host: "github.com" };

    private Uri ManifestAddress => IsGitHub ? new Uri(source!, $"latest/download/{ManifestName}") : new Uri(source!, ManifestName);

    private Uri FolderFor(string version) => IsGitHub ? new Uri(source!, $"download/v{version}/") : source!;

    /// <summary>"1.2.3", "v1.2.3" or "1.2.3-beta" as a version; null for anything else.</summary>
    public static Version? ParseVersion(string? text)
    {
        var value = (text ?? "").Trim().TrimStart('v', 'V');
        var end = value.IndexOfAny(['-', '+']);
        if (end >= 0) value = value[..end];
        if (!Version.TryParse(value, out var version)) return null;
        // Missing parts count as zero, so 1.2 and 1.2.0 are the same version.
        return new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    /// <summary>Reads a release's list. Returns the update for this kind of computer, or null when the list offers nothing newer.</summary>
    /// <exception cref="FormatException">The list is not what it should be.</exception>
    public static AvailableUpdate? ReadManifest(string json, string currentVersion, string system, Func<string, Uri> folderFor)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var versionText = Text(root, "version");
        var version = ParseVersion(versionText) ?? throw new FormatException("The release list has no usable version.");
        if (ParseVersion(currentVersion) is not { } current || version <= current) return null;
        if (!root.TryGetProperty("systems", out var systems) || systems.ValueKind != JsonValueKind.Object) throw new FormatException("The release list names no files.");
        if (!systems.TryGetProperty(system, out var mine) || mine.ValueKind != JsonValueKind.Object) return null; // nothing for this kind of computer
        var package = File(mine, "package") ?? throw new FormatException("The release list has no package for this computer.");
        var notes = Text(root, "notes");
        if (notes.Length > 400) notes = notes[..400];
        return new AvailableUpdate(version.ToString(3), notes, package, File(mine, "installer"), folderFor(version.ToString(3)));
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()!.Trim() : "";

    private static UpdateFile? File(JsonElement system, string name)
    {
        if (!system.TryGetProperty(name, out var file) || file.ValueKind != JsonValueKind.Object) return null;
        var fileName = Text(file, "name");
        var hash = Text(file, "sha256");
        var size = file.TryGetProperty("size", out var value) && value.TryGetInt64(out var number) ? number : 0;
        // The name is used as a file name here and in an address: nothing but a plain name is accepted.
        if (!FileNamePattern().IsMatch(fileName) || fileName.Contains("..", StringComparison.Ordinal)) throw new FormatException("The release list has a file name that cannot be used.");
        if (!Sha256Pattern().IsMatch(hash)) throw new FormatException("The release list has no checksum for a file.");
        if (size <= 0 || size > LargestFile) throw new FormatException("The release list has a file of an unusable size.");
        return new UpdateFile(fileName, hash.ToLowerInvariant(), size);
    }

    /// <summary>Asks whether there is a newer version. Null when there is not, or when it could not be found out (which is logged, not shown).</summary>
    public async Task<AvailableUpdate?> CheckAsync(CancellationToken cancellation = default)
    {
        if (source is null) return null;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(TimeSpan.FromSeconds(30));
            using var response = await http.GetAsync(ManifestAddress, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // nothing has been released yet
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength > LargestManifest) throw new FormatException("The release list is too large.");
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            var buffer = new byte[LargestManifest + 1];
            var length = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, limit.Token);
            if (length > LargestManifest) throw new FormatException("The release list is too large.");
            return ReadManifest(System.Text.Encoding.UTF8.GetString(buffer, 0, length), currentVersion, system, FolderFor);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or FormatException or JsonException or IOException)
        {
            if (cancellation.IsCancellationRequested) throw;
            Log.Error("Could not check for a newer version", exception);
            return null;
        }
    }

    /// <summary>
    /// Fetches an update's files into a new folder of their own and checks each against the size and SHA-256 the
    /// release's list gave. A file that does not match is deleted and the download fails.
    /// </summary>
    /// <exception cref="InvalidDataException">A file is not the one the list described.</exception>
    public async Task<DownloadedUpdate> DownloadAsync(AvailableUpdate update, string? folder = null, CancellationToken cancellation = default)
    {
        folder ??= Path.Combine(Path.GetTempPath(), $"ClearPath-update-{update.Version}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        try
        {
            var package = await FetchAsync(update, update.Package, folder, cancellation);
            var installer = update.Installer is null ? null : await FetchAsync(update, update.Installer, folder, cancellation);
            return new DownloadedUpdate(update, package, installer);
        }
        catch
        {
            Discard(folder);
            throw;
        }
    }

    private async Task<string> FetchAsync(AvailableUpdate update, UpdateFile file, string folder, CancellationToken cancellation)
    {
        var path = Path.Combine(folder, file.Name);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        limit.CancelAfter(TimeSpan.FromMinutes(20));
        using var response = await http.GetAsync(new Uri(update.DownloadFolder, file.Name), HttpCompletionOption.ResponseHeadersRead, limit.Token);
        response.EnsureSuccessStatusCode();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long total = 0;
        await using (var input = await response.Content.ReadAsStreamAsync(limit.Token))
        await using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[81920];
            int read;
            while ((read = await input.ReadAsync(buffer, limit.Token)) > 0)
            {
                total += read;
                if (total > file.Size) throw new InvalidDataException($"{file.Name} is larger than the release says.");
                hash.AppendData(buffer, 0, read);
                await output.WriteAsync(buffer.AsMemory(0, read), limit.Token);
            }
        }
        var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        if (total != file.Size || actual != file.Sha256) throw new InvalidDataException($"{file.Name} is not the file the release describes.");
        return path;
    }

    /// <summary>Removes a download's folder. Never throws.</summary>
    public static void Discard(string? folder)
    {
        try
        {
            if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("Could not remove a downloaded update", exception);
        }
    }

    public void Dispose() => http.Dispose();
}

/// <summary>
/// Hands a downloaded update to the system's installer. ClearPath is installed for every user of the computer, so
/// installing asks for an administrator: Windows shows its own prompt, macOS its password window. Someone who is not
/// an administrator cannot go further; their computers are updated by IT support as before.
/// </summary>
public static class UpdateInstall
{
    /// <summary>Where the install scripts put ClearPath. A copy running from anywhere else (a test copy) does not update itself, or a second copy would be installed beside it.</summary>
    public static string StandardFolder => OperatingSystem.IsMacOS()
        ? "/Applications/ClearPath.app/Contents/MacOS"
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ClearPath");

    public static bool IsInstalledIn(string applicationFolder, string standardFolder) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(applicationFolder)), Path.TrimEndingDirectorySeparator(Path.GetFullPath(standardFolder)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    /// <summary>Whether the copy running from this folder can install an update over itself.</summary>
    public static bool CanInstallFrom(string applicationFolder) => (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()) && IsInstalledIn(applicationFolder, StandardFolder);

    /// <summary>
    /// Windows: the installer package, with its progress window but no questions. Windows asks for an administrator
    /// itself. The installer closes the running ClearPath and starts the new one for the person at the desktop.
    /// </summary>
    public static ProcessStartInfo WindowsCommand(DownloadedUpdate update)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe")) { UseShellExecute = false };
        start.ArgumentList.Add("/i");
        start.ArgumentList.Add(update.PackagePath);
        start.ArgumentList.Add("/passive");
        start.ArgumentList.Add("/norestart");
        return start;
    }

    /// <summary>A shell single-quoted string.</summary>
    internal static string ShellQuoted(string value) => "'" + value.Replace("'", "'\\''") + "'";

    /// <summary>A string inside an AppleScript text.</summary>
    public static string AppleScriptQuoted(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    /// <summary>
    /// macOS: the install script as root, through the system's own password window. The script keeps the installed
    /// key, replaces the app and starts it again for the person at the desktop.
    ///
    /// The script stops the running ClearPath, and macOS then ends everything in that program's process group. So
    /// the installer is started in a group of its own ("set -m"), and only the shell that waits for it stays in ours.
    /// </summary>
    public static ProcessStartInfo MacCommand(DownloadedUpdate update, string serverUrl)
    {
        var install = $"/bin/bash {ShellQuoted(update.InstallerPath ?? "")} --source {ShellQuoted(update.PackagePath)}";
        if (serverUrl.Trim().Length > 0) install += $" --server-url {ShellQuoted(serverUrl.Trim())}";
        var script = $"do shell script {AppleScriptQuoted(install)} with administrator privileges";
        var start = new ProcessStartInfo("/bin/bash") { UseShellExecute = false };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add($"set -m; /usr/bin/osascript -e {ShellQuoted(script)} >/dev/null 2>&1 & wait $!");
        return start;
    }

    /// <summary>
    /// Starts the installer and waits for it. Returns null when it finished well, which the app does not usually live
    /// to see because the installer closes it; otherwise what to tell the person.
    /// </summary>
    public static async Task<string?> RunAsync(DownloadedUpdate update, string serverUrl, CancellationToken cancellation = default)
    {
        try
        {
            using var process = Process.Start(OperatingSystem.IsMacOS() ? MacCommand(update, serverUrl) : WindowsCommand(update));
            if (process is null) return UpdateText.Failed;
            await process.WaitForExitAsync(cancellation);
            Log.Info($"The installer for version {update.Update.Version} ended with {process.ExitCode}.");
            // Windows: 0 done, 3010 done and wants a restart, 1602 the person said no. macOS: osascript gives 1 when the password window is cancelled.
            return process.ExitCode is 0 or 3010 ? null : UpdateText.NotInstalled;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            Log.Error("The update's installer could not be started", exception);
            return UpdateText.Failed;
        }
    }
}
