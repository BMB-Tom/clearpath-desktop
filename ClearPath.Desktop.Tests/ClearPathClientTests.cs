using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

internal static class TestSetup
{
    /// <summary>Runs once when the test assembly loads: nothing here may write to the real ClearPath log.</summary>
    [ModuleInitializer]
    internal static void QuietLog() => Log.Enabled = false;
}

/// <summary>What the client sent, captured before the request is disposed.</summary>
public sealed record SentRequest(HttpMethod Method, string Url, string? DeviceToken, string Body, long? DeclaredLength)
{
    public JsonElement Json => JsonDocument.Parse(Body).RootElement;
}

/// <summary>Stands in for the portal: records every request and answers from a function. Nothing reaches the network.</summary>
public sealed class FakePortal(Func<SentRequest, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private readonly List<SentRequest> requests = [];

    public FakePortal(Func<SentRequest, HttpResponseMessage> respond) : this(request => Task.FromResult(respond(request)))
    {
    }

    public IReadOnlyList<SentRequest> Requests
    {
        get { lock (requests) return [.. requests]; }
    }

    public IEnumerable<string> Calls => Requests.Select(request => $"{request.Method} {new Uri(request.Url).AbsolutePath}");

    public static HttpResponseMessage Reply(HttpStatusCode status, string json, string contentType = "application/json") =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, contentType) };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Taken before the body is read: reading buffers it, which would make any content report a length.
        var declaredLength = request.Content?.Headers.ContentLength;
        var sent = new SentRequest(
            request.Method,
            request.RequestUri!.AbsoluteUri,
            request.Headers.TryGetValues("x-clearpath-device", out var values) ? string.Join(",", values) : null,
            request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken),
            declaredLength);
        lock (requests) requests.Add(sent);
        return await respond(sent);
    }
}

public sealed class ClearPathClientTests : IDisposable
{
    private const string Server = "https://clearpath.example.com";
    private const string EnrolReply = """{ "deviceToken": "token-new", "company": { "name": "Northwind Dental" } }""";
    private const string ConfigReply = """{ "company": { "name": "Northwind Dental" }, "portalUrl": "https://portal.example.com" }""";
    private const string TicketReply = """{ "submissionId": "sub-1", "ticketId": 4821, "status": "Queued", "message": "Your request is in the queue." }""";

    private static readonly SystemInfo Computer = new(
        ComputerName: "FRONT-01",
        IPv4Addresses: ["10.0.0.5"],
        IPv6Addresses: [],
        LogonServer: "DC01",
        UserName: @"ACME\marcus",
        UserDisplayName: "Marcus Oyelaran",
        UserEmail: "marcus@example.com",
        OsVersion: "Windows 11 Pro 25H2 (build 26200)",
        MachineId: "machine-guid-1",
        AppVersion: "0.1.0");

    private static readonly TicketRequest Ticket = new(
        Summary: "Printer will not print",
        Description: "Front desk printer shows offline.",
        Urgency: "normal",
        UsersAffected: null,
        Phone: "555-0100",
        ContactName: "Marcus Oyelaran",
        ContactEmail: "marcus@example.com",
        Environment: new Dictionary<string, string> { ["Computer name"] = "FRONT-01" },
        Screenshot: new TicketScreenshot("screen.jpg", "image/jpeg", "AAAA"));

    private readonly TempFolder folder = new();
    private readonly DeviceTokenStore tokens;

    public ClearPathClientTests() => tokens = new DeviceTokenStore(folder.File("device.dat"));

    public void Dispose() => folder.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ClearPathClient Client(FakePortal portal, string serverUrl = Server, string enrollmentKey = "cp_key") =>
        new(new AppConfig { ServerUrl = serverUrl, EnrollmentKey = enrollmentKey }, tokens, portal, () => Computer);

    /// <summary>A portal that enrolls any computer and accepts "token-new" only.</summary>
    private static HttpResponseMessage HealthyPortal(SentRequest request) => new Uri(request.Url).AbsolutePath switch
    {
        "/api/agent/enroll" => FakePortal.Reply(HttpStatusCode.Created, EnrolReply),
        _ when request.DeviceToken != "token-new" => FakePortal.Reply(HttpStatusCode.Unauthorized, """{ "error": "Sign-in required.", "code": "unauthorized" }"""),
        "/api/agent/config" => FakePortal.Reply(HttpStatusCode.OK, ConfigReply),
        "/api/agent/tickets" => FakePortal.Reply(HttpStatusCode.Created, TicketReply),
        _ => FakePortal.Reply(HttpStatusCode.NotFound, """{ "error": "Not found.", "code": "not_found" }"""),
    };

    [Fact]
    public async Task The_first_call_enrols_this_computer_and_then_sends_its_token()
    {
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal);

        var info = await client.GetPortalInfoAsync(Cancel);

        Assert.Equal(new PortalInfo("Northwind Dental", "https://portal.example.com"), info);
        Assert.Equal(["POST /api/agent/enroll", "GET /api/agent/config"], portal.Calls);

        var enroll = portal.Requests[0];
        Assert.Equal("https://clearpath.example.com/api/agent/enroll", enroll.Url);
        Assert.Null(enroll.DeviceToken);
        Assert.Equal("cp_key", enroll.Json.GetProperty("enrollmentKey").GetString());
        Assert.Equal("machine-guid-1", enroll.Json.GetProperty("machineId").GetString());
        Assert.Equal("FRONT-01", enroll.Json.GetProperty("computerName").GetString());
        Assert.Equal(@"ACME\marcus", enroll.Json.GetProperty("windowsUser").GetString());
        Assert.Equal("Windows 11 Pro 25H2 (build 26200)", enroll.Json.GetProperty("osVersion").GetString());
        Assert.Equal("0.1.0", enroll.Json.GetProperty("appVersion").GetString());

        Assert.Equal("token-new", portal.Requests[1].DeviceToken);
        Assert.Equal("token-new", tokens.Read(Server));
    }

    [Fact]
    public async Task Request_bodies_are_sent_with_their_length()
    {
        // A body streamed in chunks reaches the portal empty when it runs on the Azure Functions host.
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal);

        await client.SubmitTicketAsync(Ticket, Cancel);

        Assert.Equal(["POST /api/agent/enroll", "POST /api/agent/tickets"], portal.Calls);
        Assert.All(portal.Requests, request => Assert.Equal(Encoding.UTF8.GetByteCount(request.Body), request.DeclaredLength));
    }

    [Fact]
    public async Task Later_calls_reuse_the_token_without_enrolling_again()
    {
        var portal = new FakePortal(HealthyPortal);
        using (var first = Client(portal)) await first.GetPortalInfoAsync(Cancel);
        using var afterRestart = Client(portal);

        await afterRestart.GetPortalInfoAsync(Cancel);
        await afterRestart.SubmitTicketAsync(Ticket, Cancel);

        Assert.Equal(["POST /api/agent/enroll", "GET /api/agent/config", "GET /api/agent/config", "POST /api/agent/tickets"], portal.Calls);
        Assert.All(portal.Requests.Skip(1), request => Assert.Equal("token-new", request.DeviceToken));
    }

    [Fact]
    public async Task Two_calls_at_once_enroll_only_once()
    {
        var enrolling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var portal = new FakePortal(async request =>
        {
            if (request.Url.EndsWith("/agent/enroll")) await enrolling.Task;
            return HealthyPortal(request);
        });
        using var client = Client(portal);

        var first = client.GetPortalInfoAsync(Cancel);
        var second = client.SubmitTicketAsync(Ticket, Cancel);
        enrolling.SetResult();
        await Task.WhenAll(first, second);

        Assert.Single(portal.Calls, call => call == "POST /api/agent/enroll");
        Assert.Equal(3, portal.Requests.Count);
    }

    [Fact]
    public async Task A_ticket_is_sent_as_the_portal_expects_it()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal);

        var result = await client.SubmitTicketAsync(Ticket, Cancel);

        Assert.Equal(new TicketResult("sub-1", 4821, "Queued", "Your request is in the queue."), result);
        var sent = Assert.Single(portal.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal("https://clearpath.example.com/api/agent/tickets", sent.Url);
        Assert.Equal("Printer will not print", sent.Json.GetProperty("summary").GetString());
        Assert.Equal("normal", sent.Json.GetProperty("urgency").GetString());
        Assert.Equal("555-0100", sent.Json.GetProperty("phone").GetString());
        Assert.Equal("marcus@example.com", sent.Json.GetProperty("contactEmail").GetString());
        Assert.False(sent.Json.TryGetProperty("usersAffected", out _)); // not answered, so not sent
        // Detail names are shown to technicians as written; they must not be re-cased on the way out.
        Assert.Equal("FRONT-01", sent.Json.GetProperty("environment").GetProperty("Computer name").GetString());
        Assert.Equal("screen.jpg", sent.Json.GetProperty("screenshot").GetProperty("fileName").GetString());
        Assert.Equal("image/jpeg", sent.Json.GetProperty("screenshot").GetProperty("contentType").GetString());
        Assert.Equal("AAAA", sent.Json.GetProperty("screenshot").GetProperty("base64").GetString());
    }

    [Fact]
    public async Task A_ticket_saved_but_not_yet_in_the_help_desk_has_no_ticket_number()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.Accepted,
            """{ "submissionId": "sub-2", "ticketId": null, "status": "pending", "message": "We have your request." }"""));
        using var client = Client(portal);

        var result = await client.SubmitTicketAsync(Ticket with { Screenshot = null }, Cancel);

        Assert.Null(result.TicketId);
        Assert.Equal("sub-2", result.SubmissionId);
        Assert.False(portal.Requests[0].Json.TryGetProperty("screenshot", out _));
    }

    [Fact]
    public async Task A_rejected_token_is_forgotten_and_the_computer_enrols_again_once()
    {
        tokens.Write(Server, "token-revoked");
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal);

        var result = await client.SubmitTicketAsync(Ticket, Cancel);

        Assert.Equal(4821, result.TicketId);
        Assert.Equal(["POST /api/agent/tickets", "POST /api/agent/enroll", "POST /api/agent/tickets"], portal.Calls);
        Assert.Equal("token-revoked", portal.Requests[0].DeviceToken);
        Assert.Equal("token-new", portal.Requests[2].DeviceToken);
        Assert.Equal(portal.Requests[0].Body, portal.Requests[2].Body); // the retry carries the whole ticket again
        Assert.Equal("token-new", tokens.Read(Server));
    }

    [Fact]
    public async Task A_token_rejected_twice_gives_up_instead_of_looping()
    {
        tokens.Write(Server, "token-revoked");
        var portal = new FakePortal(request => request.Url.EndsWith("/agent/enroll")
            ? FakePortal.Reply(HttpStatusCode.Created, EnrolReply)
            : FakePortal.Reply(HttpStatusCode.Unauthorized, """{ "error": "This computer is not registered.", "code": "unauthorized" }"""));
        using var client = Client(portal);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.SubmitTicketAsync(Ticket, Cancel));

        Assert.Equal("This computer is not registered.", error.Message);
        Assert.Equal(["POST /api/agent/tickets", "POST /api/agent/enroll", "POST /api/agent/tickets"], portal.Calls);
    }

    [Fact]
    public async Task A_token_issued_by_another_server_is_not_sent_to_this_one()
    {
        tokens.Write("https://old-portal.example.com", "token-for-old-portal");
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal);

        await client.GetPortalInfoAsync(Cancel);

        Assert.Equal(["POST /api/agent/enroll", "GET /api/agent/config"], portal.Calls);
        Assert.DoesNotContain(portal.Requests, request => request.DeviceToken == "token-for-old-portal");
    }

    [Fact]
    public async Task Field_problems_from_the_portal_are_passed_on()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.BadRequest,
            """{ "error": "Check the highlighted fields.", "code": "validation_failed", "fields": { "summary": "Enter a short summary.", "contactEmail": "Enter a valid email address." } }"""));
        using var client = Client(portal);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.SubmitTicketAsync(Ticket with { Summary = "" }, Cancel));

        Assert.Equal("Check the highlighted fields.", error.Message);
        Assert.Equal("Enter a short summary.", error.Fields["summary"]);
        Assert.Equal("Enter a valid email address.", error.Fields["contactEmail"]);
        Assert.Single(portal.Requests);
    }

    [Fact]
    public async Task An_enrollment_key_the_portal_no_longer_accepts_is_explained_plainly()
    {
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.Unauthorized,
            """{ "error": "Enrollment key is not valid.", "code": "invalid_enrollment_key" }"""));
        using var client = Client(portal);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.SubmitTicketAsync(Ticket, Cancel));

        Assert.Equal("This computer's ClearPath setup key is no longer valid. Contact your IT support.", error.Message);
        Assert.Empty(error.Fields);
        Assert.Equal(["POST /api/agent/enroll"], portal.Calls); // the ticket itself is never sent without a token
        Assert.Null(tokens.Read(Server));
    }

    [Theory]
    [InlineData("", "cp_key")]
    [InlineData("not a url", "cp_key")]
    [InlineData("http://clearpath.example.com", "cp_key")] // remote, unencrypted
    [InlineData(Server, "")]
    [InlineData(Server, "   ")]
    public async Task A_computer_that_is_not_set_up_makes_no_request_at_all(string serverUrl, string enrollmentKey)
    {
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal, serverUrl, enrollmentKey);

        Assert.False(client.IsConfigured);
        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.SubmitTicketAsync(Ticket, Cancel));

        Assert.Equal("ClearPath is not set up on this computer yet. Contact your IT support.", error.Message);
        Assert.Empty(portal.Requests);
    }

    [Fact]
    public void A_computer_installed_without_a_key_needs_one_until_this_user_has_enrolled()
    {
        using var client = Client(new FakePortal(HealthyPortal), enrollmentKey: "");

        Assert.True(client.NeedsEnrollmentKey);
        Assert.False(client.IsConfigured);

        tokens.Write(Server, "token-new");

        Assert.False(client.NeedsEnrollmentKey);
        Assert.True(client.IsConfigured);
    }

    [Fact]
    public async Task A_typed_key_enrols_the_computer_and_is_kept()
    {
        var portal = new FakePortal(HealthyPortal);
        var config = new AppConfig { ServerUrl = Server };
        using var client = new ClearPathClient(config, tokens, portal, () => Computer);

        var info = await client.EnrollWithKeyAsync("  cp_typed  ", cancellation: Cancel);

        Assert.Equal("Northwind Dental", info.CompanyName);
        Assert.Equal(["POST /api/agent/enroll", "GET /api/agent/config"], portal.Calls);
        Assert.Equal("cp_typed", portal.Requests[0].Json.GetProperty("enrollmentKey").GetString());
        Assert.Equal("cp_typed", config.EnrollmentKey);
        Assert.Equal("token-new", tokens.Read(Server));
        Assert.False(client.NeedsEnrollmentKey);
    }

    [Fact]
    public async Task A_typed_key_replaces_an_earlier_enrollment()
    {
        tokens.Write(Server, "token-old");
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal);

        await client.EnrollWithKeyAsync("cp_other", cancellation: Cancel);

        Assert.Equal("POST /api/agent/enroll", portal.Calls.First());
        Assert.Equal("token-new", tokens.Read(Server));
    }

    [Fact]
    public async Task A_typed_key_the_portal_refuses_changes_nothing()
    {
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.Unauthorized,
            """{ "error": "That enrollment key is not valid.", "code": "invalid_enrollment_key" }"""));
        var config = new AppConfig { ServerUrl = Server };
        using var client = new ClearPathClient(config, tokens, portal, () => Computer);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.EnrollWithKeyAsync("cp_wrong", cancellation: Cancel));

        Assert.Equal("invalid_enrollment_key", error.Code);
        Assert.Equal("", config.EnrollmentKey);
        Assert.Null(tokens.Read(Server));
        Assert.True(client.NeedsEnrollmentKey);
    }

    [Theory]
    [InlineData("", null, "Enter the enrollment key.")]
    [InlineData("cp_key", "clearpath.example.com", "Enter the portal address, starting with https://")]
    public async Task A_typed_key_is_checked_before_anything_is_sent(string key, string? serverUrl, string message)
    {
        var portal = new FakePortal(HealthyPortal);
        var config = new AppConfig();
        using var client = new ClearPathClient(config, tokens, portal, () => Computer);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.EnrollWithKeyAsync(key, serverUrl, Cancel));

        Assert.Equal(message, error.Message);
        Assert.Equal("", config.ServerUrl);
        Assert.Empty(portal.Requests);
    }

    [Fact]
    public void A_server_and_a_key_together_count_as_set_up()
    {
        using var client = Client(new FakePortal(HealthyPortal));

        Assert.True(client.IsConfigured);
    }

    [Theory]
    [InlineData("""{ "error": "relation \"devices\" does not exist", "code": "server_error" }""", "application/json")]
    [InlineData("<html><body>502 Bad Gateway</body></html>", "text/html")]
    public async Task A_portal_fault_is_reported_without_its_internals(string body, string contentType)
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.BadGateway, body, contentType));
        using var client = Client(portal);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.GetPortalInfoAsync(Cancel));

        Assert.Equal("ClearPath is having a problem right now. Try again in a few minutes.", error.Message);
        Assert.Single(portal.Requests); // a server fault is not retried behind the person's back
    }

    [Fact]
    public async Task A_refusal_that_is_not_JSON_still_gives_a_readable_message()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.Forbidden, "Forbidden", "text/plain"));
        using var client = Client(portal);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.GetPortalInfoAsync(Cancel));

        Assert.Equal("ClearPath could not process the request.", error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_portal_that_cannot_be_reached_is_reported_as_a_connection_problem(bool alreadyEnrolled)
    {
        if (alreadyEnrolled) tokens.Write(Server, "token-new");
        var portal = new FakePortal(HttpResponseMessage (_) => throw new HttpRequestException("No such host is known."));
        using var client = Client(portal);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.SubmitTicketAsync(Ticket, Cancel));

        Assert.Equal("ClearPath could not be reached. Check your internet connection and try again.", error.Message);
        Assert.Single(portal.Requests);
        if (alreadyEnrolled) Assert.Equal("token-new", tokens.Read(Server)); // being offline must not cost the enrollment
    }

    [Fact]
    public async Task Cancelling_is_not_dressed_up_as_a_connection_problem()
    {
        tokens.Write(Server, "token-new");
        using var cancelled = new CancellationTokenSource();
        var portal = new FakePortal(HttpResponseMessage (_) =>
        {
            cancelled.Cancel();
            throw new TaskCanceledException();
        });
        using var client = Client(portal);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SubmitTicketAsync(Ticket, cancelled.Token));
    }

    [Fact]
    public async Task An_enrollment_reply_without_a_token_is_refused()
    {
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.OK, """{ "company": { "name": "Northwind Dental" } }"""));
        using var client = Client(portal);

        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.GetPortalInfoAsync(Cancel));

        Assert.Equal("ClearPath did not accept this computer.", error.Message);
        Assert.Single(portal.Requests);
        Assert.Null(tokens.Read(Server));
    }

    [Fact]
    public async Task The_portal_address_falls_back_to_the_server_when_the_reply_leaves_it_out()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.OK, "{}"));
        using var client = Client(portal);

        Assert.Equal(new PortalInfo("", Server), await client.GetPortalInfoAsync(Cancel));
    }

    [Fact]
    public async Task A_local_development_server_is_reached_over_plain_http()
    {
        var portal = new FakePortal(HealthyPortal);
        using var client = Client(portal, "http://localhost:5284/");

        await client.GetPortalInfoAsync(Cancel);

        Assert.Equal(["http://localhost:5284/api/agent/enroll", "http://localhost:5284/api/agent/config"], portal.Requests.Select(request => request.Url));
    }
}
