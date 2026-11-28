using System;
using System.Collections.Generic;
using System.Windows.Media;
using Color = System.Windows.Media.Color;

namespace ProxyDoctor.Desktop.Design;

public enum ThemeKind
{
    Light,
    Dark
}

/// <summary>
/// The semantic colour roles of the CAB desktop app. The order here is the order the token
/// verification switch prints, and <see cref="Tokens.Key"/> maps each role onto the resource key
/// used by Themes/Tokens.Light.xaml and Themes/Tokens.Dark.xaml.
/// </summary>
public enum Token
{
    Surface,
    SurfaceRaised,
    SurfaceSunken,
    SurfaceHover,
    Border,
    BorderStrong,
    TextPrimary,
    TextSecondary,
    TextTertiary,
    Brand,
    BrandHover,
    BrandPressed,
    OnBrand,
    BrandSoft,
    Success,
    SuccessSoft,
    Warning,
    WarningSoft,
    Danger,
    DangerSoft,
    Info,
    InfoSoft,
    Unknown,
    UnknownSoft,
    Unsupported,
    UnsupportedSoft,
    Skipped,
    SkippedSoft,
    Neutral,
    ScrollThumb,
    ScrollThumbHover
}

/// <summary>
/// The single source of truth for every colour in the product.
///
/// Each role is an OKLCH triple (L, C, hue°). Light and dark use the SAME hue and a comparable
/// chroma; only the lightness rung changes. This is the structural fix for the defect where the
/// two themes used to be two different brands (light h≈40 terracotta vs dark h≈235 cyan, 165°
/// apart): the hue anchors below are constants, and a theme switch can only move L.
///
/// Hue anchors (deliberately few):
///   neutrals + text  62°  warm paper / warm ink (never a cold grey)
///   brand            42°  terracotta, the warm family both themes share
///   key / warning    68°  amber; warning is the same hue as the key light by design
///   success         155°  green
///   danger           27°  red-orange, not a pure red (pure red vibrates on warm paper)
///   info            250°  one cool accent, used only for neutral facts
///   unsupported     300°  mauve, "this machine cannot measure it"
///
/// Measured WCAG contrast (the verification switch prints all of them):
///   light  TextTertiary/Warning L=0.520 -> 5.01:1 / 5.47:1 on Surface   (was 4.25 / 3.77)
///   light  TextSecondary 8.1:1, TextPrimary 16.1:1, Brand 4.9:1
///   dark   TextTertiary 4.9:1, TextSecondary 9.4:1, TextPrimary 16.8:1
///
/// Themes/Tokens.Light.xaml and Themes/Tokens.Dark.xaml hold the exact sRGB hex this table
/// produces; <c>--verify-tokens</c> re-derives every value and reports any drift, so the two
/// spellings cannot silently disagree.
/// </summary>
public static class Tokens
{
    public const double HueNeutral = 62;
    public const double HueBrand = 42;
    public const double HueKey = 68;
    public const double HueSuccess = 155;
    public const double HueDanger = 27;
    public const double HueInfo = 250;
    public const double HueUnsupported = 300;

    /// <summary>The frozen ladder. Light and dark differ only in L (and, for the soft tints, C).</summary>
    public static Oklch Get(Token token, ThemeKind theme)
    {
        var dark = theme == ThemeKind.Dark;
        return token switch
        {
            Token.Surface => new Oklch(dark ? 0.176 : 0.968, dark ? 0.010 : 0.006, HueNeutral),
            Token.SurfaceRaised => new Oklch(dark ? 0.222 : 0.990, dark ? 0.012 : 0.004, HueNeutral),
            Token.SurfaceSunken => new Oklch(dark ? 0.140 : 0.945, dark ? 0.010 : 0.008, HueNeutral),
            Token.SurfaceHover => new Oklch(dark ? 0.262 : 0.958, dark ? 0.014 : 0.010, HueNeutral),
            Token.Border => new Oklch(dark ? 0.310 : 0.905, dark ? 0.012 : 0.010, HueNeutral),
            Token.BorderStrong => new Oklch(dark ? 0.395 : 0.845, dark ? 0.014 : 0.012, HueNeutral),
            Token.TextPrimary => new Oklch(dark ? 0.958 : 0.212, dark ? 0.006 : 0.014, HueNeutral),
            Token.TextSecondary => new Oklch(dark ? 0.778 : 0.408, dark ? 0.010 : 0.014, HueNeutral),
            // Rung chosen for WCAG AA on the 12px meta text this role is used for: 0.520 measures
            // 5.01:1 on Surface, where the old 0.560 measured 4.25:1 and failed.
            Token.TextTertiary => new Oklch(dark ? 0.624 : 0.520, dark ? 0.012 : 0.014, HueNeutral),
            Token.Brand => new Oklch(dark ? 0.700 : 0.512, dark ? 0.106 : 0.108, dark ? 45 : HueBrand),
            Token.BrandHover => new Oklch(dark ? 0.760 : 0.575, dark ? 0.100 : 0.104, dark ? 45 : HueBrand),
            Token.BrandPressed => new Oklch(dark ? 0.640 : 0.470, dark ? 0.100 : 0.104, dark ? 45 : HueBrand),
            Token.OnBrand => new Oklch(dark ? 0.190 : 0.985, dark ? 0.020 : 0.006, dark ? 45 : HueNeutral),
            Token.BrandSoft => new Oklch(dark ? 0.262 : 0.950, dark ? 0.030 : 0.026, dark ? 45 : HueBrand),
            Token.Success => new Oklch(dark ? 0.760 : 0.512, dark ? 0.090 : 0.075, HueSuccess),
            Token.SuccessSoft => new Oklch(dark ? 0.262 : 0.952, dark ? 0.024 : 0.020, HueSuccess),
            // Warning shares the key hue. In light it sits at L 0.520 (5.47:1); the old L 0.610
            // amber measured 3.77:1 and failed AA. Text and light need different rungs of one hue.
            Token.Warning => new Oklch(dark ? 0.826 : 0.520, dark ? 0.108 : 0.116, HueKey),
            Token.WarningSoft => new Oklch(dark ? 0.268 : 0.952, dark ? 0.030 : 0.030, HueKey),
            Token.Danger => new Oklch(dark ? 0.720 : 0.512, dark ? 0.110 : 0.126, HueDanger),
            Token.DangerSoft => new Oklch(dark ? 0.264 : 0.950, dark ? 0.032 : 0.028, HueDanger),
            Token.Info => new Oklch(dark ? 0.740 : 0.512, dark ? 0.080 : 0.090, HueInfo),
            Token.InfoSoft => new Oklch(dark ? 0.260 : 0.950, dark ? 0.022 : 0.022, HueInfo),
            // Unknown/Skipped are text roles too: they are painted on their own soft tint inside a
            // badge, so their rung is chosen to clear 4.5:1 against that tint, not against white.
            Token.Unknown => new Oklch(dark ? 0.640 : 0.520, dark ? 0.014 : 0.014, HueNeutral),
            Token.UnknownSoft => new Oklch(dark ? 0.242 : 0.940, dark ? 0.012 : 0.010, HueNeutral),
            Token.Unsupported => new Oklch(dark ? 0.740 : 0.520, dark ? 0.060 : 0.070, HueUnsupported),
            Token.UnsupportedSoft => new Oklch(dark ? 0.262 : 0.950, dark ? 0.020 : 0.020, HueUnsupported),
            Token.Skipped => new Oklch(dark ? 0.640 : 0.512, dark ? 0.012 : 0.012, HueNeutral),
            Token.SkippedSoft => new Oklch(dark ? 0.240 : 0.945, dark ? 0.010 : 0.008, HueNeutral),
            // The neutral aperture: what "no conclusion yet" looks like. Grey, never lit.
            Token.Neutral => new Oklch(dark ? 0.480 : 0.620, 0.010, HueNeutral),
            Token.ScrollThumb => new Oklch(dark ? 0.360 : 0.880, dark ? 0.014 : 0.012, HueNeutral),
            Token.ScrollThumbHover => new Oklch(dark ? 0.460 : 0.820, dark ? 0.016 : 0.014, HueNeutral),
            _ => throw new ArgumentOutOfRangeException(nameof(token))
        };
    }

    /// <summary>
    /// Resource key inside Themes/Tokens.*.xaml. The colour resource is "Color." + key, the brush
    /// resource is the key itself; keeping them equal makes the XAML verifiable by name.
    /// </summary>
    public static string Key(Token token) => token.ToString();

    public static Color Colour(Token token, ThemeKind theme) => Get(token, theme).ToColor();

    /// <summary>
    /// Emissive rung: on a dark ground a light source gets brighter, not dimmer. Used only for
    /// elements that emit (rim arc, aperture), never for text.
    /// </summary>
    public static Color Emissive(Token token, ThemeKind theme)
    {
        var baseColour = Get(token, theme);
        return (theme == ThemeKind.Dark ? baseColour.PlusL(0.055) : baseColour).ToColor();
    }

    public static SolidColorBrush Brush(Token token, ThemeKind theme, double opacity = 1.0)
    {
        var brush = new SolidColorBrush(Colour(token, theme)) { Opacity = opacity };
        brush.Freeze();
        return brush;
    }

    /// <summary>2 px focus ring: brand at 60% alpha. One value, every interactive control.</summary>
    public static Color FocusRing(ThemeKind theme) => Oklab.WithAlpha(Colour(Token.Brand, theme), 0.60);

    public static ThemeKind Kind(bool dark) => dark ? ThemeKind.Dark : ThemeKind.Light;

    /// <summary>
    /// The seven instrument outcome tokens as strings, so XAML triggers and the drawing code agree.
    /// Kept here (and not in the model) because it is a colour vocabulary, not a diagnosis one.
    /// </summary>
    public static readonly IReadOnlyList<Token> ToneRoles = new[]
    {
        Token.Success, Token.Warning, Token.Danger, Token.Unsupported, Token.Skipped, Token.Unknown, Token.Neutral
    };
}
