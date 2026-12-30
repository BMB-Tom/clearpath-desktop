using System.Net;
using System.Text.Json;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>
/// The app tells the portal regularly that it is running, and how the computer's N-able agent is doing. It does so in
/// the background, so it must never ask anyone anything, never enroll with a key on its own, and never fail loudly.
/// </summary>
public sealed class CheckInTests : IDisposable
{
    private const string Server = "https://clearpath.example.com";
    private const string EnrolReply = """{ "deviceToken": "token-new", "company": { "name": "Northwind Dental" } }""";
    private const string Refusal = """{ "error": "This computer was not recognized.", "code": "agent_not_recognized" }""";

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
        AppVersion: "0.3.3");

    private static readonly NableAgentInfo Agent = new(AgentStatus.Normal, "9001", "rmm.example.com", "250");

    private readonly TempFolder folder = new();
    private readonly DeviceTokenStore tokens;

    public CheckInTests() => tokens = new DeviceTokenStore(folder.File("device.dat"));

    public void Dispose() => folder.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ClearPathClient Client(FakePortal portal, NableAgentInfo? agent = null, string enrollmentKey = "") =>
        new(new AppConfig { ServerUrl = Server, EnrollmentKey = enrollmentKey }, tokens, portal, () => Computer, agent is null ? null : () => agent);

    private static HttpResponseMessage Portal(SentRequest request) => new Uri(request.Url).AbsolutePath switch
    {
        "/api/agent/enroll" => FakePortal.Reply(HttpStatusCode.Created, EnrolReply),
        "/api/agent/checkin" => FakePortal.Reply(HttpStatusCode.OK, "{}"),
        _ => FakePortal.Reply(HttpStatusCode.NotFound, "{}"),
    };

    [Fact]
    public async Task An_enrolled_computer_says_it_is_here_and_how_its_agent_is()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(Portal);
        using var client = Client(portal);

        Assert.True(await client.CheckInAsync(AgentStatus.Failed, Cancel));

        var sent = Assert.Single(portal.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal($"{Server}/api/agent/checkin", sent.Url);
        Assert.Equal("token-new", sent.DeviceToken);
        Assert.Equal("stopped", sent.Json.GetProperty("nableAgent").GetString());
        Assert.Equal("0.3.3", sent.Json.GetProperty("appVersion").GetString());
        Assert.Equal("Windows 11 Pro 25H2 (build 26200)", sent.Json.GetProperty("osVersion").GetString());
        // The Functions host hands on a body without a declared length as an empty one.
        Assert.True(sent.DeclaredLength > 0);
        // Nothing else of the computer goes with it: not its name, its user or its addresses.
        Assert.Equal(["appVersion", "nableAgent", "osVersion"], sent.Json.EnumerateObject().Select(property => property.Name).Order());
    }

    [Theory]
    [InlineData(AgentStatus.Normal, "running")]
    [InlineData(AgentStatus.Failed, "stopped")]
    [InlineData(AgentStatus.Unknown, "none")]
    public void The_agents_state_is_said_in_the_portals_words(AgentStatus status, string word)
    {
        Assert.Equal(word, ClearPathClient.AgentState(status));
        Assert.Null(ClearPathClient.AgentState(null));
    }

    [Fact]
    public async Task Where_the_agent_is_not_watched_nothing_is_said_of_it()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(Portal);
        using var client = Client(portal);

        Assert.True(await client.CheckInAsync(null, Cancel));

        Assert.False(Assert.Single(portal.Requests).Json.TryGetProperty("nableAgent", out _));
    }

    [Fact]
    public async Task A_check_in_never_enrolls_a_computer_with_its_key()
    {
        // This user has not enrolled: that happens when they first use ClearPath, not behind their back.
        var portal = new FakePortal(Portal);
        using var client = Client(portal, enrollmentKey: "cp_key");

        Assert.False(await client.CheckInAsync(AgentStatus.Normal, Cancel));

        Assert.Empty(portal.Requests);
        Assert.Null(tokens.Read(Server));
    }

    [Fact]
    public async Task A_computer_known_by_its_agent_is_enrolled_by_the_check_in_when_the_start_could_not()
    {
        // The portal was away when the app started (a laptop opened off the network): the next check-in gets it in.
        var portal = new FakePortal(Portal);
        using var client = Client(portal, Agent);

        Assert.True(await client.CheckInAsync(AgentStatus.Normal, Cancel));

        Assert.Equal(["POST /api/agent/enroll", "POST /api/agent/checkin"], portal.Calls);
        Assert.Equal("token-new", portal.Requests[1].DeviceToken);
    }

    [Fact]
    public async Task A_computer_the_portal_refuses_is_asked_about_once_and_then_left_alone()
    {
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.Forbidden, Refusal));
        using var client = Client(portal, Agent);

        Assert.False(await client.CheckInAsync(AgentStatus.Normal, Cancel));
        Assert.False(await client.CheckInAsync(AgentStatus.Normal, Cancel));

        Assert.Equal(["POST /api/agent/enroll"], portal.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)] // a portal from before check-ins
    [InlineData(HttpStatusCode.Unauthorized)] // staff disconnected this computer
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task A_portal_that_says_no_is_not_argued_with(HttpStatusCode answer)
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(_ => FakePortal.Reply(answer, """{ "error": "No.", "code": "no" }"""));
        using var client = Client(portal, Agent);

        Assert.False(await client.CheckInAsync(AgentStatus.Normal, Cancel));

        // One request: no second try, and no enrolling again over the head of whoever cut the computer off.
        Assert.Equal(["POST /api/agent/checkin"], portal.Calls);
        Assert.Equal("token-new", tokens.Read(Server));
    }

    [Fact]
    public async Task A_portal_that_cannot_be_reached_is_tried_again_at_the_next_check_in()
    {
        tokens.Write(Server, "token-new");
        var away = true;
        var portal = new FakePortal(request => away ? throw new HttpRequestException("no route") : Portal(request));
        using var client = Client(portal);

        Assert.False(await client.CheckInAsync(AgentStatus.Normal, Cancel));
        away = false;
        Assert.True(await client.CheckInAsync(AgentStatus.Normal, Cancel));
    }

    [Fact]
    public async Task A_computer_with_no_portal_address_has_nothing_to_check_in_with()
    {
        var portal = new FakePortal(Portal);
        using var client = new ClearPathClient(new AppConfig { ServerUrl = "" }, tokens, portal, () => Computer);

        Assert.False(await client.CheckInAsync(AgentStatus.Normal, Cancel));
        Assert.Empty(portal.Requests);
    }

    // ---------- The session's timer ----------

    private AppSession Session(FakePortal portal, AppConfig? config = null)
    {
        config ??= new AppConfig { MonitorNableAgent = true };
        config.ServerUrl = Server;
        return new AppSession(folder.Path, config, new ClearPathClient(config, tokens, portal, () => Computer));
    }

    private static async Task<IReadOnlyList<SentRequest>> Until(FakePortal portal, int count)
    {
        for (var waited = 0; portal.Requests.Count < count && waited < 5000; waited += 20) await Task.Delay(20, Cancel);
        return portal.Requests;
    }

    private static string? AgentOf(SentRequest request) =>
        request.Json.TryGetProperty("nableAgent", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    [Fact]
    public async Task The_app_checks_in_soon_after_it_starts_and_again_when_the_agent_changes()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(Portal);
        using var session = Session(portal);
        // The agent is read before the first check-in goes out: that one carries it, and is not followed by a second.
        session.SetStatus(AgentStatus.Normal);
        session.CheckInTimes = (TimeSpan.FromMilliseconds(30), TimeSpan.FromMinutes(10));
        session.StartCheckIns();

        Assert.Equal("running", AgentOf(Assert.Single(await Until(portal, 1))));
        await Task.Delay(150, Cancel);
        Assert.Single(portal.Requests);

        // The agent stops: the portal hears of it now, not in half an hour.
        Assert.True(session.SetStatus(AgentStatus.Failed));
        var sent = await Until(portal, 2);
        Assert.Equal(2, sent.Count);
        Assert.Equal("stopped", AgentOf(sent[1]));

        // Read again unchanged: nothing more to say.
        Assert.False(session.SetStatus(AgentStatus.Failed));
        await Task.Delay(150, Cancel);
        Assert.Equal(2, portal.Requests.Count);
    }

    [Fact]
    public async Task The_app_goes_on_checking_in_at_its_interval()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(Portal);
        using var session = Session(portal);
        session.CheckInTimes = (TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(40));
        session.StartCheckIns();

        Assert.True((await Until(portal, 3)).Count >= 3);
    }

    [Fact]
    public async Task An_app_told_not_to_watch_the_agent_still_checks_in_and_says_nothing_of_it()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(Portal);
        using var session = Session(portal, new AppConfig { MonitorNableAgent = false });

        Assert.True(await session.CheckInAsync(Cancel));

        Assert.Null(AgentOf(Assert.Single(portal.Requests)));
    }

    [Fact]
    public async Task Closing_the_app_stops_the_check_ins()
    {
        tokens.Write(Server, "token-new");
        var portal = new FakePortal(Portal);
        var session = Session(portal);
        session.CheckInTimes = (TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(30));
        session.StartCheckIns();
        await Until(portal, 1);

        session.Dispose();
        await Task.Delay(100, Cancel);
        var count = portal.Requests.Count;
        await Task.Delay(150, Cancel);

        Assert.Equal(count, portal.Requests.Count);
    }

    [Fact]
    public void The_real_waits_are_gentle_on_the_portal()
    {
        Assert.True(AppSession.CheckInInterval >= TimeSpan.FromMinutes(15));
        Assert.True(AppSession.FirstCheckIn >= TimeSpan.FromSeconds(20));
    }
}
