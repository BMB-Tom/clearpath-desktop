using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClearPath.Desktop.Core;

public sealed record TicketRequest(
    string Summary,
    string Description,
    string Urgency,
    string? UsersAffected,
    string? Phone,
    string ContactName,
    string ContactEmail,
    IReadOnlyDictionary<string, string> Environment,
    TicketScreenshot? Screenshot);

public sealed record TicketScreenshot(string FileName, string ContentType, string Base64);

/// <summary>The portal's answer to a ticket request. TicketId is set once the help desk has accepted it.</summary>
public sealed record TicketResult(string SubmissionId, int? TicketId, string Status, string Message);

public sealed record PortalInfo(string CompanyName, string PortalUrl);

/// <summary>A failure the person can be told about in plain words.</summary>
public sealed class ClearPathException(string message, IReadOnlyDictionary<string, string>? fields = null, string? code = null) : Exception(message)
{
    /// <summary>The portal's own name for what went wrong, such as invalid_enrollment_key. Null for a local failure.</summary>
    public string? Code { get; } = code;

    /// <summary>Per-field messages from the portal's validation, keyed by field name.</summary>
    public IReadOnlyDictionary<string, string> Fields { get; } = fields ?? new Dictionary<string, string>();
}

/// <summary>
/// Talks to the ClearPath portal on behalf of this computer. The first call enrolls the computer and keeps the device
/// token it is given; later calls send that token. A computer enrolls with the configured enrollment key or, when it
/// has none but has an N-able agent, by naming the agent's customer, which the portal checks for itself.
/// </summary>
public sealed class ClearPathClient : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly HttpClient http;
    private readonly AppConfig config;
    private readonly DeviceTokenStore tokens;
    private readonly SemaphoreSlim enrolGate = new(1, 1);
    private readonly Func<SystemInfo> describeComputer;
    private readonly Lazy<NableAgentInfo> agent;
    /// <summary>Set once the portal has said it does not recognize this computer by its agent. Asked again after a restart.</summary>
    private volatile bool agentRefused;

    /// <param name="describeComputer">Supplies the computer's details for enrollment; tests pass a fixed value.</param>
    /// <param name="readAgent">
    /// Supplies what the N-able agent says about itself. Left out, the real agent is read, except where the computer's
    /// details are fixed (a test), which then has no agent.
    /// </param>
    public ClearPathClient(AppConfig config, DeviceTokenStore? tokens = null, HttpMessageHandler? handler = null, Func<SystemInfo>? describeComputer = null,
        Func<NableAgentInfo>? readAgent = null)
    {
        this.config = config;
        this.tokens = tokens ?? new DeviceTokenStore();
        this.describeComputer = describeComputer ?? SystemInfo.Collect;
        agent = new Lazy<NableAgentInfo>(readAgent ?? (describeComputer is null ? NableAgent.Read : () => new NableAgentInfo(AgentStatus.Unknown, "", "")));
        http = handler is null ? new HttpClient() : new HttpClient(handler);
        // The longest any request may take is a video upload; ordinary requests are cut off sooner, each by its own limit.
        http.Timeout = UploadTimeout;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("ClearPath-Desktop");
    }

    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(60);
    /// <summary>A video of tens of megabytes takes a while on a slow connection.</summary>
    private static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(5);

    public bool IsConfigured => config.ApiBaseUri() is not null && !NeedsEnrollmentKey;

    /// <summary>
    /// True when this computer cannot reach the portal until someone types in the company's enrollment key: no key was
    /// installed with the program, this user of the computer has not enrolled before, and the computer cannot be
    /// recognized by its N-able agent (it has none, or the portal has refused it).
    /// </summary>
    public bool NeedsEnrollmentKey => config.EnrollmentKey.Trim().Length == 0 && tokens.Read(config.ServerUrl) is null && !CanEnrollThroughAgent;

    /// <summary>
    /// True when there is no enrollment key but the N-able agent on this computer names its appliance and customer, and
    /// the portal has not refused that. The portal decides: it asks N-central whether such a computer exists for that
    /// customer and which company the customer is. Nothing of N-central's is known to this program but those two numbers.
    /// </summary>
    public bool CanEnrollThroughAgent =>
        config.EnrollmentKey.Trim().Length == 0 && !agentRefused && config.ApiBaseUri() is not null && ReadAgentIdentity() is not null;

    /// <summary>How long the start of the program waits to be recognized before it carries on without an answer.</summary>
    private static readonly TimeSpan AgentEnrollTimeout = TimeSpan.FromSeconds(20);

    /// <summary>
    /// Enrolls through the N-able agent now, if that is this computer's way in and this user has not enrolled yet.
    /// Returns false, changing nothing, when it is not or when the portal refuses or cannot be reached. Run at start,
    /// so a computer the portal refuses is asked for a key straight away instead of at the first ticket.
    /// </summary>
    public async Task<bool> TryEnrollThroughAgentAsync(CancellationToken cancellation = default)
    {
        if (!CanEnrollThroughAgent || tokens.Read(config.ServerUrl) is not null || config.ApiBaseUri() is not { } baseUri) return false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(AgentEnrollTimeout);
            await EnrolAsync(baseUri, limit.Token);
            return true;
        }
        catch (Exception exception) when (exception is ClearPathException or OperationCanceledException)
        {
            return false;
        }
    }

    private AgentIdentity? ReadAgentIdentity()
    {
        var info = agent.Value;
        // An agent that has not registered yet holds -1 for its appliance number: that is no way in. One set up with
        // an activation key holds -1 for its customer: the customer number is then left out, and the portal asks the
        // RMM server whose the appliance is. Nothing but a positive whole number is ever passed on.
        return NableAgent.IsIdNumber(info.ApplianceId)
            ? new AgentIdentity(info.ApplianceId.Trim(), NableAgent.IsIdNumber(info.CustomerId) ? info.CustomerId.Trim() : null)
            : null;
    }

    /// <summary>
    /// Enrolls this computer with a key that was typed in. Nothing is changed unless the portal accepts the key.
    /// </summary>
    public async Task<PortalInfo> EnrollWithKeyAsync(string enrollmentKey, string? serverUrl = null, CancellationToken cancellation = default)
    {
        var previous = (config.EnrollmentKey, config.ServerUrl);
        config.EnrollmentKey = enrollmentKey.Trim();
        if (!string.IsNullOrWhiteSpace(serverUrl)) config.ServerUrl = serverUrl.Trim();
        try
        {
            if (config.EnrollmentKey.Length == 0) throw new ClearPathException("Enter the enrollment key.");
            var baseUri = config.ApiBaseUri() ?? throw new ClearPathException("Enter the portal address, starting with https://");
            await EnrolAsync(baseUri, cancellation, replaceToken: true);
            return await GetPortalInfoAsync(cancellation);
        }
        catch
        {
            (config.EnrollmentKey, config.ServerUrl) = previous;
            throw;
        }
    }

    public async Task<PortalInfo> GetPortalInfoAsync(CancellationToken cancellation = default)
    {
        using var response = await SendAsync(HttpMethod.Get, "agent/config", null, cancellation);
        var body = await response.Content.ReadFromJsonAsync<ConfigResponse>(Json, cancellation);
        return new PortalInfo(body?.Company?.Name ?? "", body?.PortalUrl ?? config.ServerUrl);
    }

    /// <summary>A check-in is small and can wait for the next one: it is given up on sooner than a person's request.</summary>
    private static readonly TimeSpan CheckInTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Tells the portal that ClearPath is running here, in which version, and how the computer's N-able agent is doing
    /// (null where the agent is not watched). It runs in the background, so it never asks anyone anything and never
    /// fails loudly: a computer this user has not enrolled is only enrolled here the way it is at start, through its
    /// agent, and a token the portal no longer takes is left for the next thing the person does. Returns true when the
    /// portal took the check-in.
    /// </summary>
    public async Task<bool> CheckInAsync(AgentStatus? agentStatus, CancellationToken cancellation = default)
    {
        if (config.ApiBaseUri() is not { } baseUri) return false;
        if (tokens.Read(config.ServerUrl) is null) await TryEnrollThroughAgentAsync(cancellation);
        if (tokens.Read(config.ServerUrl) is not { } token) return false;

        var info = describeComputer();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, "agent/checkin"));
        request.Headers.Add("x-clearpath-device", token);
        request.Content = JsonBody(new CheckInRequest(AgentState(agentStatus), info.AppVersion, info.OsVersion));
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
            limit.CancelAfter(CheckInTimeout);
            using var response = await http.SendAsync(request, limit.Token);
            return response.IsSuccessStatusCode;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellation.IsCancellationRequested)
        {
            return false;
        }
    }

    /// <summary>The agent's state in the portal's words. Unknown is a computer without an agent, or one that cannot be read.</summary>
    internal static string? AgentState(AgentStatus? status) => status switch
    {
        AgentStatus.Normal => "running",
        AgentStatus.Failed => "stopped",
        AgentStatus.Unknown => "none",
        _ => null,
    };

    public async Task<TicketResult> SubmitTicketAsync(TicketRequest ticket, CancellationToken cancellation = default)
    {
        using var response = await SendAsync(HttpMethod.Post, "agent/tickets", ticket, cancellation);
        return await response.Content.ReadFromJsonAsync<TicketResult>(Json, cancellation)
            ?? throw new ClearPathException("ClearPath sent an empty reply.");
    }

    /// <summary>
    /// Adds a file (a screenshot or a screen video) to a ticket request this computer has just sent. Returns true when
    /// the help desk's ticket already has it, false when the portal has saved it to follow the ticket.
    /// </summary>
    public async Task<bool> AttachAsync(string submissionId, string fileName, string contentType, byte[] content, CancellationToken cancellation = default)
    {
        var path = $"agent/tickets/{Uri.EscapeDataString(submissionId)}/attachments?fileName={Uri.EscapeDataString(fileName)}";
        using var response = await SendAsync(HttpMethod.Post, path, () => FileBody(content, contentType), UploadTimeout, cancellation);
        var body = await response.Content.ReadFromJsonAsync<AttachResponse>(Json, cancellation);
        return body?.Status == "attached";
    }

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body, CancellationToken cancellation) =>
        SendAsync(method, path, body is null ? null : () => JsonBody(body), RequestTimeout, cancellation);

    /// <summary>Sends a request with the device token, enrolling first if needed and once more if the token was rejected.</summary>
    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Func<HttpContent>? body, TimeSpan timeout, CancellationToken cancellation)
    {
        var baseUri = config.ApiBaseUri() ?? throw new ClearPathException("ClearPath is not set up on this computer yet. Contact your IT support.");
        for (var attempt = 0; ; attempt++)
        {
            var token = tokens.Read(config.ServerUrl) ?? await EnrolAsync(baseUri, cancellation);
            using var request = new HttpRequestMessage(method, new Uri(baseUri, path));
            request.Headers.Add("x-clearpath-device", token);
            if (body is not null) request.Content = body();

            HttpResponseMessage response;
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                limit.CancelAfter(timeout);
                response = await http.SendAsync(request, limit.Token);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellation.IsCancellationRequested)
            {
                Log.Error($"ClearPath request failed: {method} {path}", exception);
                throw new ClearPathException("ClearPath could not be reached. Check your internet connection and try again.");
            }

            if (response.IsSuccessStatusCode) return response;
            if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
            {
                // The token was revoked or replaced (for example after a reinstall): enroll again and retry once.
                response.Dispose();
                tokens.Clear();
                continue;
            }
            using (response) throw await ToExceptionAsync(response, cancellation);
        }
    }

    private async Task<string> EnrolAsync(Uri baseUri, CancellationToken cancellation, bool replaceToken = false)
    {
        await enrolGate.WaitAsync(cancellation);
        try
        {
            if (!replaceToken && tokens.Read(config.ServerUrl) is { } existing) return existing; // another call enrolled while we waited
            var key = config.EnrollmentKey.Trim();
            // Without a key the agent's numbers are sent instead; with one they are left out.
            var identity = key.Length == 0 && !agentRefused ? ReadAgentIdentity() : null;
            if (key.Length == 0 && identity is null)
                throw new ClearPathException(NotSetUp);

            var info = describeComputer();
            var request = new EnrolRequest(key.Length == 0 ? null : key, info.MachineId, info.ComputerName, info.UserName, info.OsVersion, info.AppVersion, identity);
            HttpResponseMessage response;
            try
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
                limit.CancelAfter(RequestTimeout);
                response = await http.PostAsync(new Uri(baseUri, "agent/enroll"), JsonBody(request), limit.Token);
            }
            catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException && !cancellation.IsCancellationRequested)
            {
                Log.Error("ClearPath enrollment request failed", exception);
                throw new ClearPathException("ClearPath could not be reached. Check your internet connection and try again.");
            }
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    var failure = await ToExceptionAsync(response, cancellation);
                    // Refused by its agent: from here on this computer needs a key, and is not asked about again until a restart.
                    if (identity is not null && failure.Code == "agent_not_recognized") agentRefused = true;
                    throw failure;
                }
                var body = await response.Content.ReadFromJsonAsync<EnrolResponse>(Json, cancellation);
                if (string.IsNullOrEmpty(body?.DeviceToken)) throw new ClearPathException("ClearPath did not accept this computer.");
                tokens.Write(config.ServerUrl, body.DeviceToken);
                Log.Info($"Enrolled with ClearPath for {body.Company?.Name}{(identity is null ? "" : " through the N-able agent")}");
                return body.DeviceToken;
            }
        }
        finally
        {
            enrolGate.Release();
        }
    }

    /// <summary>
    /// A JSON body with a known length. A streamed body goes out in chunks with no Content-Length, and the Azure
    /// Functions host hands such a request to the portal with an empty body.
    /// </summary>
    private static ByteArrayContent JsonBody(object value)
    {
        var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(value, value.GetType(), Json));
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return content;
    }

    /// <summary>A file as the request body, with its length declared for the same reason as <see cref="JsonBody"/>.</summary>
    private static ByteArrayContent FileBody(byte[] content, string contentType)
    {
        var body = new ByteArrayContent(content);
        body.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        return body;
    }

    private static async Task<ClearPathException> ToExceptionAsync(HttpResponseMessage response, CancellationToken cancellation)
    {
        ErrorResponse? error = null;
        try
        {
            error = await response.Content.ReadFromJsonAsync<ErrorResponse>(Json, cancellation);
        }
        catch (Exception)
        {
            // Not JSON (a proxy error page, for instance); fall back to a generic message.
        }
        Log.Error($"ClearPath returned {(int)response.StatusCode} {error?.Code}");
        var message = error?.Code switch
        {
            "invalid_enrollment_key" => "This computer's ClearPath setup key is no longer valid. Contact your IT support.",
            "agent_not_recognized" => NotSetUp,
            "validation_failed" => error.Error ?? "Check the highlighted fields.",
            _ when (int)response.StatusCode >= 500 => "ClearPath is having a problem right now. Try again in a few minutes.",
            _ => error?.Error ?? "ClearPath could not process the request.",
        };
        return new ClearPathException(message, error?.Fields, error?.Code);
    }

    public void Dispose()
    {
        http.Dispose();
        enrolGate.Dispose();
    }

    private const string NotSetUp = "ClearPath is not set up on this computer yet. Contact your IT support.";

    private sealed record EnrolRequest(string? EnrollmentKey, string MachineId, string ComputerName, string WindowsUser, string OsVersion, string AppVersion, AgentIdentity? Nable);
    /// <summary>What the N-able agent's own configuration says: its appliance number and, when it holds one, its customer's number.</summary>
    private sealed record AgentIdentity(string ApplianceId, string? CustomerId);
    private sealed record CheckInRequest(string? NableAgent, string AppVersion, string OsVersion);
    private sealed record EnrolResponse(string? DeviceToken, CompanyName? Company);
    private sealed record AttachResponse(string? Status);
    private sealed record ConfigResponse(CompanyName? Company, string? PortalUrl);
    private sealed record CompanyName(string? Name);
    private sealed record ErrorResponse(string? Error, string? Code, Dictionary<string, string>? Fields);
}

/// <summary>
/// Keeps the device token on disk, encrypted so it is useless if the file is copied to another account or computer:
/// with Windows DPAPI for the current user on Windows, and on macOS with a key tied to this Mac and this user, in a
/// file only that user can read.
/// </summary>
public sealed class DeviceTokenStore(string? filePath = null)
{
    private readonly string filePath = filePath ?? Path.Combine(Log.Folder, "device.dat");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("ClearPath.Desktop.DeviceToken.v1");

    /// <summary>Returns the stored token, but only if it was issued by this server.</summary>
    public string? Read(string serverUrl)
    {
        try
        {
            if (!File.Exists(filePath)) return null;
            var json = Encoding.UTF8.GetString(Unprotect(File.ReadAllBytes(filePath)));
            var stored = JsonSerializer.Deserialize<Stored>(json);
            return stored is not null && string.Equals(stored.ServerUrl, Normalize(serverUrl), StringComparison.OrdinalIgnoreCase) ? stored.Token : null;
        }
        catch (Exception exception) when (exception is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        {
            return null; // unreadable: treat as not enrolled, and enroll again
        }
    }

    public void Write(string serverUrl, string token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var json = JsonSerializer.Serialize(new Stored(Normalize(serverUrl), token));
        File.WriteAllBytes(filePath, Protect(Encoding.UTF8.GetBytes(json)));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(filePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public void Clear()
    {
        try
        {
            File.Delete(filePath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Error("Could not remove the stored device token", exception);
        }
    }

    private static byte[] Protect(byte[] data) => OperatingSystem.IsWindows()
        ? ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser)
        : PortableProtection.Protect(data, PortableProtection.ThisComputerAndUser());

    private static byte[] Unprotect(byte[] data) => OperatingSystem.IsWindows()
        ? ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser)
        : PortableProtection.Unprotect(data, PortableProtection.ThisComputerAndUser());

    private static string Normalize(string serverUrl) => serverUrl.Trim().TrimEnd('/');

    private sealed record Stored(string ServerUrl, string Token);
}

/// <summary>
/// Encryption for where there is no DPAPI (macOS). The key is made from this computer's hardware identifier and the
/// signed-in user's name, so the file opens only on the Mac and account it was written on. Like DPAPI's per-user
/// protection, it does not keep the token from other programs running as the same user; the file's permissions keep
/// it from other users.
/// </summary>
internal static class PortableProtection
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private static readonly byte[] Purpose = Encoding.UTF8.GetBytes("ClearPath.Desktop.DeviceToken.v1");

    public static string ThisComputerAndUser()
    {
        var info = SystemInfo.Collect();
        return $"{info.MachineId}|{Environment.UserName}";
    }

    public static byte[] Protect(byte[] data, string binding)
    {
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var tag = new byte[TagSize];
        var cipher = new byte[data.Length];
        using var aes = new AesGcm(Key(binding), TagSize);
        aes.Encrypt(nonce, data, cipher, tag);
        return [.. nonce, .. tag, .. cipher];
    }

    public static byte[] Unprotect(byte[] stored, string binding)
    {
        if (stored.Length < NonceSize + TagSize) throw new CryptographicException("The stored token is not complete.");
        var plain = new byte[stored.Length - NonceSize - TagSize];
        using var aes = new AesGcm(Key(binding), TagSize);
        aes.Decrypt(stored.AsSpan(0, NonceSize), stored.AsSpan(NonceSize + TagSize), stored.AsSpan(NonceSize, TagSize), plain);
        return plain;
    }

    private static byte[] Key(string binding) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, Encoding.UTF8.GetBytes(binding), 32, salt: Purpose, info: Purpose);
}
