namespace ClearPath.Desktop.Core;

/// <summary>One of the soft lights behind the glass. Positions and sizes are fractions of the window's width.</summary>
/// <param name="Color">Its colour, as #RRGGBB.</param>
/// <param name="X">Where its centre sits across the window, 0 (left) to 1 (right).</param>
/// <param name="Y">Where its centre sits down the window, as a fraction of the window's height.</param>
/// <param name="Size">Its diameter, as a fraction of the window's width.</param>
/// <param name="Strength">How strong the colour is at its centre, 0 to 1. It fades to nothing at the rim.</param>
/// <param name="DriftX">How far it wanders sideways, as a fraction of the window's width.</param>
/// <param name="DriftY">How far it wanders up and down, as a fraction of the window's width.</param>
/// <param name="Seconds">How long one loop of its wandering takes.</param>
public sealed record Orb(string Color, double X, double Y, double Size, double Strength, double DriftX, double DriftY, double Seconds);

/// <summary>
/// The colours and strengths that differ between the dark and the light look. Everything on the glass is drawn in
/// <see cref="Ink"/> at one of the strengths below, so the two looks are the same design in two lights.
/// </summary>
/// <param name="IsLight">True for the light look.</param>
/// <param name="Tint">What the glass is tinted with, as #RRGGBB.</param>
/// <param name="TintOpacity">The popup: thin glass, the desktop shows through blurred.</param>
/// <param name="Luminosity">How much of the desktop's own brightness the glass lets through (Windows).</param>
/// <param name="FormTintOpacity">Windows with fields to fill in are less see-through, so text stays readable over anything behind.</param>
/// <param name="Ink">What text, icons and edges are drawn in.</param>
/// <param name="SheenOpacity">The faint light across the top, like light catching the glass: this strong at the top edge, fading to nothing.</param>
/// <param name="EdgeOpacity">The 1-pixel outline of the popup, in ink.</param>
/// <param name="LightStrength">How bright the drifting lights are, as a share of each light's own strength.</param>
/// <param name="TitleOpacity">Hierarchy comes from size and strength, not colour: titles,</param>
/// <param name="BodyOpacity">body text,</param>
/// <param name="CaptionOpacity">and captions.</param>
/// <param name="CardFillOpacity">A card's fill: white, barely there on dark glass and frosted on light.</param>
/// <param name="CardEdgeOpacity">A card's thin edge, in ink.</param>
/// <param name="HoverFillOpacity">A row under the pointer, in ink.</param>
/// <param name="PressedFillOpacity">A row being pressed, in ink.</param>
/// <param name="AccentText">The accent where it is used for text, dark enough to read on this glass.</param>
public sealed record Palette(
    bool IsLight, string Tint, double TintOpacity, double Luminosity, double FormTintOpacity, string Ink,
    double SheenOpacity, double EdgeOpacity, double LightStrength,
    double TitleOpacity, double BodyOpacity, double CaptionOpacity,
    double CardFillOpacity, double CardEdgeOpacity, double HoverFillOpacity, double PressedFillOpacity, string AccentText);

/// <summary>
/// The look of the app, shared by both editions so the Windows and macOS windows are drawn from the same numbers: a
/// sheet of frosted glass lit from behind by slow soft lights, quiet text at three strengths, glass cards with thin
/// edges, one warm accent, and motion that starts fast and lands softly. It comes dark and light, and follows the
/// system's setting.
/// </summary>
public static class Design
{
    // ---------- Glass, dark and light ----------

    public const string InkOnDark = "#FFFFFF";
    public const string InkOnLight = "#16141F";

    /// <summary>Dark glass: a very dark blue-violet, white ink.</summary>
    public static Palette Dark { get; } = new(
        IsLight: false, Tint: "#12111E", TintOpacity: 0.32, Luminosity: 0.58, FormTintOpacity: 0.72, Ink: InkOnDark,
        SheenOpacity: 0.09, EdgeOpacity: 0.16, LightStrength: 1.0,
        TitleOpacity: 1.0, BodyOpacity: 0.78, CaptionOpacity: 0.52,
        CardFillOpacity: 0.05, CardEdgeOpacity: 0.09, HoverFillOpacity: 0.08, PressedFillOpacity: 0.05, AccentText: Coral);

    /// <summary>Light glass: a pale lavender white, near-black ink, the same lights kept soft.</summary>
    public static Palette Light { get; } = new(
        IsLight: true, Tint: "#F3F1FA", TintOpacity: 0.48, Luminosity: 0.82, FormTintOpacity: 0.80, Ink: InkOnLight,
        SheenOpacity: 0.55, EdgeOpacity: 0.22, LightStrength: 1.0,
        TitleOpacity: 0.94, BodyOpacity: 0.78, CaptionOpacity: 0.62,
        CardFillOpacity: 0.55, CardEdgeOpacity: 0.09, HoverFillOpacity: 0.06, PressedFillOpacity: 0.10, AccentText: "#C2491F");

    public static Palette For(bool light) => light ? Light : Dark;

    /// <summary>
    /// What the configuration's "theme" asks for: true for light, false for dark, null to follow the system. For
    /// trying a look out, the environment variable CLEARPATH_THEME overrides it.
    /// </summary>
    public static bool? FixedLook(AppConfig config) => (Environment.GetEnvironmentVariable("CLEARPATH_THEME") ?? config.Theme).Trim().ToLowerInvariant() switch
    {
        "light" => true,
        "dark" => false,
        _ => null,
    };

    /// <summary>
    /// The look for glass of a colour the configuration asked for: tinted with that colour, as solid as a form's, and
    /// drawn on in whichever ink can be read on it.
    /// </summary>
    public static Palette ForOwnColor(string tint, bool tintIsLight)
    {
        var palette = For(tintIsLight);
        return palette with { Tint = tint, TintOpacity = palette.FormTintOpacity };
    }

    /// <summary>The sheen and the fill of a card are white in both looks; only their strength differs.</summary>
    public const string Sheen = "#FFFFFF";
    public const string CardFill = "#FFFFFF";

    public const double SheenHeight = 110;
    public const double WindowRadius = 8;

    public static IReadOnlyList<Orb> Orbs { get; } =
    [
        new(Coral, 0.08, 0.05, 0.95, 0.34, 0.10, 0.07, 26),
        new(Violet, 0.95, 0.30, 1.05, 0.30, -0.09, 0.10, 34),
        new(Blue, 0.35, 0.98, 1.10, 0.24, 0.12, -0.08, 41),
    ];

    // ---------- Colour ----------

    /// <summary>The one warm accent: the main button, the logo, highlights.</summary>
    public const string Coral = "#FF8A65";
    public const string CoralHover = "#FF9E80";
    public const string CoralPressed = "#F0764F";
    /// <summary>Text and icons on the accent.</summary>
    public const string OnAccent = "#1B1320";

    public const string Violet = "#8B6CFF";
    public const string Blue = "#4F8CFF";
    public const string Teal = "#2DD4BF";
    public const string Amber = "#FBBF24";
    public const string Pink = "#FB7185";

    /// <summary>The brand gradient, used for the logo ring.</summary>
    public static (string From, string To) Brand => (Coral, Violet);

    /// <summary>The colours of a state: calm teal to blue, amber for "look at this", red-pink for "wrong".</summary>
    public static (string From, string To) StatusColors(AgentStatus status) => status switch
    {
        AgentStatus.Normal => (Teal, Blue),
        AgentStatus.Unknown => (Amber, Amber),
        _ => (Pink, Pink),
    };

    // ---------- Text ----------

    public const double TitleSize = 16;
    public const double BodySize = 13;
    public const double CaptionSize = 11;
    /// <summary>Card captions are small capitals spaced out, in thousandths of an em.</summary>
    public const int CaptionSpacing = 90;

    // ---------- Cards and controls ----------

    public const double CardRadius = 10;
    public const double CardPadding = 16;
    public const double CardGap = 10;
    public const double ControlRadius = 6;
    public const double RowHeight = 40;
    public const double PrimaryHeight = 44;

    // ---------- The popup ----------

    public const int PopupWidth = 380;
    /// <summary>The gap between the popup and the edge of the screen it opens from.</summary>
    public const int PopupMargin = 12;
    public const double PopupPadding = 14;

    // ---------- Motion ----------

    /// <summary>The one curve used everywhere, cubic-bezier(0.16, 1, 0.3, 1): a fast start and a long soft landing.</summary>
    public static (double X1, double Y1, double X2, double Y2) Easing => (0.16, 1, 0.3, 1);

    /// <summary>Cards fade in and slide up this far, one after another.</summary>
    public const double EnterSlide = 24;
    public static TimeSpan EnterDuration { get; } = TimeSpan.FromMilliseconds(560);
    public static TimeSpan EnterStagger { get; } = TimeSpan.FromMilliseconds(55);
    public static TimeSpan ExitDuration { get; } = TimeSpan.FromMilliseconds(140);
    public static TimeSpan ResizeDuration { get; } = TimeSpan.FromMilliseconds(380);

    /// <summary>"About this computer" as a card caption: "ABOUT THIS COMPUTER".</summary>
    public static string Caption(string text) => text.ToUpperInvariant();
}
