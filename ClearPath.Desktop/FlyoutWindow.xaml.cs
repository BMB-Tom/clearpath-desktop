using ClearPath.Desktop.Core;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Microsoft.UI.Xaml.Shapes;
using Windows.Graphics;
using Windows.System;
using Windows.UI;

namespace ClearPath.Desktop;

/// <summary>
/// The support popup that opens from the tray icon: who to contact, facts about this computer, and the menu items.
/// It is the equivalent of Connect2Help's popup and takes its text, size and (optionally) colours from the configuration.
/// </summary>
public sealed partial class FlyoutWindow : Window
{
    private const double EstimatedHeight = 420;
    private readonly App app;
    private readonly AppConfig config;
    /// <summary>The look in use (dark glass or light), and the colour everything on it is drawn in.</summary>
    private Palette look = Design.Dark;
    private Color ink;
    private GlassLayer glass = null!;
    private DisplayArea? display;
    private long hiddenAt;
    private bool visible;
    private Button? firstButton;

    internal FlyoutWindow(App app)
    {
        this.app = app;
        config = app.Config;
        InitializeComponent();
        Title = config.AppName;

        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
        presenter.IsResizable = false;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.IsShownInSwitchers = false;

        // Clicking anywhere else dismisses the popup, like any other tray flyout.
        Activated += (_, e) =>
        {
            if (e.WindowActivationState == WindowActivationState.Deactivated) HidePopup();
        };
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, e) =>
        {
            e.Handled = true;
            HidePopup();
        };
        Chrome.KeyboardAccelerators.Add(escape);
        Body.SizeChanged += (_, _) =>
        {
            if (visible) Place();
        };

        Glass.RoundWithoutBorder(this);
        Chrome.CornerRadius = new CornerRadius(Glass.RoundsCorners ? Design.WindowRadius : 0);
        // The glass follows the system's dark or light setting unless the configuration names a background colour;
        // then it is tinted with that, and drawn on in dark or light ink, whichever can be read.
        Chrome.RequestedTheme = WindowHelpers.ParseColor(config.Colors.Background) is { } ownColor ? Glass.IsLight(ownColor) ? ElementTheme.Light : ElementTheme.Dark : Glass.FixedTheme;
        ApplyLook();
        Chrome.ActualThemeChanged += (_, _) =>
        {
            ApplyLook();
            if (!visible) return;
            Build();
            glass.StartDrifting();
        };
        Body.Padding = new Thickness(Design.PopupPadding);
        Body.Spacing = Design.CardGap;
    }

    /// <summary>Makes the glass, its lights and its edge dark or light. The content picks the look up when it is next built.</summary>
    private void ApplyLook()
    {
        var light = Chrome.ActualTheme == ElementTheme.Light;
        look = string.IsNullOrWhiteSpace(config.Colors.Background) || WindowHelpers.ParseColor(config.Colors.Background) is null
            ? Design.For(light)
            : Design.ForOwnColor(config.Colors.Background, light);
        ink = Glass.Ink(look);
        SystemBackdrop = new GlassBackdrop(look, look.TintOpacity);
        Glass.UseDarkFrame(this, !look.IsLight);
        Chrome.BorderBrush = Brush(config.Colors.Border) ?? Glass.Brush(ink, look.EdgeOpacity);
        var layers = ((Grid)Chrome.Child).Children;
        if (glass is not null)
        {
            glass.StopDrifting();
            layers.Remove(glass);
        }
        glass = new GlassLayer(look);
        layers.Insert(0, glass);
    }

    /// <summary>A tray click: opens the popup, or closes it if it is open.</summary>
    public void Toggle()
    {
        if (visible)
        {
            HidePopup();
            return;
        }
        // Clicking the tray icon while the popup is open first takes focus away (which hides it) and then delivers
        // the click. Without this check that click would open it straight back up.
        if (Environment.TickCount64 - hiddenAt < 350) return;
        ShowPopup();
    }

    public void ShowPopup()
    {
        Build();
        display = WindowHelpers.DisplayUnderCursor();
        visible = true;
        Place();
        this.BringToFront();
        glass.StartDrifting();
        Motion.Enter(Body.Children);
        firstButton?.Focus(FocusState.Programmatic);
    }

    /// <summary>Builds the content again when something it shows has changed while it is open (a newer version was found).</summary>
    public void Refresh()
    {
        if (visible) Build(); // the size follows by itself; a hidden popup is built when it is next shown
    }

    public void HidePopup()
    {
        if (!visible) return;
        visible = false;
        hiddenAt = Environment.TickCount64;
        AppWindow.Hide();
        glass.StopDrifting();
    }

    /// <summary>Sizes the window to its content and puts it in the bottom-right corner of the work area.</summary>
    private void Place()
    {
        var work = (display ?? WindowHelpers.DisplayUnderCursor()).WorkArea;
        if (AppWindow.Position.X < work.X || AppWindow.Position.X > work.X + work.Width) AppWindow.Move(new PointInt32(work.X, work.Y));
        var scale = this.Scale();
        var margin = (int)(Design.PopupMargin * scale);
        var contentHeight = Body.ActualHeight > 0 ? Body.ActualHeight + 2 : EstimatedHeight;
        var width = (int)Math.Ceiling(AppSession.PopupWidth(config) * scale);
        var height = (int)Math.Min(Math.Ceiling(contentHeight * scale), work.Height - 2 * margin);
        var target = new RectInt32(work.X + work.Width - width - margin, work.Y + work.Height - height - margin, width, height);
        var current = AppWindow.Position;
        var size = AppWindow.Size;
        if (current.X != target.X || current.Y != target.Y || size.Width != target.Width || size.Height != target.Height) AppWindow.MoveAndResize(target);
    }

    // ---------- Content ----------

    private Brush? Brush(string hex) => WindowHelpers.ParseColor(hex) is { } color ? new SolidColorBrush(color) : null;

    /// <summary>Text in the design's ink at one of its three strengths, unless the configuration gives that text its own colour.</summary>
    private TextBlock Text(string text, double size, double strength, Brush? ownColor = null, bool bold = false, bool selectable = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = ownColor ?? Glass.Brush(ink, strength),
        TextWrapping = TextWrapping.Wrap,
        IsTextSelectionEnabled = selectable,
    };

    private static FontIcon Icon(int glyph, double size, Brush color) => new() { Glyph = char.ConvertFromUtf32(glyph), FontSize = size, Foreground = color };

    private void Build()
    {
        Body.Children.Clear();
        firstButton = null;
        var colors = config.Colors;
        var info = SystemInfo.Collect();

        Body.Children.Add(Header());
        if (app.Session.UpdateOffer is { } offer) Body.Children.Add(UpdateCard(offer));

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
            caption.CharacterSpacing = Design.CaptionSpacing;
            AutomationProperties.SetName(caption, AppSession.AboutHeading); // read out as written, not letter by letter
            AutomationProperties.SetHeadingLevel(caption, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
            about.Children.Add(caption);

            var grid = new Grid { ColumnSpacing = 14, RowSpacing = 5 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            foreach (var (label, value) in info.AboutRows())
            {
                var row = grid.RowDefinitions.Count;
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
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
        var header = new Grid { ColumnSpacing = 12, Margin = new Thickness(4, 4, 2, 2) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        FrameworkElement mark = app.Session.ResolveFile(config.LogoImage) is { } logo
            ? new Image { Source = new BitmapImage(new Uri(logo)), MaxHeight = 40, MaxWidth = 132, Stretch = Stretch.Uniform }
            : new Ellipse { Width = 30, Height = 30, StrokeThickness = 4.5, Stroke = Glass.Gradient(Design.Brand) };
        mark.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(mark);

        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 1 };
        var title = Text(AppSession.PopupTitle(config), Design.TitleSize, look.TitleOpacity, Brush(colors.Header), bold: true);
        AutomationProperties.SetHeadingLevel(title, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level1);
        names.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(config.SubHeaderText)) names.Children.Add(Text(config.SubHeaderText, 12, look.CaptionOpacity, Brush(colors.SubHeader)));
        Grid.SetColumn(names, 1);
        header.Children.Add(names);

        if (app.Session.StatusChip() is { } status)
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

    /// <summary>The card that says a newer version is out, with the button that installs it.</summary>
    private Border UpdateCard(UpdateOffer offer)
    {
        var panel = new StackPanel { Spacing = 8 };
        var caption = Text(Design.Caption(UpdateText.Heading), Design.CaptionSize, 1, Glass.Brush(Glass.Parse(look.AccentText)), bold: true);
        caption.CharacterSpacing = Design.CaptionSpacing;
        AutomationProperties.SetName(caption, UpdateText.Heading);
        AutomationProperties.SetHeadingLevel(caption, Microsoft.UI.Xaml.Automation.Peers.AutomationHeadingLevel.Level2);
        panel.Children.Add(caption);
        panel.Children.Add(Text(UpdateText.Ready(offer.Update.Version), Design.BodySize, look.TitleOpacity));
        if (offer.Update.Notes.Length > 0) panel.Children.Add(Text(offer.Update.Notes, Design.BodySize, look.BodyOpacity));
        if (!offer.CanInstall)
        {
            panel.Children.Add(Text(UpdateText.AskSupport, Design.BodySize, look.BodyOpacity));
            return Glass.Card(look, panel);
        }

        var status = Text(offer.Status ?? "", 12, look.BodyOpacity);
        status.Visibility = offer.Status is null ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetLiveSetting(status, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        var button = new Button
        {
            Content = UpdateText.InstallLabel,
            Style = (Style)Application.Current.Resources["AccentButtonStyle"],
            CornerRadius = new CornerRadius(16), // a pill
            Padding = new Thickness(18, 6, 18, 7),
            MinHeight = 32,
            Margin = new Thickness(0, 2, 0, 0),
            IsEnabled = !offer.Busy,
        };
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            status.Visibility = Visibility.Visible;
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

    private Button CreateItemButton(MenuItemConfig item)
    {
        var glyph = item.Type switch
        {
            ActionType.NewTicket => 0xE8F2,     // comment
            ActionType.OpenPortal => 0xE8A7,    // open in new window
            ActionType.WebLink => 0xE774,       // globe
            ActionType.LocalCommand => 0xE756,  // command prompt
            _ => 0xE715,                        // mail
        };
        var primary = item.Type is ActionType.NewTicket; // the main thing people come here to do

        // Connect2Help-style colour overrides still win where the configuration sets them.
        var ownBackground = Brush(config.Colors.ItemBackground);
        var ownHighlight = Brush(config.Colors.ItemHighlight) ?? ownBackground;
        var ownFont = Brush(config.Colors.ItemFont);
        Brush rest = ownBackground ?? (primary ? Glass.Brush(Glass.Parse(Design.Coral)) : new SolidColorBrush(Colors.Transparent));
        Brush over = ownHighlight ?? (primary ? Glass.Brush(Glass.Parse(Design.CoralHover)) : Glass.Brush(ink, look.HoverFillOpacity));
        Brush down = ownHighlight ?? (primary ? Glass.Brush(Glass.Parse(Design.CoralPressed)) : Glass.Brush(ink, look.PressedFillOpacity));
        Brush text = ownFont ?? (primary && ownBackground is null ? Glass.Brush(Glass.Parse(Design.OnAccent)) : Glass.Brush(ink, look.TitleOpacity));
        Brush quiet = ownFont ?? (primary && ownBackground is null ? Glass.Brush(Glass.Parse(Design.OnAccent), 0.7) : Glass.Brush(ink, look.CaptionOpacity));

        var content = new Grid { ColumnSpacing = 12 };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        content.Children.Add(Icon(glyph, 16, primary ? text : quiet));
        var label = new TextBlock
        {
            Text = item.Text,
            FontSize = primary ? 14 : Design.BodySize,
            FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal,
            Foreground = text,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(label, 1);
        content.Children.Add(label);
        var chevron = Icon(0xE76C, 11, quiet);
        Grid.SetColumn(chevron, 2);
        content.Children.Add(chevron);

        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            MinHeight = primary ? Design.PrimaryHeight : Design.RowHeight,
            Padding = new Thickness(primary ? 16 : 12, 6, 12, 6),
            CornerRadius = new CornerRadius(primary ? Design.CardRadius : Design.CardRadius - 3),
            BorderThickness = new Thickness(0),
            Background = rest,
            Foreground = text,
        };
        AutomationProperties.SetName(button, item.Text);
        // Resting, hover and pressed states all need setting or the theme's own button colours show through.
        var clear = new SolidColorBrush(Colors.Transparent);
        button.Resources["ButtonBackground"] = rest;
        button.Resources["ButtonBackgroundPointerOver"] = over;
        button.Resources["ButtonBackgroundPressed"] = down;
        button.Resources["ButtonForeground"] = text;
        button.Resources["ButtonForegroundPointerOver"] = text;
        button.Resources["ButtonForegroundPressed"] = text;
        button.Resources["ButtonBorderBrush"] = clear;
        button.Resources["ButtonBorderBrushPointerOver"] = clear;
        button.Resources["ButtonBorderBrushPressed"] = clear;

        button.Click += (_, _) => app.HandleItem(item);
        return button;
    }
}
