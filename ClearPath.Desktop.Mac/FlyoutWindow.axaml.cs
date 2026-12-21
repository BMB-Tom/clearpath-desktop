using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Controls.Shapes;
using ClearPath.Desktop.Core;
using Design = ClearPath.Desktop.Core.Design;

namespace ClearPath.Desktop;

/// <summary>
/// The support popup that opens from the menu bar icon: who to contact, facts about this computer, and the menu items.
/// It is the equivalent of Connect2Help's popup and takes its text, size and (optionally) colours from the configuration.
/// </summary>
public partial class FlyoutWindow : Window
{
    private const double EstimatedHeight = 420;
    private readonly Func<MenuItemConfig, Task> runItem;
    private readonly Func<string, string?> resolveFile;
    private readonly Func<AgentStatus>? agentStatus;
    private readonly Func<UpdateOffer?>? updateOffer;
    private readonly AppConfig config;
    /// <summary>The look in use (dark glass or light), and the colour everything on it is drawn in.</summary>
    private Palette look = Design.Dark;
    private Color ink;
    private GlassLayer glass = null!;
    private readonly ExperimentalAcrylicBorder sheet;
    private long hiddenAt;
    private bool visible;
    private Button? firstButton;

    internal FlyoutWindow(App app) : this(app.Config, app.Session.ResolveFile, item =>
    {
        app.HandleItem(item);
        return Task.CompletedTask;
    }, () => app.Session.Status, () => app.Session.UpdateOffer)
    {
    }

    /// <param name="resolveFile">Finds a logo named in the configuration.</param>
    /// <param name="runItem">Carries out the menu item a button stands for.</param>
    /// <param name="agentStatus">The monitoring agent's state right now, for the chip in the header. Left out, no chip is shown.</param>
    /// <param name="updateOffer">The newer version to offer, if one has been found.</param>
    internal FlyoutWindow(AppConfig config, Func<string, string?> resolveFile, Func<MenuItemConfig, Task> runItem, Func<AgentStatus>? agentStatus = null, Func<UpdateOffer?>? updateOffer = null)
    {
        this.config = config;
        this.agentStatus = agentStatus;
        this.updateOffer = updateOffer;
        this.resolveFile = resolveFile;
        this.runItem = runItem;
        InitializeComponent();
        Title = config.AppName;
        Width = AppSession.PopupWidth(config);
        SizeToContent = SizeToContent.Height;

        // Clicking anywhere else dismisses the popup, like any other menu bar popup.
        Deactivated += (_, _) => HidePopup();
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            HidePopup();
        };
        Body.SizeChanged += (_, _) =>
        {
            if (visible) Place();
        };
        // Closing it (Command+W, for instance) only hides it; the app goes on living in the menu bar.
        Closing += (_, e) =>
        {
            if (e.IsProgrammatic) return;
            e.Cancel = true;
            HidePopup();
        };

        // The glass follows the system's dark or light setting unless the configuration names a background colour;
        // then it is tinted with that, and drawn on in dark or light ink, whichever can be read.
        var ownColor = WindowHelpers.ParseColor(config.Colors.Background);
        if (ownColor is { } own) RequestedThemeVariant = Glass.IsLight(own) ? ThemeVariant.Light : ThemeVariant.Dark;
        // Blurred glass where the system has it, otherwise a see-through window (so the corners can still be round).
        TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.Transparent, WindowTransparencyLevel.None];
        var materialOpacity = ownColor is null ? Glass.PopupMaterialOpacity : Glass.FormMaterialOpacity;
        sheet = Glass.Sheet(Colors.Transparent, materialOpacity);
        ((Panel)Chrome.Child!).Children.Insert(0, sheet);
        Glass.Settle(this, sheet, materialOpacity);
        ApplyLook();
        ActualThemeVariantChanged += (_, _) =>
        {
            ApplyLook();
            Build();
            if (IsVisible) glass.StartDrifting();
        };
        // Round corners need a window that can be seen through; without that the corners would show as black.
        void Round()
        {
            var radius = new CornerRadius(ActualTransparencyLevel == WindowTransparencyLevel.None ? 0 : Design.WindowRadius + 2);
            Chrome.CornerRadius = radius;
            sheet.CornerRadius = radius;
        }
        PropertyChanged += (_, e) =>
        {
            if (e.Property == ActualTransparencyLevelProperty) Round();
        };
        Round();
        Body.Margin = new Thickness(Design.PopupPadding);
        Body.Spacing = Design.CardGap;
    }

    /// <summary>Makes the glass, its lights and its edge dark or light. The content picks the look up when it is next built.</summary>
    private void ApplyLook()
    {
        var light = ActualThemeVariant != ThemeVariant.Dark;
        look = WindowHelpers.ParseColor(config.Colors.Background) is null ? Design.For(light) : Design.ForOwnColor(config.Colors.Background, light);
        ink = Glass.Ink(look);
        Glass.Tint(sheet, Glass.Parse(look.Tint));
        Chrome.BorderBrush = Brush(config.Colors.Border) ?? Glass.Brush(ink, look.EdgeOpacity);
        var layers = ((Panel)Chrome.Child!).Children;
        if (glass is not null)
        {
            glass.StopDrifting();
            layers.Remove(glass);
        }
        glass = new GlassLayer(look);
        layers.Insert(1, glass);
    }

    /// <summary>A click on the icon: opens the popup, or closes it if it is open.</summary>
    public void Toggle()
    {
        if (visible)
        {
            HidePopup();
            return;
        }
        // Clicking the icon while the popup is open first takes focus away (which hides it) and then delivers
        // the click. Without this check that click would open it straight back up.
        if (Environment.TickCount64 - hiddenAt < 350) return;
        ShowPopup();
    }

    public void ShowPopup()
    {
        Build();
        visible = true;
        Show();
        Place();
        Activate();
        glass.StartDrifting();
        Motion.Enter(Body.Children);
        firstButton?.Focus();
    }

    public void HidePopup()
    {
        if (!visible) return;
        visible = false;
        hiddenAt = Environment.TickCount64;
        Hide();
        glass.StopDrifting();
    }

    /// <summary>
    /// Puts the popup in the corner of the screen where the icon is: under the menu bar at the top right on macOS,
    /// above the taskbar at the bottom right on Windows.
    /// </summary>
    private void Place()
    {
        if (this.ScreenUnderPointer() is not { } screen) return;
        var work = screen.WorkingArea;
        var scale = screen.Scaling;
        var margin = (int)(Design.PopupMargin * scale);
        var contentHeight = Bounds.Height > 0 ? Bounds.Height : EstimatedHeight;
        MaxHeight = Math.Max(200, work.Height / scale - 24);
        var width = (int)Math.Ceiling(Width * scale);
        var height = (int)Math.Min(Math.Ceiling(contentHeight * scale), work.Height - 2 * margin);
        var top = OperatingSystem.IsMacOS() ? work.Y + margin : work.Y + work.Height - height - margin;
        var target = new PixelPoint(work.X + work.Width - width - margin, top);
        if (Position != target) Position = target;
    }

    // ---------- Content ----------

    private static IBrush? Brush(string hex) => WindowHelpers.ParseColor(hex) is { } color ? new SolidColorBrush(color) : null;

    /// <summary>Text in the design's ink at one of its three strengths, unless the configuration gives that text its own colour.</summary>
    private TextBlock Text(string text, double size, double strength, IBrush? ownColor = null, bool bold = false, bool selectable = false)
    {
        TextBlock block = selectable ? new SelectableTextBlock() : new TextBlock();
        block.Text = text;
        block.FontSize = size;
        block.FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal;
        block.Foreground = ownColor ?? Glass.Brush(ink, strength);
        block.TextWrapping = TextWrapping.Wrap;
        return block;
    }

    private static PathIcon Drawing(string data, double size, IBrush color) => new() { Data = Geometry.Parse(data), Width = size, Height = size, Foreground = color };

    internal void Build()
    {
        Body.Children.Clear();
        firstButton = null;
        var colors = config.Colors;
        var info = SystemInfo.Collect();

        Body.Children.Add(Header());
        if (updateOffer?.Invoke() is { } offer) Body.Children.Add(UpdateCard(offer));

        if (!string.IsNullOrWhiteSpace(config.CustomHeaderText) || !string.IsNullOrWhiteSpace(config.CustomMessageText))
        {
            var note = new StackPanel { Spacing = 6 };
            if (!string.IsNullOrWhiteSpace(config.CustomHeaderText)) note.Children.Add(Text(config.CustomHeaderText, Design.BodySize, look.TitleOpacity, Brush(colors.SectionData), bold: true, selectable: true));
            if (!string.IsNullOrWhiteSpace(config.CustomMessageText)) note.Children.Add(Text(config.CustomMessageText, Design.BodySize, look.BodyOpacity, Brush(colors.SectionData), selectable: true));
            Body.Children.Add(Glass.Card(look, note));
        }

        if (config.IncludeEnvInfo)
        {
            var about = new StackPanel { Spacing = 10 };
            var caption = Text(Design.Caption(AppSession.AboutHeading), Design.CaptionSize, look.CaptionOpacity, Brush(colors.SectionHeader), bold: true);
            caption.LetterSpacing = Design.CaptionSize * Design.CaptionSpacing / 1000.0;
            AutomationProperties.SetName(caption, AppSession.AboutHeading); // read out as written, not letter by letter
            AutomationProperties.SetHeadingLevel(caption, 2);
            about.Children.Add(caption);

            var grid = new Grid { ColumnSpacing = 14, RowSpacing = 5 };
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
            grid.ColumnDefinitions.Add(new ColumnDefinition(1, GridUnitType.Star));
            foreach (var (label, value) in info.AboutRows())
            {
                var row = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
                var labelBlock = Text(label, Design.BodySize, look.CaptionOpacity, Brush(colors.SectionHeader));
                var valueBlock = Text(value, Design.BodySize, look.TitleOpacity, Brush(colors.SectionData), selectable: true);
                Grid.SetRow(labelBlock, row);
                Grid.SetRow(valueBlock, row);
                Grid.SetColumn(valueBlock, 1);
                grid.Children.Add(labelBlock);
                grid.Children.Add(valueBlock);
            }
            about.Children.Add(grid);
            Body.Children.Add(Glass.Card(look, about));
        }

        // The menu: the ticket button stands alone in the accent colour; the other items share a card.
        foreach (var items in AppSession.PopupGroups(config))
        {
            var buttons = items.Select(CreateItemButton).ToList();
            firstButton ??= buttons[0];
            if (items[0].Type == ActionType.NewTicket)
            {
                Body.Children.Add(buttons[0]);
                continue;
            }
            var group = new StackPanel { Spacing = 2 };
            foreach (var button in buttons) group.Children.Add(button);
            Body.Children.Add(Glass.Card(look, group, padding: 4));
        }

        var footer = Text(AppSession.FooterText(config, info), Design.CaptionSize, look.CaptionOpacity);
        footer.HorizontalAlignment = HorizontalAlignment.Center;
        footer.Margin = new Thickness(0, 2, 0, 0);
        Body.Children.Add(footer);
    }

    /// <summary>The logo (the configured picture, or the brand ring), who this is from, and the monitoring chip.</summary>
    private Grid Header()
    {
        var colors = config.Colors;
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12, Margin = new Thickness(4, 4, 2, 2) };

        Control mark = new Ellipse { Width = 30, Height = 30, StrokeThickness = 4.5, Stroke = Glass.Gradient(Design.Brand) };
        if (resolveFile(config.LogoImage) is { } logo)
        {
            try
            {
                mark = new Image { Source = new Bitmap(logo), MaxHeight = 40, MaxWidth = 132, Stretch = Stretch.Uniform };
            }
            catch (Exception exception)
            {
                Log.Error($"The logo {logo} could not be shown", exception);
            }
        }
        mark.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(mark);

        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        var title = Text(AppSession.PopupTitle(config), Design.TitleSize, look.TitleOpacity, Brush(colors.Header), bold: true);
        AutomationProperties.SetHeadingLevel(title, 1);
        names.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(config.SubHeaderText)) names.Children.Add(Text(config.SubHeaderText, 12, look.CaptionOpacity, Brush(colors.SubHeader)));
        Grid.SetColumn(names, 1);
        header.Children.Add(names);

        if (agentStatus is not null && AppSession.StatusChip(config, agentStatus()) is { } status)
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            chip.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = Glass.Gradient(Design.StatusColors(status.Status)), VerticalAlignment = VerticalAlignment.Center });
            var label = Text(status.Label, Design.CaptionSize, look.BodyOpacity);
            label.TextWrapping = TextWrapping.NoWrap;
            chip.Children.Add(label);
            var pill = new Border
            {
                Child = chip,
                Padding = new Thickness(8, 3, 10, 4),
                CornerRadius = new CornerRadius(11),
                Background = Glass.Brush(Glass.Parse(Design.CardFill), look.CardFillOpacity),
                BorderBrush = Glass.Brush(ink, look.CardEdgeOpacity + 0.02),
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(pill, 2);
            header.Children.Add(pill);
        }
        return header;
    }

    /// <summary>A small drawing for each kind of item, so the list can be scanned by shape as well as by words.</summary>
    private static string IconFor(ActionType type) => type switch
    {
        // speech bubble
        ActionType.NewTicket => "M2,2 H14 V11 H8 L5,14 V11 H2 Z M3.5,3.5 V9.5 H6.5 V10.6 L7.6,9.5 H12.5 V3.5 Z",
        // arrow leaving a box
        ActionType.OpenPortal => "M3,3 H7.5 V4.5 H4.5 V11.5 H11.5 V8.5 H13 V13 H3 Z M9,3 H13 V7 H11.5 V5.6 L8,9.1 L6.9,8 L10.4,4.5 H9 Z",
        // globe
        ActionType.WebLink => "M8,1.5 A6.5,6.5 0 1 0 8,14.5 A6.5,6.5 0 1 0 8,1.5 Z M8,3 A5,5 0 1 1 8,13 A5,5 0 1 1 8,3 Z M2.5,7.4 H13.5 V8.6 H2.5 Z M7.4,2.5 H8.6 V13.5 H7.4 Z",
        // command prompt
        ActionType.LocalCommand => "M2,3 H14 V13 H2 Z M3.5,4.5 V11.5 H12.5 V4.5 Z M4.6,6.3 L5.5,5.5 L8,8 L5.5,10.5 L4.6,9.7 L6.3,8 Z M8.5,9.5 H11.5 V10.5 H8.5 Z",
        // envelope
        _ => "M2,3.5 H14 V12.5 H2 Z M3.5,5.6 V11 H12.5 V5.6 L8,9.2 Z M4.3,5 L8,7.6 L11.7,5 Z",
    };

    /// <summary>The card that says a newer version is out, with the button that installs it.</summary>
    private Border UpdateCard(UpdateOffer offer)
    {
        var panel = new StackPanel { Spacing = 8 };
        var caption = Text(Design.Caption(UpdateText.Heading), Design.CaptionSize, 1, Glass.Brush(Glass.Parse(look.AccentText)), bold: true);
        caption.LetterSpacing = Design.CaptionSize * Design.CaptionSpacing / 1000.0;
        AutomationProperties.SetName(caption, UpdateText.Heading);
        AutomationProperties.SetHeadingLevel(caption, 2);
        panel.Children.Add(caption);
        panel.Children.Add(Text(UpdateText.Ready(offer.Update.Version), Design.BodySize, look.TitleOpacity));
        if (offer.Update.Notes.Length > 0) panel.Children.Add(Text(offer.Update.Notes, Design.BodySize, look.BodyOpacity));
        if (!offer.CanInstall)
        {
            panel.Children.Add(Text(UpdateText.AskSupport, Design.BodySize, look.BodyOpacity));
            return Glass.Card(look, panel);
        }

        var status = Text(offer.Status ?? "", 12, look.BodyOpacity);
        status.IsVisible = offer.Status is not null;
        AutomationProperties.SetLiveSetting(status, Avalonia.Automation.AutomationLiveSetting.Polite);
        var button = new Button
        {
            Content = UpdateText.InstallLabel,
            CornerRadius = new CornerRadius(16), // a pill
            Padding = new Thickness(18, 6, 18, 7),
            MinHeight = 32,
            Margin = new Thickness(0, 2, 0, 0),
            IsEnabled = !offer.Busy,
        };
        button.Classes.Add("accent");
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            status.IsVisible = true;
            var problem = await offer.Install(new Progress<string>(text => status.Text = text));
            // On success the installer closes this app, so getting here with a message means it did not happen.
            if (problem is null) return;
            status.Text = problem;
            button.IsEnabled = true;
        };
        panel.Children.Add(button);
        panel.Children.Add(status);
        return Glass.Card(look, panel);
    }

    private const string Chevron = "M5.2,2.6 L6.3,1.5 L12.8,8 L6.3,14.5 L5.2,13.4 L10.6,8 Z";

    private Button CreateItemButton(MenuItemConfig item)
    {
        var primary = item.Type is ActionType.NewTicket; // the main thing people come here to do

        // Connect2Help-style colour overrides still win where the configuration sets them.
        var ownBackground = Brush(config.Colors.ItemBackground);
        var ownHighlight = Brush(config.Colors.ItemHighlight) ?? ownBackground;
        var ownFont = Brush(config.Colors.ItemFont);
        IBrush rest = ownBackground ?? (primary ? Glass.Brush(Glass.Parse(Design.Coral)) : Brushes.Transparent);
        IBrush over = ownHighlight ?? (primary ? Glass.Brush(Glass.Parse(Design.CoralHover)) : Glass.Brush(ink, look.HoverFillOpacity));
        IBrush down = ownHighlight ?? (primary ? Glass.Brush(Glass.Parse(Design.CoralPressed)) : Glass.Brush(ink, look.PressedFillOpacity));
        IBrush text = ownFont ?? (primary && ownBackground is null ? Glass.Brush(Glass.Parse(Design.OnAccent)) : Glass.Brush(ink, look.TitleOpacity));
        IBrush quiet = ownFont ?? (primary && ownBackground is null ? Glass.Brush(Glass.Parse(Design.OnAccent), 0.7) : Glass.Brush(ink, look.CaptionOpacity));

        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 12 };
        content.Children.Add(Drawing(IconFor(item.Type), 16, primary ? text : quiet));
        var label = new TextBlock
        {
            Text = item.Text,
            FontSize = primary ? 14 : Design.BodySize,
            FontWeight = primary ? FontWeight.SemiBold : FontWeight.Normal,
            Foreground = text,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        var chevron = Drawing(Chevron, 11, quiet);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(chevron);

        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Center,
            MinHeight = primary ? Design.PrimaryHeight : Design.RowHeight,
            Padding = new Thickness(primary ? 16 : 12, 6, 12, 6),
            CornerRadius = new CornerRadius(primary ? Design.CardRadius : Design.CardRadius - 3),
            BorderThickness = new Thickness(0),
            Background = rest,
            Foreground = text,
        };
        AutomationProperties.SetName(button, item.Text);
        // Resting, hover and pressed states all need setting or the theme's own button colours show through.
        button.Resources["ButtonBackground"] = rest;
        button.Resources["ButtonBackgroundPointerOver"] = over;
        button.Resources["ButtonBackgroundPressed"] = down;
        button.Resources["ButtonForeground"] = text;
        button.Resources["ButtonForegroundPointerOver"] = text;
        button.Resources["ButtonForegroundPressed"] = text;
        button.Resources["ButtonBorderBrush"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPointerOver"] = Brushes.Transparent;
        button.Resources["ButtonBorderBrushPressed"] = Brushes.Transparent;

        button.Click += (_, _) => _ = runItem(item);
        return button;
    }
}
