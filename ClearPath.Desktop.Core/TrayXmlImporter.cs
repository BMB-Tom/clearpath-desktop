using System.Globalization;
using System.Xml.Linq;

namespace ClearPath.Desktop.Core;

/// <summary>
/// Converts a Connect2Help tray.xml into a ClearPath configuration, so an existing deployment keeps its branding and
/// menu when it is replaced. The two ClearPath items are added at the top.
/// </summary>
public static class TrayXmlImporter
{
    public static AppConfig Import(string xml, string serverUrl = "", string enrollmentKey = "")
    {
        var root = XDocument.Parse(xml).Root;
        if (root is null || !string.Equals(root.Name.LocalName, "trayApp", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This is not a Connect2Help tray.xml file (no <trayApp> element).");

        string Attr(XElement element, string name) =>
            element.Attributes().FirstOrDefault(a => string.Equals(a.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))?.Value ?? "";
        bool Flag(XElement element, string name, bool fallback = false) =>
            bool.TryParse(Attr(element, name), out var value) ? value : fallback;

        var config = new AppConfig
        {
            ServerUrl = serverUrl,
            EnrollmentKey = enrollmentKey,
            AppName = Attr(root, "appname") is { Length: > 0 } name ? name.Replace("Connect2Help", "ClearPath") : "ClearPath",
            Publisher = Attr(root, "publisher"),
            HoverText = Attr(root, "hoverText"),
            HoverFailedText = Attr(root, "hoverFailedText"),
            HoverUnknownText = Attr(root, "hoverUnknownText"),
            Icon = Attr(root, "icon"),
            FailedIcon = Attr(root, "failedicon"),
            UnknownIcon = Attr(root, "unknownicon"),
            IncludeEnvInfo = Flag(root, "includeEnvInfo", true),
            PreventMultipleInstances = Flag(root, "preventMultipleInstances"),
            Width = int.TryParse(Attr(root, "width"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var width) ? width : 350,
            HeaderText = Attr(root, "headertext"),
            SubHeaderText = Attr(root, "subheadertext"),
            CustomHeaderText = Attr(root, "customheadertext"),
            CustomMessageText = Attr(root, "custommessagetext"),
            LogoImage = Attr(root, "logoimage"),
            Colors = new ColorConfig
            {
                Background = Attr(root, "backgroundcolor"),
                Header = Attr(root, "headercolor"),
                SubHeader = Attr(root, "subheadercolor"),
                SectionHeader = Attr(root, "sectionheadercolor"),
                SectionData = Attr(root, "sectiondatacolor"),
                Border = Attr(root, "bordercolor"),
                ItemBackground = Attr(root, "itembackgroundcolor"),
                ItemFont = Attr(root, "itemfontcolor"),
                ItemHighlight = Attr(root, "itemhighlightcolor"),
            },
        };

        config.Items.Add(new MenuItemConfig { Type = ActionType.NewTicket, Text = "Create Support Ticket" });
        config.Items.Add(new MenuItemConfig { Type = ActionType.OpenPortal, Text = "Open ClearPath Portal" });
        config.Items.Add(new MenuItemConfig { Type = ActionType.Separator });

        foreach (var element in root.Elements())
        {
            var kind = element.Name.LocalName.ToLowerInvariant();
            if (kind == "separator")
            {
                config.Items.Add(new MenuItemConfig { Type = ActionType.Separator });
                continue;
            }

            var item = new MenuItemConfig
            {
                Text = Attr(element, "text"),
                Url = Attr(element, "url"),
                CommandArgs = Attr(element, "commandargs"),
                WriteToEventLog = Flag(element, "writetoeventlog"),
                MailTo = Attr(element, "url"),
                MailCc = Attr(element, "mailcc"),
                MailBcc = Attr(element, "mailbcc"),
                MailSubject = Attr(element, "mailSubject"),
                MailMessage = Attr(element, "mailMessage"),
                IncludeScreenshot = Flag(element, "mailScreencap"),
                IncludeProblemSteps = Flag(element, "mailProblemSteps"),
                SmtpServer = Attr(element, "smtpServer"),
                SmtpFrom = Attr(element, "smtpFrom"),
                SmtpPort = int.TryParse(Attr(element, "smtpPort"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var port) ? port : 25,
                SmtpEnableSsl = Flag(element, "enableSSL"),
                SmtpUseDefaultCredentials = Flag(element, "smtpUseDefaultCreds"),
            };

            switch (kind)
            {
                case "urlitem":
                    item.Type = Attr(element, "ActionType").ToLowerInvariant() switch
                    {
                        "localcommand" => ActionType.LocalCommand,
                        "maillink" => ActionType.MailLink,
                        _ when item.Url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) => ActionType.MailLink,
                        _ => ActionType.WebLink,
                    };
                    if (item.Type == ActionType.MailLink) item.MailTo = StripMailto(item.Url);
                    else item.MailTo = "";
                    break;
                case "mailattachmentitem":
                    item.Type = ActionType.MailAttach;
                    item.MailTo = StripMailto(item.MailTo);
                    item.Url = "";
                    break;
                case "mailnoclientitem":
                    item.Type = ActionType.MailNoClient;
                    item.MailTo = StripMailto(item.MailTo);
                    item.Url = "";
                    break;
                default:
                    continue; // an element this version does not know about
            }
            config.Items.Add(item);
        }
        return config;
    }

    private static string StripMailto(string value) =>
        value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? value["mailto:".Length..] : value;
}
