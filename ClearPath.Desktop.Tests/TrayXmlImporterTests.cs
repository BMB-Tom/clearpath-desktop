using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

public class TrayXmlImporterTests
{
    /// <summary>The tray.xml shipped inside BMB's Connect2Help 3.4.9 installer, unmodified.</summary>
    private static string BmbTrayXml => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "bmb-tray.xml"));

    [Fact]
    public void Real_configuration_keeps_its_branding()
    {
        var config = TrayXmlImporter.Import(BmbTrayXml, "https://clearpath.example.com", "cp_key");

        Assert.Equal("https://clearpath.example.com", config.ServerUrl);
        Assert.Equal("cp_key", config.EnrollmentKey);
        Assert.Equal("BMB Solutions ClearPath", config.AppName);
        Assert.Equal("BMB Solutions", config.Publisher);
        Assert.Equal("BMB Support", config.HoverText);
        Assert.Equal("BMB Support - Agent Failed - Please submit a support request to repair.", config.HoverFailedText);
        Assert.Equal("BMB Support", config.HoverUnknownText);
        Assert.Equal("b_logo_BlM_icon.ico", config.Icon);
        Assert.Equal("b_logo_BlM_icon-Failed - Copy.ico", config.FailedIcon);
        Assert.Equal("b_logo_BlM_icon.ico", config.UnknownIcon);
        Assert.True(config.IncludeEnvInfo);
        Assert.False(config.PreventMultipleInstances);
        Assert.Equal(350, config.Width);
        Assert.Equal("BMB Solutions", config.HeaderText);
        Assert.Equal("Support Information", config.SubHeaderText);
        Assert.Equal("Phone: 631-343-7000", config.CustomHeaderText);
        Assert.Equal("Email: Help@bmbsolutions.com", config.CustomMessageText);
        Assert.Equal("", config.LogoImage);
    }

    [Fact]
    public void Real_configuration_keeps_its_colours()
    {
        var colors = TrayXmlImporter.Import(BmbTrayXml).Colors;

        Assert.Equal("#FFFFFF", colors.Background);
        Assert.Equal("#000000", colors.Header);
        Assert.Equal("#094AB2", colors.SubHeader);
        Assert.Equal("#000000", colors.SectionHeader);
        Assert.Equal("#000000", colors.SectionData);
        Assert.Equal("#000000", colors.Border);
        Assert.Equal("#000000", colors.ItemBackground);
        Assert.Equal("#FFFFFF", colors.ItemFont);
        Assert.Equal("#808080", colors.ItemHighlight);
    }

    [Fact]
    public void Real_configuration_keeps_its_menu_after_the_two_ClearPath_items()
    {
        var items = TrayXmlImporter.Import(BmbTrayXml).Items;

        Assert.Equal(
            [ActionType.NewTicket, ActionType.OpenPortal, ActionType.Separator, ActionType.WebLink, ActionType.LocalCommand, ActionType.Separator, ActionType.WebLink],
            items.Select(item => item.Type));

        var portal = items[3];
        Assert.Equal("BMB Customer Portal", portal.Text);
        Assert.Equal("https://bmb.myportallogin.com/", portal.Url);
        Assert.False(portal.WriteToEventLog);

        // The email item is really "run CMD.exe with a mailto: argument"; it must stay a command, not become a mail item.
        var email = items[4];
        Assert.Equal("Email Support Request", email.Text);
        Assert.Equal("CMD.exe", email.Url);
        Assert.StartsWith("/c Start mailto:\"help@bmbsolutions.com?Subject=Support%20Request%20-%20Computer:%20%COMPUTERNAME%", email.CommandArgs);
        Assert.Contains("<Enter%20Ticket%20Summary>&Body=", email.CommandArgs);
        Assert.Equal("", email.MailTo);

        var pin = items[6];
        Assert.Equal("Enter Remote Session PIN", pin.Text);
        Assert.Equal("https://startcontrol.com/pin.php", pin.Url);
    }

    [Fact]
    public void Mail_items_map_to_their_types_with_their_fields()
    {
        const string xml = """
            <trayApp appname="Acme Connect2Help">
              <urlItem ActionType="MailLink" text="Mail us" url="mailto:help@example.com" />
              <urlItem ActionType="WebLink" text="Old-style mail link" url="MAILTO:old@example.com" />
              <mailAttachmentItem text="Mail with screenshot" url="mailto:help@example.com" mailcc="cc@example.com"
                  mailbcc="bcc@example.com" mailSubject="Help" mailMessage="Body text" mailScreencap="True"
                  mailProblemSteps="True" writetoeventlog="True" />
              <mailNoClientItem text="Send a message" url="help@example.com" mailSubject="Direct" smtpServer="smtp.example.com"
                  smtpFrom="tray@example.com" smtpPort="587" enableSSL="True" smtpUseDefaultCreds="True" />
              <somethingNew text="From a later version" />
            </trayApp>
            """;

        var items = TrayXmlImporter.Import(xml).Items.Skip(3).ToList(); // after NewTicket, OpenPortal, Separator

        Assert.Equal([ActionType.MailLink, ActionType.MailLink, ActionType.MailAttach, ActionType.MailNoClient], items.Select(item => item.Type));
        Assert.Equal("help@example.com", items[0].MailTo);
        Assert.Equal("old@example.com", items[1].MailTo);

        var attach = items[2];
        Assert.Equal("Mail with screenshot", attach.Text);
        Assert.Equal("help@example.com", attach.MailTo);
        Assert.Equal("cc@example.com", attach.MailCc);
        Assert.Equal("bcc@example.com", attach.MailBcc);
        Assert.Equal("Help", attach.MailSubject);
        Assert.Equal("Body text", attach.MailMessage);
        Assert.True(attach.IncludeScreenshot);
        Assert.True(attach.IncludeProblemSteps);
        Assert.True(attach.WriteToEventLog);
        Assert.Equal("", attach.Url);

        var direct = items[3];
        Assert.Equal("help@example.com", direct.MailTo);
        Assert.Equal("Direct", direct.MailSubject);
        Assert.Equal("smtp.example.com", direct.SmtpServer);
        Assert.Equal("tray@example.com", direct.SmtpFrom);
        Assert.Equal(587, direct.SmtpPort);
        Assert.True(direct.SmtpEnableSsl);
        Assert.True(direct.SmtpUseDefaultCredentials);
        Assert.False(direct.IncludeScreenshot);
        Assert.Equal("", direct.Url);
    }

    [Fact]
    public void Missing_attributes_fall_back_to_sensible_values()
    {
        var config = TrayXmlImporter.Import("<trayApp><urlItem text=\"Site\" url=\"https://example.com\" /></trayApp>");

        Assert.Equal("ClearPath", config.AppName);
        Assert.Equal(350, config.Width);
        Assert.True(config.IncludeEnvInfo);
        Assert.False(config.PreventMultipleInstances);
        Assert.Equal(ActionType.WebLink, config.Items[^1].Type);
        Assert.Equal(25, config.Items[^1].SmtpPort);
    }

    [Theory]
    [InlineData("<settings><urlItem text=\"x\" url=\"https://example.com\" /></settings>")]
    [InlineData("<html><body>Not found</body></html>")]
    public void A_document_that_is_not_a_tray_configuration_is_rejected(string xml)
    {
        var error = Assert.Throws<InvalidDataException>(() => TrayXmlImporter.Import(xml));
        Assert.Contains("tray.xml", error.Message);
    }

    [Fact]
    public void An_imported_configuration_survives_being_saved_and_loaded()
    {
        // This is exactly what "ClearPath.exe --import-tray-xml" does, followed by the app starting up.
        var imported = TrayXmlImporter.Import(BmbTrayXml, "https://clearpath.example.com", "cp_key");
        var reloaded = AppConfig.Parse(imported.ToJson());

        Assert.False(reloaded.PreventMultipleInstances);
        Assert.True(reloaded.IncludeEnvInfo);
        Assert.Equal(imported.Items.Select(item => (item.Type, item.Text, item.Url, item.CommandArgs)),
            reloaded.Items.Select(item => (item.Type, item.Text, item.Url, item.CommandArgs)));
        Assert.Equal("#094AB2", reloaded.Colors.SubHeader);
        Assert.Equal(imported.ToJson(), reloaded.ToJson());
    }
}
