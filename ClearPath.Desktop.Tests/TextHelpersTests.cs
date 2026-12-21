using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

public class PlaceholdersTests
{
    private static readonly NableAgentInfo Agent = new(AgentStatus.Normal, ApplianceId: "1234567", ServerAddress: "ncentral.example.com");

    [Fact]
    public void Markers_are_escaped_inside_a_web_address()
    {
        var url = Placeholders.Expand(
            "https://example.com/help?pc=[***PCNAME***]&id=[***UNIQUEID***]&server=[***NCENTRAL***]", "FRONT DESK&1", Agent, forUrl: true);

        Assert.Equal("https://example.com/help?pc=FRONT%20DESK%261&id=1234567&server=ncentral.example.com", url);
    }

    [Fact]
    public void Markers_are_inserted_as_they_are_outside_a_web_address()
    {
        var text = Placeholders.Expand("Computer [***PCNAME***] (device [***UNIQUEID***])", "FRONT DESK&1", Agent, forUrl: false);

        Assert.Equal("Computer FRONT DESK&1 (device 1234567)", text);
    }

    [Fact]
    public void Markers_match_whatever_their_capitalisation_and_may_repeat()
    {
        Assert.Equal("PC1/PC1", Placeholders.Expand("[***pcname***]/[***PcName***]", "PC1", Agent, forUrl: false));
    }

    [Fact]
    public void A_computer_without_the_agent_leaves_its_markers_empty()
    {
        var noAgent = new NableAgentInfo(AgentStatus.Unknown, "", "");

        Assert.Equal("id=&server=", Placeholders.Expand("id=[***UNIQUEID***]&server=[***NCENTRAL***]", "PC1", noAgent, forUrl: true));
    }

    [Fact]
    public void Windows_environment_variables_are_expanded()
    {
        var name = $"CLEARPATH_TEST_{Guid.NewGuid():N}";
        Environment.SetEnvironmentVariable(name, "expanded value");
        try
        {
            Assert.Equal("Subject: expanded value", Placeholders.Expand($"Subject: %{name}%", "PC1", Agent, forUrl: false));
            Assert.Equal("%CLEARPATH_NO_SUCH_VARIABLE%", Placeholders.Expand("%CLEARPATH_NO_SUCH_VARIABLE%", "PC1", Agent, forUrl: false));
        }
        finally
        {
            Environment.SetEnvironmentVariable(name, null);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void Nothing_in_gives_nothing_out(string? text)
    {
        Assert.Equal("", Placeholders.Expand(text!, "PC1", Agent, forUrl: true));
    }
}

public class MailtoTests
{
    [Fact]
    public void Subject_and_body_are_escaped_and_line_breaks_become_CRLF()
    {
        var link = Mailto.Build("help@example.com", "", "", "Support Request - Computer: PC1 & <summary>?", "When issue started:\nUrgency:\r\nDone");

        Assert.Equal(
            "mailto:help@example.com?subject=Support%20Request%20-%20Computer%3A%20PC1%20%26%20%3Csummary%3E%3F&body=When%20issue%20started%3A%0D%0AUrgency%3A%0D%0ADone",
            link);
    }

    [Fact]
    public void Several_recipients_are_joined_with_commas()
    {
        Assert.Equal("mailto:a@example.com,b@example.com,c@example.com", Mailto.Build("a@example.com; b@example.com,c@example.com ;", "", "", "", ""));
    }

    [Fact]
    public void Copies_come_before_the_subject()
    {
        var link = Mailto.Build("help@example.com", "boss@example.com", "audit@example.com", "Hi", "");

        Assert.Equal("mailto:help@example.com?cc=boss%40example.com&bcc=audit%40example.com&subject=Hi", link);
    }

    [Fact]
    public void Empty_parts_are_left_out()
    {
        Assert.Equal("mailto:help@example.com", Mailto.Build("help@example.com", " ", "", "", ""));
        Assert.Equal("mailto:?subject=Hi", Mailto.Build("", "", "", "Hi", ""));
    }

    [Fact]
    public void An_address_cannot_smuggle_in_extra_parts_of_the_link()
    {
        var link = Mailto.Build("help@example.com?bcc=attacker@example.com", "", "", "Hi", "");

        Assert.Equal("mailto:help@example.com%3Fbcc%3Dattacker@example.com?subject=Hi", link);
    }

    [Fact]
    public void The_result_is_a_link_Windows_will_open_as_mail()
    {
        var link = Mailto.Build("help@example.com", "", "", "Printer down", "Line one\nLine two");

        Assert.True(Uri.TryCreate(link, UriKind.Absolute, out var uri));
        Assert.Equal(Uri.UriSchemeMailto, uri!.Scheme);
    }

    [Fact]
    public void Addresses_split_on_commas_and_semicolons()
    {
        Assert.Equal(["a@example.com", "b@example.com"], Mailto.SplitAddresses(" a@example.com ;; b@example.com, "));
        Assert.Empty(Mailto.SplitAddresses(""));
    }
}

public class SystemInfoTests
{
    private static SystemInfo Computer(string logonServer = "DC01") => new(
        ComputerName: "FRONT-01",
        IPv4Addresses: ["10.0.0.5", "192.168.1.20"],
        IPv6Addresses: [],
        LogonServer: logonServer,
        UserName: @"ACME\marcus",
        UserDisplayName: "Marcus Oyelaran",
        UserEmail: "marcus@example.com",
        OsVersion: "Windows 11 Pro 25H2 (build 26200)",
        MachineId: "machine-guid",
        AppVersion: "0.1.0");

    [Fact]
    public void Ticket_details_include_what_a_technician_needs()
    {
        var details = Computer().ToTicketEnvironment(new NableAgentInfo(AgentStatus.Failed, "1234567", "ncentral.example.com"));

        Assert.Equal("FRONT-01", details["Computer name"]);
        Assert.Equal(@"ACME\marcus", details["Windows user"]);
        Assert.Equal("10.0.0.5, 192.168.1.20", details["IP address"]);
        Assert.Equal("DC01", details["Logon server"]);
        Assert.Equal("1234567", details["N-central device ID"]);
        Assert.Equal("Not running", details["N-able agent"]);
    }

    [Fact]
    public void Ticket_details_leave_out_what_is_not_known()
    {
        var details = Computer(logonServer: "").ToTicketEnvironment(new NableAgentInfo(AgentStatus.Unknown, "", ""));

        Assert.DoesNotContain("IPv6 address", details.Keys);
        Assert.DoesNotContain("Logon server", details.Keys);
        Assert.DoesNotContain("N-central device ID", details.Keys);
        Assert.DoesNotContain("N-able agent", details.Keys);
        Assert.All(details.Values, value => Assert.NotEmpty(value));
    }

    [Fact]
    public void Ticket_details_use_names_the_portal_accepts()
    {
        // The portal drops any detail whose name is not letters, digits, spaces, dots or hyphens, up to 60 characters.
        var details = Computer().ToTicketEnvironment(new NableAgentInfo(AgentStatus.Normal, "1234567", "ncentral.example.com"));

        Assert.All(details.Keys, key => Assert.Matches(@"^[\w .-]{1,60}$", key));
    }
}
