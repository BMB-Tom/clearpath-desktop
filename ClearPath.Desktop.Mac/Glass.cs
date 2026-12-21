using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using ClearPath.Desktop.Core;
using Design = ClearPath.Desktop.Core.Design;

namespace ClearPath.Desktop;

/// <summary>
/// What lies between the glass and a window's content: the soft lights that drift slowly behind everything, and the
/// faint sheen across the top. Purely decoration: it takes no clicks.
/// </summary>
internal sealed class GlassLayer : Panel
{
    private readonly Canvas lights = new() { ClipToBounds = true };
    private readonly List<(Ellipse Shape, Orb Orb)> orbs = [];
    private CancellationTokenSource? drifting;

    /// <param name="strength">How bright the lights are: 1 for the popup, less behind a form so its text stays easy to read.</param>
    public GlassLayer(Palette look, double strength = 1.0)
    {
        strength *= look.LightStrength;
        var sheenColor = Glass.Parse(Design.Sheen);
        IsHitTestVisible = false;
        ClipToBounds = true;
        foreach (var orb in Design.Orbs)
        {
            var color = Glass.Parse(orb.Color);
            var brush = new RadialGradientBrush();
            // A few stops shape the fall-off so the light has no visible rim.
            brush.GradientStops.Add(new GradientStop(Glass.WithOpacity(color, orb.Strength * strength), 0));
            brush.GradientStops.Add(new GradientStop(Glass.WithOpacity(color, orb.Strength * strength * 0.45), 0.45));
            brush.GradientStops.Add(new GradientStop(Glass.WithOpacity(color, 0), 1));
            var shape = new Ellipse { Fill = brush, RenderTransform = new TranslateTransform() };
            orbs.Add((shape, orb));
            lights.Children.Add(shape);
        }
        Children.Add(lights);

        var sheen = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative) };
        sheen.GradientStops.Add(new GradientStop(Glass.WithOpacity(sheenColor, look.SheenOpacity), 0));
        sheen.GradientStops.Add(new GradientStop(Glass.WithOpacity(sheenColor, 0), 1));
        Children.Add(new Border { Background = sheen, Height = Design.SheenHeight, VerticalAlignment = VerticalAlignment.Top });
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        foreach (var (shape, orb) in orbs)
        {
            var size = orb.Size * finalSize.Width;
            shape.Width = size;
            shape.Height = size;
            Canvas.SetLeft(shape, orb.X * finalSize.Width - size / 2);
            Canvas.SetTop(shape, orb.Y * finalSize.Height - size / 2);
        }
        return base.ArrangeOverride(finalSize);
    }

    /// <summary>Sets the lights wandering, each in its own slow endless loop. Only their position is animated, never layout.</summary>
    public void StartDrifting()
    {
        if (drifting is not null) return;
        drifting = new CancellationTokenSource();
        var width = Bounds.Width > 0 ? Bounds.Width : Design.PopupWidth;
        foreach (var (shape, orb) in orbs)
        {
            var farX = orb.DriftX * width;
            var farY = orb.DriftY * width;
            var drift = new Animation
            {
                Duration = TimeSpan.FromSeconds(orb.Seconds),
                IterationCount = IterationCount.Infinite,
                Easing = new SineEaseInOut(),
                Children =
                {
                    Glass.Frame(0, 0, 0),
                    Glass.Frame(0.33, farX, farY),
                    Glass.Frame(0.66, -farX * 0.6, farY * 0.5),
                    Glass.Frame(1, 0, 0),
                },
            };
            _ = drift.RunAsync(shape, drifting.Token);
        }
    }

    /// <summary>Stops the lights, so a hidden window costs nothing.</summary>
    public void StopDrifting()
    {
        drifting?.Cancel();
        drifting?.Dispose();
        drifting = null;
    }
}

/// <summary>The design's motion: one easing curve, and cards that fade in and slide up one after another.</summary>
internal static class Motion
{
    public static Easing Easing
    {
        get
        {
            var (x1, y1, x2, y2) = Design.Easing;
            return new SplineEasing(x1, y1, x2, y2);
        }
    }

    /// <summary>Brings a window's cards in: each fades in and rises into place, a moment after the one before it.</summary>
    public static void Enter(IEnumerable<Control> cards)
    {
        var index = 0;
        foreach (var card in cards)
        {
            card.RenderTransform = new TranslateTransform();
            var enter = new Animation
            {
                Duration = Design.EnterDuration,
                Delay = Design.EnterStagger * index++,
                Easing = Easing,
                // Before its turn comes a card is held at the first frame (invisible), and it stays at the last.
                FillMode = FillMode.Both,
                Children =
                {
                    new KeyFrame { Cue = new Cue(0), Setters = { new Setter(Visual.OpacityProperty, 0.0), new Setter(TranslateTransform.YProperty, Design.EnterSlide) } },
                    new KeyFrame { Cue = new Cue(1), Setters = { new Setter(Visual.OpacityProperty, 1.0), new Setter(TranslateTransform.YProperty, 0.0) } },
                },
            };
            _ = enter.RunAsync(card);
        }
    }
}

/// <summary>The design's brushes and small building blocks for the macOS edition.</summary>
internal static class Glass
{
    /// <summary>
    /// How solid the glass is. Avalonia's acrylic takes one figure where Windows takes two, so these are chosen to
    /// look like the Windows edition's glass rather than copied from <see cref="Design"/>. Not yet seen on a Mac.
    /// </summary>
    public const double PopupMaterialOpacity = 0.62;
    public const double FormMaterialOpacity = 0.86;
    /// <summary>Where the system gives a see-through window but no blur, the glass is made nearly solid so text can be read.</summary>
    public const double UnblurredMaterialOpacity = 0.96;

    /// <summary>The strip at the top of a window that holds its title and, on a Mac, the three window buttons.</summary>
    public const double TitleBarHeight = 28;

    /// <summary>The look for a window in this theme: dark glass or light.</summary>
    public static Palette LookFor(ThemeVariant theme) => Design.For(theme != ThemeVariant.Dark);

    /// <summary>What text, icons and edges are drawn in on this glass.</summary>
    public static Color Ink(Palette look) => Parse(look.Ink);

    public static Color Parse(string hex) => WindowHelpers.ParseColor(hex) ?? Colors.Transparent;

    public static Color WithOpacity(Color color, double opacity) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255), color.R, color.G, color.B);

    public static SolidColorBrush Brush(Color color, double opacity = 1) => new(WithOpacity(color, opacity));

    public static LinearGradientBrush Gradient((string From, string To) colors)
    {
        var brush = new LinearGradientBrush { StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative), EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative) };
        brush.GradientStops.Add(new GradientStop(Parse(colors.From), 0));
        brush.GradientStops.Add(new GradientStop(Parse(colors.To), 1));
        return brush;
    }

    /// <summary>Light text on a dark background and the reverse, so a colour the configuration asks for stays readable.</summary>
    public static bool IsLight(Color color) => (0.299 * color.R + 0.587 * color.G + 0.114 * color.B) / 255 > 0.5;

    /// <summary>A glass card: a faint fill, a thin edge, generous rounding.</summary>
    public static Border Card(Palette look, Control content, double? padding = null) => new()
    {
        Background = Brush(Parse(Design.CardFill), look.CardFillOpacity),
        BorderBrush = Brush(Ink(look), look.CardEdgeOpacity),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(Design.CardRadius),
        Padding = new Thickness(padding ?? Design.CardPadding),
        Child = content,
    };

    public static KeyFrame Frame(double cue, double x, double y) => new()
    {
        Cue = new Cue(cue),
        Setters = { new Setter(TranslateTransform.XProperty, x), new Setter(TranslateTransform.YProperty, y) },
    };

    /// <summary>The frosted sheet itself: the system's blur of whatever is behind the window, tinted.</summary>
    public static ExperimentalAcrylicBorder Sheet(Color tint, double materialOpacity, double radius = 0) => new()
    {
        CornerRadius = new CornerRadius(radius),
        Material = new ExperimentalAcrylicMaterial
        {
            BackgroundSource = AcrylicBackgroundSource.Digger,
            TintColor = tint,
            TintOpacity = 1,
            MaterialOpacity = materialOpacity,
            FallbackColor = tint,
        },
    };

    /// <summary>
    /// Makes the sheet match what the system actually gave the window: blurred glass where it can, nearly solid where
    /// the window is see-through without blur, and plain solid where it is not see-through at all.
    /// </summary>
    public static void Settle(Window window, ExperimentalAcrylicBorder sheet, double materialOpacity)
    {
        void Apply()
        {
            var level = window.ActualTransparencyLevel;
            var blurred = level == WindowTransparencyLevel.AcrylicBlur || level == WindowTransparencyLevel.Blur || level == WindowTransparencyLevel.Mica;
            if (sheet.Material is { } material) material.MaterialOpacity = blurred ? materialOpacity : level == WindowTransparencyLevel.Transparent ? UnblurredMaterialOpacity : 1;
        }
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == TopLevel.ActualTransparencyLevelProperty) Apply();
        };
        Apply();
    }

    /// <summary>
    /// Turns an ordinary window (a form) into glass: the tinted sheet, the lights and sheen behind its content, and
    /// the content carried up under the title bar with the window's title drawn quietly at the top. The window's own
    /// layout is left alone; it is set down on the glass as it is.
    /// </summary>
    public static void Dress(Window window)
    {
        if (window.Content is not Control content) return;
        window.Content = null;
        // The content keeps its own margins and moves down to make room for the title.
        content.Margin = new Thickness(content.Margin.Left, content.Margin.Top + TitleBarHeight, content.Margin.Right, content.Margin.Bottom);

        var title = new TextBlock
        {
            Text = window.Title,
            FontSize = 12,
            // Centred, as a Mac window's title is, and clear of the window buttons at either end.
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(84, 6, 84, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            IsHitTestVisible = false,
        };
        title.Classes.Add("windowTitle");
        Avalonia.Automation.AutomationProperties.SetAccessibilityView(title, Avalonia.Automation.AccessibilityView.Raw);
        var sheet = Sheet(Colors.Transparent, FormMaterialOpacity);
        var shell = new Panel();
        shell.Children.Add(sheet);
        shell.Children.Add(title);
        shell.Children.Add(content);
        window.Content = shell;

        window.Background = Brushes.Transparent;
        // Blur if the system has it; a form is never left merely see-through, which could not be read.
        window.TransparencyLevelHint = [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None];
        window.ExtendClientAreaToDecorationsHint = true;
        Settle(window, sheet, FormMaterialOpacity);

        // Dark glass or light, whichever the system (or the configuration) asks for; and again whenever that changes.
        GlassLayer? layer = null;
        void Apply()
        {
            var look = LookFor(window.ActualThemeVariant);
            Tint(sheet, Parse(look.Tint));
            layer?.StopDrifting();
            if (layer is not null) shell.Children.Remove(layer);
            // Fainter lights than the popup's, so nothing competes with the fields.
            layer = new GlassLayer(look, strength: 0.55);
            shell.Children.Insert(1, layer);
            if (window.IsVisible) layer.StartDrifting();
            title.Foreground = Brush(Ink(look), look.CaptionOpacity);
        }
        Apply();
        window.ActualThemeVariantChanged += (_, _) => Apply();

        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.TitleProperty) title.Text = window.Title;
        };
        window.Opened += (_, _) => layer?.StartDrifting();
        window.Closed += (_, _) => layer?.StopDrifting();
    }

    /// <summary>Gives the sheet another tint, keeping how solid it is.</summary>
    public static void Tint(ExperimentalAcrylicBorder sheet, Color tint)
    {
        if (sheet.Material is not { } material) return;
        material.TintColor = tint;
        material.FallbackColor = tint;
    }
}
