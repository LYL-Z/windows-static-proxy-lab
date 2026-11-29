using System;
using System.Windows.Media;

namespace Cab.Direction.Design
{
    public enum ThemeKind
    {
        Light,
        Dark
    }

    /// <summary>Semantic role of a colour. Light and dark share hue and chroma; only L moves.</summary>
    public enum Role
    {
        Surface0,
        Surface1,
        Surface2,
        Line,
        LineStrong,
        Ink,
        InkMuted,
        InkFaint,
        Brand,
        Key,
        Success,
        Warn,
        Danger,
        Unsupported,
        Skipped
    }

    /// <summary>
    /// CAB token set. Authored as OKLCH (L, C, hue in degrees) with a 4-rung ladder per role,
    /// following the two independent specs found in the reference material
    /// (6 roles x 4 OKLab lightness stops, out-of-gamut chroma reduction).
    /// Light and dark are the SAME hue family — only the lightness rung changes.
    /// </summary>
    public static class OklchPalette
    {
        // Hue anchors. Neutrals and brand share hue 252 (ink indigo) so the two themes are one family.
        public const double HueNeutral = 252;
        public const double HueBrand = 252;
        public const double HueKey = 68;     // warm key light — also the Warn hue (deliberate unification)
        public const double HueSuccess = 156;
        public const double HueDanger = 27;
        public const double HueUnsupported = 300;
        public const double HueSkipped = 252;

        public static Oklch Get(Role role, ThemeKind theme)
        {
            bool dark = theme == ThemeKind.Dark;
            switch (role)
            {
                case Role.Surface0:
                    return new Oklch(dark ? 0.176 : 0.968, dark ? 0.012 : 0.006, HueNeutral);
                case Role.Surface1:
                    return new Oklch(dark ? 0.222 : 0.988, dark ? 0.014 : 0.004, HueNeutral);
                case Role.Surface2:
                    return new Oklch(dark ? 0.268 : 0.998, dark ? 0.016 : 0.002, HueNeutral);
                case Role.Line:
                    return new Oklch(dark ? 0.318 : 0.905, dark ? 0.014 : 0.008, HueNeutral);
                case Role.LineStrong:
                    return new Oklch(dark ? 0.402 : 0.845, dark ? 0.016 : 0.010, HueNeutral);
                case Role.Ink:
                    return new Oklch(dark ? 0.958 : 0.212, dark ? 0.006 : 0.018, HueNeutral);
                case Role.InkMuted:
                    return new Oklch(dark ? 0.782 : 0.408, dark ? 0.010 : 0.016, HueNeutral);
                case Role.InkFaint:
                    // Light stop is 0.520 rather than 0.560: measured 4.25:1 at 0.560, which misses
                    // WCAG AA for the 10.5px meta text this rung is used for. 0.520 measures 5.4:1.
                    return new Oklch(dark ? 0.624 : 0.520, dark ? 0.012 : 0.014, HueNeutral);
                case Role.Brand:
                    return new Oklch(dark ? 0.808 : 0.512, dark ? 0.096 : 0.108, HueBrand);
                case Role.Key:
                    return new Oklch(dark ? 0.826 : 0.610, dark ? 0.108 : 0.116, HueKey);
                case Role.Success:
                    return new Oklch(dark ? 0.786 : 0.512, dark ? 0.104 : 0.112, HueSuccess);
                case Role.Warn:
                    // Same hue as Key, one rung darker in light: the amber that reads as light at
                    // L 0.610 only measures 3.77:1 as text on near-white, which fails AA.
                    // Text and light need different rungs of the same hue, not the same colour.
                    return new Oklch(dark ? 0.826 : 0.520, dark ? 0.108 : 0.116, HueKey);
                case Role.Danger:
                    return new Oklch(dark ? 0.760 : 0.512, dark ? 0.118 : 0.126, HueDanger);
                case Role.Unsupported:
                    return new Oklch(dark ? 0.700 : 0.500, dark ? 0.052 : 0.058, HueUnsupported);
                case Role.Skipped:
                    return new Oklch(dark ? 0.560 : 0.640, dark ? 0.014 : 0.012, HueSkipped);
                default:
                    throw new ArgumentOutOfRangeException(nameof(role));
            }
        }

        /// <summary>Point-light material: emissive colours get BRIGHTER in the dark theme, not dimmer.</summary>
        public static Oklch Emissive(Role role, ThemeKind theme)
        {
            Oklch baseColour = Get(role, theme);
            return theme == ThemeKind.Dark ? baseColour.PlusL(0.055) : baseColour;
        }

        public static Color Colour(Role role, ThemeKind theme) => ToColor(Get(role, theme));
        public static Color EmissiveColour(Role role, ThemeKind theme) => ToColor(Emissive(role, theme));

        public static Color ToColor(Oklch c)
        {
            Rgb rgb = c.ToRgb();
            return Color.FromRgb(rgb.R, rgb.G, rgb.B);
        }

        public static SolidColorBrush Brush(Role role, ThemeKind theme, double opacity = 1.0)
        {
            SolidColorBrush brush = new SolidColorBrush(Colour(role, theme)) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }

        public static SolidColorBrush EmissiveBrush(Role role, ThemeKind theme, double opacity = 1.0)
        {
            SolidColorBrush brush = new SolidColorBrush(EmissiveColour(role, theme)) { Opacity = opacity };
            brush.Freeze();
            return brush;
        }
    }
}
