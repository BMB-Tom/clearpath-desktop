using System.Net;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>
/// A computer that was installed without an enrollment key but has an N-able agent asks the portal to recognize it by
/// the agent's appliance and customer numbers. The portal decides; this program only reports the two numbers.
/// </summary>
public sealed class AgentEnrollmentTests : IDisposable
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
        AppVersion: "0.3.0");

    private static readonly NableAgentInfo Agent = new(AgentStatus.Normal, "9001", "rmm.example.com", "250");

    private readonly TempFolder folder = new();
    private readonly DeviceTokenStore tokens;

    public AgentEnrollmentTests() => tokens = new DeviceTokenStore(folder.File("device.dat"));

    public void Dispose() => folder.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ClearPathClient Client(FakePortal portal, NableAgentInfo? agent, string enrollmentKey = "", string serverUrl = Server) =>
        new(new AppConfig { ServerUrl = serverUrl, EnrollmentKey = enrollmentKey }, tokens, portal, () => Computer, agent is null ? null : () => agent);

    private static HttpResponseMessage Recognizing(SentRequest request) => new Uri(request.Url).AbsolutePath switch
    {
        "/api/agent/enroll" => FakePortal.Reply(HttpStatusCode.Created, EnrolReply),
        "/api/agent/config" => FakePortal.Reply(HttpStatusCode.OK, """{ "company": { "name": "Northwind Dental" }, "portalUrl": "https://portal.example.com" }"""),
        _ => FakePortal.Reply(HttpStatusCode.NotFound, "{}"),
    };

    [Fact]
    public async Task A_computer_with_an_agent_and_no_key_enrolls_by_the_agents_numbers()
    {
        var portal = new FakePortal(Recognizing);
        using var client = Client(portal, Agent);

        Assert.True(client.CanEnrollThroughAgent);
        Assert.False(client.NeedsEnrollmentKey);
        Assert.True(client.IsConfigured);

        Assert.True(await client.TryEnrollThroughAgentAsync(Cancel));

        var sent = Assert.Single(portal.Requests).Json;
        Assert.False(sent.TryGetProperty("enrollmentKey", out _));
        Assert.Equal("9001", sent.GetProperty("nable").GetProperty("applianceId").GetString());
        Assert.Equal("250", sent.GetProperty("nable").GetProperty("customerId").GetString());
        Assert.Equal("FRONT-01", sent.GetProperty("computerName").GetString());
        Assert.Equal("token-new", tokens.Read(Server));
    }

    [Fact]
    public async Task Without_asking_first_the_first_call_to_the_portal_enrolls_the_same_way()
    {
        var portal = new FakePortal(Recognizing);
        using var client = Client(portal, Agent);

        var info = await client.GetPortalInfoAsync(Cancel);

        Assert.Equal("Northwind Dental", info.CompanyName);
        Assert.Equal(["POST /api/agent/enroll", "GET /api/agent/config"], portal.Calls);
    }

    [Fact]
    public async Task A_computer_the_portal_refuses_needs_a_key_from_then_on_and_is_not_asked_about_again()
    {
        var portal = new FakePortal(_ => FakePortal.Reply(HttpStatusCode.Forbidden, Refusal));
        using var client = Client(portal, Agent);

        Assert.False(await client.TryEnrollThroughAgentAsync(Cancel));

        Assert.False(client.CanEnrollThroughAgent);
        Assert.True(client.NeedsEnrollmentKey);
        Assert.Null(tokens.Read(Server));
        var error = await Assert.ThrowsAsync<ClearPathException>(() => client.GetPortalInfoAsync(Cancel));
        Assert.Equal("ClearPath is not set up on this computer yet. Contact your IT support.", error.Message);
        Assert.Single(portal.Requests);
    }

    [Fact]
    public async Task A_key_typed_after_a_refusal_enrolls_the_computer()
    {
        // Refuses a computer that names its agent, and accepts one that gives a key.
        var portal = new FakePortal(request => request.Body.Contains("\"nable\"")
            ? FakePortal.Reply(HttpStatusCode.Forbidden, Refusal)
            : Recognizing(request));
        using var client = Client(portal, Agent);
        await client.TryEnrollThroughAgentAsync(Cancel);

        await client.EnrollWithKeyAsync("cp_typed", cancellation: Cancel);

        Assert.False(portal.Requests[1].Json.TryGetProperty("nable", out _));
        Assert.False(client.NeedsEnrollmentKey);
        Assert.Equal("token-new", tokens.Read(Server));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{ "error": "This computer could not be checked right now. Try again later.", "code": "agent_check_unavailable" }""")]
    [InlineData(HttpStatusCode.TooManyRequests, """{ "error": "Too many attempts. Try again later.", "code": "too_many_attempts" }""")]
    [InlineData(HttpStatusCode.BadGateway, "<html>502</html>")]
    public async Task A_portal_that_cannot_check_right_now_is_not_a_refusal(HttpStatusCode status, string body)
    {
        var portal = new FakePortal(_ => FakePortal.Reply(status, body));
        using var client = Client(portal, Agent);

        Assert.False(await client.TryEnrollThroughAgentAsync(Cancel));

        Assert.True(client.CanEnrollThroughAgent);
        Assert.False(client.NeedsEnrollmentKey);
    }

    [Fact]
    public async Task An_enrollment_key_is_used_when_there_is_one_and_the_agent_is_left_out()
    {
        var portal = new FakePortal(Recognizing);
        using var client = Client(portal, Agent, enrollmentKey: "cp_key");

        Assert.False(client.CanEnrollThroughAgent);
        Assert.False(await client.TryEnrollThroughAgentAsync(Cancel));
        Assert.Empty(portal.Requests);

        await client.GetPortalInfoAsync(Cancel);

        var sent = portal.Requests[0].Json;
        Assert.Equal("cp_key", sent.GetProperty("enrollmentKey").GetString());
        Assert.False(sent.TryGetProperty("nable", out _));
    }

    [Fact]
    public async Task A_user_who_has_already_enrolled_is_not_enrolled_again_at_start()
    {
        tokens.Write(Server, "token-old");
        var portal = new FakePortal(Recognizing);
        using var client = Client(portal, Agent);

        Assert.False(await client.TryEnrollThroughAgentAsync(Cancel));

        Assert.Empty(portal.Requests);
    }

    [Theory]
    [InlineData("", "250")]      // no agent, or its files cannot be read
    [InlineData("-1", "250")]    // an agent that has not registered yet
    [InlineData("0", "250")]
    [InlineData("90 01", "250")]
    [InlineData("12345678901", "250")]
    public async Task An_agent_without_an_appliance_number_is_no_way_in(string applianceId, string customerId)
    {
        var portal = new FakePortal(Recognizing);
        using var client = Client(portal, new NableAgentInfo(AgentStatus.Normal, applianceId, "rmm.example.com", customerId));

        Assert.False(client.CanEnrollThroughAgent);
        Assert.True(client.NeedsEnrollmentKey);
        Assert.False(await client.TryEnrollThroughAgentAsync(Cancel));
        Assert.Empty(portal.Requests);
    }

    [Theory]
    [InlineData("-1")]   // what an agent set up with an activation key holds, as the first real computer showed
    [InlineData("")]
    [InlineData("abc")]
    public async Task An_agent_that_holds_no_customer_number_sends_its_appliance_number_alone(string customerId)
    {
        var portal = new FakePortal(Recognizing);
        using var client = Client(portal, new NableAgentInfo(AgentStatus.Normal, "9001", "rmm.example.com", customerId));

        Assert.True(client.CanEnrollThroughAgent);
        Assert.False(client.NeedsEnrollmentKey);
        Assert.True(await client.TryEnrollThroughAgentAsync(Cancel));
        // The portal asks the RMM server whose the appliance is; nothing is sent in the customer's place.
        using var sent = System.Text.Json.JsonDocument.Parse(portal.Requests[0].Body);
        Assert.Equal("9001", sent.RootElement.GetProperty("nable").GetProperty("applianceId").GetString());
        Assert.False(sent.RootElement.GetProperty("nable").TryGetProperty("customerId", out _));
    }

    [Fact]
    public void A_computer_whose_details_are_fixed_has_no_agent_unless_one_is_given()
    {
        // Keeps every other test independent of whether the computer running the tests has an N-able agent.
        using var client = Client(new FakePortal(Recognizing), agent: null);

        Assert.False(client.CanEnrollThroughAgent);
        Assert.True(client.NeedsEnrollmentKey);
    }

    [Fact]
    public void Without_a_portal_address_the_agent_is_no_way_in()
    {
        using var client = Client(new FakePortal(Recognizing), Agent, serverUrl: "");

        Assert.False(client.CanEnrollThroughAgent);
        Assert.False(client.IsConfigured);
    }

    [Fact]
    public async Task The_start_of_the_program_enrolls_a_recognized_computer_and_then_shows_nothing()
    {
        var portal = new FakePortal(Recognizing);
        var config = new AppConfig { ServerUrl = Server };
        using var session = new AppSession(folder.Path, config, new ClearPathClient(config, tokens, portal, () => Computer, () => Agent));

        var action = await session.StartActionAsync([]);

        Assert.Equal(StartAction.Nothing, action);
        Assert.Equal(["POST /api/agent/enroll"], portal.Calls);
        Assert.Equal("token-new", tokens.Read(Server));
    }

    [Fact]
    public void The_customer_number_is_read_from_the_windows_agents_file()
    {
        var file = folder.File("ApplianceConfig.xml");
        Directory.CreateDirectory(folder.Path);
        File.WriteAllText(file, """
            <?xml version="1.0" encoding="utf-8"?>
            <ApplianceConfig>
              <ApplianceID>9001</ApplianceID>
              <ApplianceType>Agent</ApplianceType>
              <CustomerID> 250 </CustomerID>
            </ApplianceConfig>
            """.TrimStart());

        Assert.Equal("9001", NableAgent.ReadXmlElement(file, "ApplianceID"));
        Assert.Equal("250", NableAgent.ReadXmlElement(file, "CustomerID"));
        Assert.Equal("", NableAgent.ReadXmlElement(file, "Nothing"));
    }

    [Fact]
    public void The_customer_number_is_read_from_the_mac_agents_settings()
    {
        var root = folder.File("mac-root");
        var agent = Directory.CreateDirectory(Path.Combine(root, "Library", "N-central Agent")).FullName;
        File.WriteAllText(Path.Combine(agent, "nagent.conf"), "[soap]\napplianceid=9001\ncustomerid = 250\nserver=rmm.example.com\n");

        var info = NableAgent.MacAgent.Read(root, () => true);

        Assert.Equal(new NableAgentInfo(AgentStatus.Normal, "9001", "rmm.example.com", "250"), info);
    }

    [Fact]
    public async Task An_installer_saves_the_agents_numbers_for_the_person_at_the_desk_who_may_not_read_the_agents_files()
    {
        // Windows keeps the agent's configuration from ordinary users, so this program, running as one, reads nothing.
        var unreadable = new NableAgentInfo(AgentStatus.Normal, "", "", "");
        var machine = folder.File("machine");

        // The installer runs with the rights to read it, and leaves the two numbers beside the configuration.
        var written = NableAgent.SaveIdentity(Agent, machine);
        Assert.Equal(Path.Combine(machine, NableAgent.SavedIdentityFileName), written);
        Assert.Equal("""{"applianceId":"9001","customerId":"250"}""", File.ReadAllText(written!));
        Assert.Equal(unreadable with { ApplianceId = "9001", CustomerId = "250" }, NableAgent.WithSavedIdentity(unreadable, written!));

        // With them the computer enrolls without a key.
        var portal = new FakePortal(Recognizing);
        using var client = Client(portal, NableAgent.WithSavedIdentity(unreadable, written!));
        Assert.False(client.NeedsEnrollmentKey);
        Assert.True(await client.TryEnrollThroughAgentAsync(Cancel));
        Assert.Contains("\"applianceId\":\"9001\"", portal.Requests[0].Body);
        Assert.Contains("\"customerId\":\"250\"", portal.Requests[0].Body);

        // What the agent itself says, when it can be read, is what counts.
        var readable = new NableAgentInfo(AgentStatus.Normal, "7001", "rmm.example.com", "300");
        Assert.Equal(readable, NableAgent.WithSavedIdentity(readable, written!));

        // An agent that gives no numbers saves nothing and leaves an earlier install's file alone.
        Assert.Null(NableAgent.SaveIdentity(unreadable, machine));
        Assert.Null(NableAgent.SaveIdentity(new NableAgentInfo(AgentStatus.Normal, "-1", "", "250"), machine));
        Assert.Equal("""{"applianceId":"9001","customerId":"250"}""", File.ReadAllText(written!));

        // An agent that holds no customer number (-1) is saved with its appliance number alone, and read back so.
        var keyed = folder.File("keyed");
        var alone = NableAgent.SaveIdentity(new NableAgentInfo(AgentStatus.Normal, "9001", "", "-1"), keyed);
        Assert.Equal("""{"applianceId":"9001","customerId":""}""", File.ReadAllText(alone!));
        Assert.Equal(unreadable with { ApplianceId = "9001" }, NableAgent.WithSavedIdentity(unreadable, alone!));
        using var keyless = Client(new FakePortal(Recognizing), NableAgent.WithSavedIdentity(unreadable, alone!));
        Assert.True(keyless.CanEnrollThroughAgent);

        // No file, a damaged one, or one without a real appliance number: nothing is made up.
        Assert.Equal(unreadable, NableAgent.WithSavedIdentity(unreadable, folder.File("nothing.json")));
        File.WriteAllText(written!, "not json");
        Assert.Equal(unreadable, NableAgent.WithSavedIdentity(unreadable, written!));
        File.WriteAllText(written!, """{"applianceId":"-1","customerId":"250"}""");
        Assert.Equal(unreadable, NableAgent.WithSavedIdentity(unreadable, written!));
        using var without = Client(new FakePortal(Recognizing), NableAgent.WithSavedIdentity(unreadable, written!));
        Assert.False(without.CanEnrollThroughAgent);
    }

    [Fact]
    public void An_install_without_a_key_saves_the_portals_address_and_keeps_a_key_that_is_already_there()
    {
        var target = folder.File("clearpath.json");
        Directory.CreateDirectory(folder.Path);

        Assert.Equal(0, CommandLine.TryRun(["--set-server-url", "https://clearpath.example.com", "--out", target], folder.File("no-program-here")));

        var saved = AppConfig.Parse(File.ReadAllText(target));
        Assert.Equal("https://clearpath.example.com", saved.ServerUrl);
        Assert.Equal("", saved.EnrollmentKey);

        File.WriteAllText(target, new AppConfig { ServerUrl = "https://old.example.com", EnrollmentKey = "cp_already-here" }.ToJson());
        Assert.Equal(0, CommandLine.TryRun(["--set-server-url", "https://clearpath.example.com", "--out", target], folder.File("no-program-here")));

        saved = AppConfig.Parse(File.ReadAllText(target));
        Assert.Equal("https://clearpath.example.com", saved.ServerUrl);
        Assert.Equal("cp_already-here", saved.EnrollmentKey);

        Assert.True(CommandLine.IsCommand(["--set-server-url", "https://clearpath.example.com"]));
        Assert.Equal(2, CommandLine.TryRun(["--set-server-url", "--out", target], folder.Path));
        Assert.Equal(2, CommandLine.TryRun(["--set-server-url", "http://not-https.example.com", "--out", folder.File("other.json")], folder.File("no-program-here")));
    }

    [Fact]
    public void Both_install_scripts_can_install_without_a_key_for_a_computer_with_an_agent()
    {
        var tools = Path.Combine(EditionParityTests.FindDesktopFolder(), "tools");
        var windows = File.ReadAllText(Path.Combine(tools, "Install-ClearPath.ps1"));
        var mac = File.ReadAllText(Path.Combine(tools, "install-clearpath.sh"));

        // The switch, on both; and without a key each saves the portal's address only.
        Assert.Contains("[switch]$UseNableAgent", windows);
        Assert.Contains("--use-nable-agent) USE_NABLE_AGENT=1", mac);
        Assert.Contains("@('--set-server-url', $ServerUrl, '--out',", windows);
        Assert.Contains("\"$EXE\" --set-server-url \"$SERVER_URL\" --out \"$CONFIG\"", mac);
        // Without the switch a missing key still stops the install, as before.
        Assert.Contains("if (-not $EnrollmentKey -and -not $UseNableAgent) { Stop-WithMessage 'No enrollment key was given. Pass -EnrollmentKey.' 2 }", windows);
        Assert.Contains("if [ -z \"$ENROLLMENT_KEY\" ] && [ \"$USE_NABLE_AGENT\" -eq 0 ]; then\n  stop_with_message 'No enrollment key was given. Pass --enrollment-key.' 2", mac.ReplaceLineEndings("\n"));
        // Both say the same thing when they go ahead without one.
        const string said = "No enrollment key: ClearPath will ask the portal to recognize this computer by its N-able agent.";
        Assert.Contains(said, windows);
        Assert.Contains(said, mac);
        // The macOS help prints every option line.
        var lines = mac.ReplaceLineEndings("\n").Split('\n');
        var helpTo = int.Parse(System.Text.RegularExpressions.Regex.Match(mac, @"sed -n '2,(\d+)p'").Groups[1].Value);
        Assert.StartsWith("#                          inside the app", lines[helpTo - 1]);
    }
}
