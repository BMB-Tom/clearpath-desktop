using System.Numerics;
using System.Runtime.InteropServices;
using ClearPath.Desktop.Core;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace ClearPath.Desktop;

/// <summary>
/// The frosted glass a window is made of: Windows' thin acrylic with the design's tint, so the desktop shows
/// through blurred. It stays glass when the window is not the active one.
/// </summary>
internal sealed class GlassBackdrop(Palette look, double tintOpacity) : SystemBackdrop
{
    private readonly Color tint = Glass.Parse(look.Tint);

    private DesktopAcrylicController? controller;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        if (!DesktopAcrylicController.IsSupported()) return;
        controller = new DesktopAcrylicController
        {
            Kind = DesktopAcrylicKind.Thin,
            TintColor = tint,
            TintOpacity = (float)tintOpacity,
            LuminosityOpacity = (float)look.Luminosity,
            // Shown instead of glass where Windows has transparency turned off (a setting, battery saver, remote sessions).
            FallbackColor = tint,
        };
        controller.AddSystemBackdropTarget(connectedTarget);
        controller.SetSystemBackdropConfiguration(new SystemBackdropConfiguration { IsInputActive = true, Theme = look.IsLight ? SystemBackdropTheme.Light : SystemBackdropTheme.Dark });
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        controller?.RemoveSystemBackdropTarget(disconnectedTarget);
        controller?.Dispose();
        controller = null;
    }
}

/// <summary>
/// What lies between the glass and a window's content: the soft lights that drift slowly behind everything, and the
/// faint sheen across the top. Purely decoration: it takes no clicks and is hidden from screen readers.
/// </summary>
internal sealed class GlassLayer : Grid
{
    private readonly Canvas lights = new();
    private readonly List<(Ellipse Shape, Orb Orb)> orbs = [];
    private bool drifting;

    /// <param name="strength">How bright the lights are: 1 for the popup, less behind a form so its text stays easy to read.</param>
    public GlassLayer(Palette look, double strength = 1.0)
    {
        strength *= look.LightStrength;
        var sheenColor = Glass.Parse(Design.Sheen);
        IsHitTestVisible = false;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(this, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        foreach (var orb in Design.Orbs)
        {
            var color = WindowHelpers.ParseColor(orb.Color) ?? Colors.Transparent;
            var brush = new RadialGradientBrush { Center = new Windows.Foundation.Point(0.5, 0.5), RadiusX = 0.5, RadiusY = 0.5 };
            // A few stops shape the fall-off so the light has no visible rim.
            brush.GradientStops.Add(new GradientStop { Offset = 0, Color = Glass.WithOpacity(color, orb.Strength * strength) });
            brush.GradientStops.Add(new GradientStop { Offset = 0.45, Color = Glass.WithOpacity(color, orb.Strength * strength * 0.45) });
            brush.GradientStops.Add(new GradientStop { Offset = 1, Color = Glass.WithOpacity(color, 0) });
            var shape = new Ellipse { Fill = brush };
            ElementCompositionPreview.SetIsTranslationEnabled(shape, true);
            orbs.Add((shape, orb));
            lights.Children.Add(shape);
        }
        Children.Add(lights);

        var sheen = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        sheen.GradientStops.Add(new GradientStop { Offset = 0, Color = Glass.WithOpacity(sheenColor, look.SheenOpacity) });
        sheen.GradientStops.Add(new GradientStop { Offset = 1, Color = Glass.WithOpacity(sheenColor, 0) });
        Children.Add(new Rectangle { Fill = sheen, Height = Design.SheenHeight, VerticalAlignment = VerticalAlignment.Top });

        SizeChanged += (_, e) => Arrange(e.NewSize.Width, e.NewSize.Height);
        Unloaded += (_, _) => StopDrifting();
    }

    private void Arrange(double width, double height)
    {
        if (width <= 0 || height <= 0) return;
        foreach (var (shape, orb) in orbs)
        {
            var size = orb.Size * width;
            shape.Width = size;
            shape.Height = size;
            Canvas.SetLeft(shape, orb.X * width - size / 2);
            Canvas.SetTop(shape, orb.Y * height - size / 2);
        }
        if (drifting) StartDrifting(restart: true);
    }

    /// <summary>Sets the lights wandering, each in its own slow endless loop. Runs on the compositor, not the UI thread.</summary>
    public void StartDrifting(bool restart = false)
    {
        if ((drifting && !restart) || !Motion.Enabled) return;
        drifting = true;
        var width = ActualWidth > 0 ? ActualWidth : Design.PopupWidth;
        foreach (var (shape, orb) in orbs)
        {
            var visual = ElementCompositionPreview.GetElementVisual(shape);
            var compositor = visual.Compositor;
            var sway = compositor.CreateCubicBezierEasingFunction(new Vector2(0.45f, 0f), new Vector2(0.55f, 1f));
            var far = new Vector3((float)(orb.DriftX * width), (float)(orb.DriftY * width), 0);
            var drift = compositor.CreateVector3KeyFrameAnimation();
            drift.InsertKeyFrame(0f, Vector3.Zero);
            drift.InsertKeyFrame(0.33f, far, sway);
            drift.InsertKeyFrame(0.66f, new Vector3(-far.X * 0.6f, far.Y * 0.5f, 0), sway);
            drift.InsertKeyFrame(1f, Vector3.Zero, sway);
            drift.Duration = TimeSpan.FromSeconds(orb.Seconds);
            drift.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Translation", drift);
        }
    }

    /// <summary>Stops the lights, so a hidden window costs nothing.</summary>
    public void StopDrifting()
    {
        if (!drifting) return;
        drifting = false;
        foreach (var (shape, _) in orbs) ElementCompositionPreview.GetElementVisual(shape).StopAnimation("Translation");
    }
}

/// <summary>The design's motion: one easing curve, and cards that fade in and slide up one after another.</summary>
internal static class Motion
{
    private static readonly UISettings Settings = new();

    /// <summary>False when the person has turned animations off in Windows; then everything simply appears.</summary>
    public static bool Enabled => Settings.AnimationsEnabled;

    public static CompositionEasingFunction Easing(Compositor compositor)
    {
        var (x1, y1, x2, y2) = Design.Easing;
        return compositor.CreateCubicBezierEasingFunction(new Vector2((float)x1, (float)y1), new Vector2((float)x2, (float)y2));
    }

    /// <summary>Brings a window's cards in: each fades in and rises into place, a moment after the one before it.</summary>
    public static void Enter(IEnumerable<UIElement> cards)
    {
        if (!Enabled) return;
        var index = 0;
        foreach (var card in cards)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(card, true);
            var visual = ElementCompositionPreview.GetElementVisual(card);
            var compositor = visual.Compositor;
            var easing = Easing(compositor);
            var delay = Design.EnterStagger * index++;

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(1f, 1f, easing);
            fade.Duration = Design.EnterDuration;
            fade.DelayTime = delay;
            fade.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            var rise = compositor.CreateVector3KeyFrameAnimation();
            rise.InsertKeyFrame(0f, new Vector3(0, (float)Design.EnterSlide, 0));
            rise.InsertKeyFrame(1f, Vector3.Zero, easing);
            rise.Duration = Design.EnterDuration;
            rise.DelayTime = delay;
            rise.DelayBehavior = AnimationDelayBehavior.SetInitialValueBeforeDelay;

            visual.StartAnimation("Opacity", fade);
            visual.StartAnimation("Translation", rise);
        }
    }
}

/// <summary>The design's brushes and small building blocks for the Windows edition.</summary>
internal static class Glass
{
    /// <summary>Set at start from the configuration: Dark or Light to keep every window in one look, Default to follow Windows.</summary>
    public static ElementTheme FixedTheme { get; set; } = ElementTheme.Default;

    /// <summary>The look for a window that follows the system: dark glass or light.</summary>
    public static Palette LookFor(ElementTheme theme) => Design.For(theme == ElementTheme.Light);

    /// <summary>What text, icons and edges are drawn in on this glass.</summary>
    public static Color Ink(Palette look) => Parse(look.Ink);

    public static Color WithOpacity(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), color.R, color.G, color.B);

    public static Color Parse(string hex) => WindowHelpers.ParseColor(hex) ?? Colors.Transparent;

    public static SolidColorBrush Brush(Color color, double opacity = 1) => new(WithOpacity(color, opacity));

    public static LinearGradientBrush Gradient((string From, string To) colors, bool diagonal = true)
    {
        var brush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(1, diagonal ? 1 : 0) };
        brush.GradientStops.Add(new GradientStop { Offset = 0, Color = Parse(colors.From) });
        brush.GradientStops.Add(new GradientStop { Offset = 1, Color = Parse(colors.To) });
        return brush;
    }

    /// <summary>Light text on a dark background and the reverse, so a colour the configuration asks for stays readable.</summary>
    public static bool IsLight(Color color) => (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255 > 0.5;

    /// <summary>A glass card: a faint fill, a thin edge, generous rounding.</summary>
    public static Border Card(Palette look, UIElement content, double? padding = null) => new()
    {
        Background = Brush(Parse(Design.CardFill), look.CardFillOpacity),
        BorderBrush = Brush(Ink(look), look.CardEdgeOpacity),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(Design.CardRadius),
        Padding = new Thickness(padding ?? Design.CardPadding),
        Child = content,
    };

    // ---------- The window itself ----------

    /// <summary>The strip at the top of a window that holds its title and the close button.</summary>
    private const double TitleBarHeight = 32;

    /// <summary>
    /// Turns an ordinary window (a form) into glass: the tinted backdrop, the lights and sheen behind its content,
    /// and the content carried up to the top edge with the window's title drawn quietly in the corner. The window's
    /// own layout is left alone; it is set down on the glass as it is.
    /// </summary>
    public static void Dress(Window window)
    {
        if (window.Content is not FrameworkElement content) return;
        window.Content = null;
        if (content is Panel panel) panel.Background = null; // the window's own page colour would hide the glass
        content.Margin = new Thickness(0, TitleBarHeight, 0, 0);

        var title = new TextBlock
        {
            Text = window.Title,
            FontSize = 12,
            Margin = new Thickness(16, 8, 150, 0),
            VerticalAlignment = VerticalAlignment.Top,
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(title, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var shell = new Grid { RequestedTheme = FixedTheme };
        shell.Children.Add(title);
        shell.Children.Add(content);
        window.Content = shell;
        window.ExtendsContentIntoTitleBar = true;

        // Dark glass or light, whichever the system is set to; and again whenever that setting changes.
        GlassLayer? layer = null;
        var shown = false;
        void Apply()
        {
            var look = LookFor(shell.ActualTheme);
            var ink = Ink(look);
            layer?.StopDrifting();
            if (layer is not null) shell.Children.Remove(layer);
            // Fainter lights than the popup's, so nothing competes with the fields.
            layer = new GlassLayer(look, strength: 0.55);
            shell.Children.Insert(0, layer);
            if (shown) layer.StartDrifting();
            title.Foreground = Brush(ink, look.CaptionOpacity);
            window.SystemBackdrop = new GlassBackdrop(look, look.FormTintOpacity);
            UseDarkFrame(window, !look.IsLight);
            var bar = window.AppWindow.TitleBar;
            bar.ButtonBackgroundColor = Colors.Transparent;
            bar.ButtonInactiveBackgroundColor = Colors.Transparent;
            bar.ButtonForegroundColor = ink;
            bar.ButtonInactiveForegroundColor = WithOpacity(ink, look.CaptionOpacity);
            bar.ButtonHoverBackgroundColor = WithOpacity(ink, look.HoverFillOpacity);
            bar.ButtonHoverForegroundColor = ink;
            bar.ButtonPressedBackgroundColor = WithOpacity(ink, look.PressedFillOpacity);
            bar.ButtonPressedForegroundColor = ink;
        }
        Apply();
        shell.ActualThemeChanged += (_, _) => Apply();
        shell.Loaded += (_, _) =>
        {
            shown = true;
            layer?.StartDrifting();
        };
        window.Closed += (_, _) => layer?.StopDrifting();
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_ROUND = 2;
    private const uint DWMWA_COLOR_NONE = 0xFFFFFFFE;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref uint value, int size);

    /// <summary>Windows 11 rounds a window's corners; Windows 10 cannot, and there the outline stays square to match.</summary>
    public static bool RoundsCorners => Environment.OSVersion.Version.Build >= 22000;

    /// <summary>Rounded corners and no system outline, for the popup, which draws its own thin edge.</summary>
    public static void RoundWithoutBorder(Window window)
    {
        if (!RoundsCorners) return;
        var handle = window.Handle();
        uint round = DWMWCP_ROUND;
        _ = DwmSetWindowAttribute(handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(uint));
        var none = DWMWA_COLOR_NONE;
        _ = DwmSetWindowAttribute(handle, DWMWA_BORDER_COLOR, ref none, sizeof(uint));
    }

    /// <summary>Tells Windows whether the window is dark, so the parts it draws itself (menus, the outline) match.</summary>
    public static void UseDarkFrame(Window window, bool isDark)
    {
        uint dark = isDark ? 1u : 0u;
        _ = DwmSetWindowAttribute(window.Handle(), DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(uint));
    }
}
