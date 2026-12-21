using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

public class AppConfigTests
{
    [Fact]
    public void Parse_accepts_a_hand_edited_file()
    {
        // Comments, trailing commas, any capitalisation of names, and action types written as words.
        var config = AppConfig.Parse("""
            {
              // where tickets go
              "ServerUrl": "https://clearpath.example.com",
              "enrollmentkey": "cp_key", /* issued by staff */
              "width": 400,
              "items": [
                { "type": "NewTicket", "text": "Create Support Ticket" },
                { "type": "separator" },
                { "type": "LocalCommand", "text": "Run", "url": "cmd.exe", "commandArgs": "/c ver", },
              ],
            }
            """);

        Assert.Equal("https://clearpath.example.com", config.ServerUrl);
        Assert.Equal("cp_key", config.EnrollmentKey);
        Assert.Equal(400, config.Width);
        Assert.Equal([ActionType.NewTicket, ActionType.Separator, ActionType.LocalCommand], config.Items.Select(item => item.Type));
        Assert.Equal("/c ver", config.Items[2].CommandArgs);
    }

    [Fact]
    public void Settings_left_out_of_the_file_keep_their_defaults()
    {
        var config = AppConfig.Parse("{}");

        Assert.Equal("ClearPath", config.AppName);
        Assert.True(config.MonitorNableAgent);
        Assert.True(config.PreventMultipleInstances);
        Assert.True(config.IncludeEnvInfo);
        Assert.Equal(350, config.Width);
        Assert.Equal("Support Information", config.SubHeaderText);
        Assert.Empty(config.Items);
        Assert.NotNull(config.Colors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("{ \"items\": [ { \"type\": \"Teleport\" } ] }")]
    [InlineData("{ not json")]
    public void Parse_rejects_a_file_it_cannot_use(string json)
    {
        Assert.ThrowsAny<Exception>(() => AppConfig.Parse(json));
    }

    [Fact]
    public void Saving_and_loading_gives_back_the_same_settings()
    {
        var original = new AppConfig
        {
            ServerUrl = "https://clearpath.example.com",
            EnrollmentKey = "cp_key",
            AppName = "Acme ClearPath",
            HoverText = "Acme Support",
            Width = 420,
            HeaderText = "Acme",
            Colors = new ColorConfig { SubHeader = "#094AB2", ItemFont = "#FFFFFF" },
            Items =
            [
                new MenuItemConfig { Type = ActionType.NewTicket, Text = "Create Support Ticket", IncludeScreenshot = true },
                new MenuItemConfig { Type = ActionType.Separator },
                new MenuItemConfig { Type = ActionType.WebLink, Text = "Site", Url = "https://example.com", WriteToEventLog = true },
                new MenuItemConfig
                {
                    Type = ActionType.MailNoClient, Text = "Message", MailTo = "help@example.com", SmtpServer = "smtp.example.com",
                    SmtpPort = 587, SmtpEnableSsl = true, SmtpFrom = "tray@example.com",
                },
            ],
        };

        var json = original.ToJson();
        var reloaded = AppConfig.Parse(json);

        Assert.Equal(json, reloaded.ToJson());
        Assert.Equal(420, reloaded.Width);
        Assert.Equal("#094AB2", reloaded.Colors.SubHeader);
        Assert.Equal([ActionType.NewTicket, ActionType.Separator, ActionType.WebLink, ActionType.MailNoClient], reloaded.Items.Select(item => item.Type));
        Assert.True(reloaded.Items[0].IncludeScreenshot);
        Assert.True(reloaded.Items[2].WriteToEventLog);
        Assert.Equal(587, reloaded.Items[3].SmtpPort);
        Assert.True(reloaded.Items[3].SmtpEnableSsl);
    }

    [Fact]
    public void Switches_that_default_to_on_stay_off_after_saving_and_loading()
    {
        // Each of these is "true" unless the file says otherwise, so "false" has to be written out explicitly.
        var original = new AppConfig
        {
            MonitorNableAgent = false, PreventMultipleInstances = false, IncludeEnvInfo = false, SubHeaderText = "", Width = 0,
            Items = [new MenuItemConfig { Type = ActionType.MailNoClient, SmtpPort = 0 }],
        };

        var reloaded = AppConfig.Parse(original.ToJson());

        Assert.False(reloaded.MonitorNableAgent);
        Assert.False(reloaded.PreventMultipleInstances);
        Assert.False(reloaded.IncludeEnvInfo);
        Assert.Equal("", reloaded.SubHeaderText);
        Assert.Equal(0, reloaded.Width);
        Assert.Equal(0, reloaded.Items[0].SmtpPort);
    }

    [Fact]
    public void A_saved_file_leaves_out_settings_nobody_changed()
    {
        // Staff edit this file by hand; it should not list twenty empty mail settings for every menu item.
        var json = new AppConfig { Items = [new MenuItemConfig { Type = ActionType.WebLink, Text = "Site", Url = "https://example.com" }] }.ToJson();

        Assert.DoesNotContain("smtp", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("mailTo", json);
        Assert.DoesNotContain("hoverFailedText", json);
        Assert.DoesNotContain("preventMultipleInstances", json);
        Assert.Contains("\"type\": \"WebLink\"", json); // always written, so every item says what it is
        Assert.Contains("\"url\": \"https://example.com\"", json);
    }

    [Theory]
    [InlineData("https://clearpath.example.com", "https://clearpath.example.com/api/")]
    [InlineData("https://clearpath.example.com/", "https://clearpath.example.com/api/")]
    [InlineData("  https://clearpath.example.com//  ", "https://clearpath.example.com/api/")]
    [InlineData("https://example.com/portal", "https://example.com/portal/api/")]
    [InlineData("http://localhost:5284", "http://localhost:5284/api/")]
    [InlineData("http://127.0.0.1:5284/", "http://127.0.0.1:5284/api/")]
    public void ApiBaseUri_accepts_https_and_local_http(string serverUrl, string expected)
    {
        Assert.Equal(expected, new AppConfig { ServerUrl = serverUrl }.ApiBaseUri()?.AbsoluteUri);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a url")]
    [InlineData("clearpath.example.com")]
    [InlineData("localhost:5284")]
    [InlineData("http://clearpath.example.com")] // tickets and the device token must not travel unencrypted
    [InlineData("http://192.168.1.10:5284")]
    [InlineData("ftp://clearpath.example.com")]
    [InlineData("file:///C:/clearpath")]
    public void ApiBaseUri_rejects_anything_else(string serverUrl)
    {
        Assert.Null(new AppConfig { ServerUrl = serverUrl }.ApiBaseUri());
    }

    [Fact]
    public void Default_configuration_offers_the_two_ClearPath_items()
    {
        var config = AppConfig.Default();

        Assert.Equal([ActionType.NewTicket, ActionType.OpenPortal], config.Items.Select(item => item.Type));
        Assert.Null(config.ApiBaseUri());
    }

    [Fact]
    public void The_sample_file_shipped_with_the_app_is_valid()
    {
        var config = AppConfig.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "clearpath.sample.json")));

        Assert.NotNull(config.ApiBaseUri());
        Assert.NotEmpty(config.EnrollmentKey);
        Assert.Equal(ActionType.NewTicket, config.Items[0].Type);
        Assert.Equal(ActionType.OpenPortal, config.Items[1].Type);
        var mail = Assert.Single(config.Items, item => item.Type == ActionType.MailLink);
        Assert.Contains('@', mail.MailTo);
        Assert.Contains("%COMPUTERNAME%", mail.MailSubject);
        Assert.All(config.Items.Where(item => item.Type != ActionType.Separator), item => Assert.NotEmpty(item.Text));
        Assert.All(config.Items.Where(item => item.Type == ActionType.WebLink), item => Assert.StartsWith("https://", item.Url));
    }

    [Fact]
    public void The_machine_wide_file_is_looked_for_before_the_one_beside_the_program()
    {
        var paths = AppConfig.SearchPaths(@"C:\Apps\ClearPath");

        Assert.Equal(2, paths.Count);
        Assert.EndsWith(@"\ClearPath\clearpath.json", paths[0]);
        Assert.Equal(@"C:\Apps\ClearPath\clearpath.json", paths[1]);
    }

    [Fact]
    public void An_installer_saves_the_key_on_top_of_the_configuration_shipped_with_the_program()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File("app"));
        File.WriteAllText(folder.File(@"app\clearpath.json"), """
            {
              // shipped with the package: no key
              "serverUrl": "https://clearpath.example.com",
              "headerText": "BMB Solutions",
              "items": [ { "type": "NewTicket", "text": "Create Support Ticket" } ]
            }
            """);
        var target = folder.File(@"machine\clearpath.json");
        // An older machine-wide file gives way to the newer package, apart from what the installer passes in.
        Directory.CreateDirectory(folder.File("machine"));
        File.WriteAllText(target, """{ "serverUrl": "https://old.example.com", "enrollmentKey": "cp_old", "headerText": "Old" }""");

        var written = AppConfig.SaveConnection(folder.File("app"), "  cp_new  ", target: target);

        var saved = AppConfig.Parse(File.ReadAllText(written));
        Assert.Equal(target, written);
        Assert.Equal("cp_new", saved.EnrollmentKey);
        Assert.Equal("https://clearpath.example.com", saved.ServerUrl);
        Assert.Equal("BMB Solutions", saved.HeaderText);
        Assert.Single(saved.Items);
    }

    [Fact]
    public void An_installer_can_set_the_portal_address_and_keeps_an_existing_machine_wide_file_when_nothing_is_shipped()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File("app"));
        var target = folder.File(@"machine\clearpath.json");
        Directory.CreateDirectory(folder.File("machine"));
        File.WriteAllText(target, """{ "serverUrl": "https://old.example.com", "enrollmentKey": "cp_old", "headerText": "Kept" }""");

        AppConfig.SaveConnection(folder.File("app"), "cp_new", "https://clearpath.example.com/", target);

        var saved = AppConfig.Parse(File.ReadAllText(target));
        Assert.Equal("cp_new", saved.EnrollmentKey);
        Assert.Equal("https://clearpath.example.com/", saved.ServerUrl);
        Assert.Equal("Kept", saved.HeaderText);
    }

    [Fact]
    public void An_installer_is_refused_when_no_portal_address_is_known()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File("app"));
        var target = folder.File(@"machine\clearpath.json");

        Assert.Throws<InvalidDataException>(() => AppConfig.SaveConnection(folder.File("app"), "cp_new", target: target));
        Assert.False(File.Exists(target));
    }

    [Theory]
    [InlineData("", null)]
    [InlineData("system", null)]
    [InlineData("Dark", false)]
    [InlineData(" light ", true)]
    public void The_theme_setting_keeps_the_app_in_one_look_or_lets_it_follow_the_system(string theme, bool? light)
    {
        Assert.Equal(light, Design.FixedLook(new AppConfig { Theme = theme }));
        Assert.Equal("", new AppConfig().Theme);
    }

    [Fact]
    public void The_dark_and_the_light_look_are_the_same_design_in_two_inks()
    {
        Assert.False(Design.Dark.IsLight);
        Assert.True(Design.Light.IsLight);
        Assert.Equal(Design.InkOnDark, Design.Dark.Ink);
        Assert.Equal(Design.InkOnLight, Design.Light.Ink);
        Assert.Same(Design.Light, Design.For(light: true));
        Assert.Same(Design.Dark, Design.For(light: false));
        // A colour from the configuration tints the glass and is drawn on in the ink that can be read on it.
        var own = Design.ForOwnColor("#102A43", tintIsLight: false);
        Assert.Equal(("#102A43", Design.InkOnDark, Design.Dark.FormTintOpacity), (own.Tint, own.Ink, own.TintOpacity));
    }
}
