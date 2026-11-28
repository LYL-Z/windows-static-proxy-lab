using System.Windows.Media;

namespace Cab.Direction.Design
{
    /// <summary>
    /// A direction-specific palette: same ladder geometry for every direction, but the neutral
    /// family can be re-hued (warm for A, achromatic for B, indigo for C/D).
    /// Light and dark ALWAYS share one hue and one chroma scale — only lightness moves.
    /// </summary>
    public sealed class Palette
    {
        public ThemeKind Theme { get; init; }
        public double NeutralHue { get; init; } = OklchPalette.HueNeutral;
        public double NeutralChroma { get; init; } = 1.0;

        public bool Dark => Theme == ThemeKind.Dark;

        public static Palette For(string direction, ThemeKind theme) => direction switch
        {
            // A: warm neutral family (hue 68, low chroma) — "Claude x organic".
            "A" => new Palette { Theme = theme, NeutralHue = 68, NeutralChroma = 0.62 },
            // B: achromatic (Braun) — the only colour in the frame is state.
            "B" => new Palette { Theme = theme, NeutralHue = 252, NeutralChroma = 0.06 },
            // C/D: ink indigo.
            _ => new Palette { Theme = theme, NeutralHue = OklchPalette.HueNeutral, NeutralChroma = 1.0 }
        };

        private Oklch Neutral(double l, double c) => new Oklch(l, c * NeutralChroma, NeutralHue);

        public Oklch Surface0 => Dark ? Neutral(0.176, 0.012) : Neutral(0.968, 0.006);
        public Oklch Surface1 => Dark ? Neutral(0.222, 0.014) : Neutral(0.988, 0.004);
        public Oklch Surface2 => Dark ? Neutral(0.268, 0.016) : Neutral(0.998, 0.002);
        public Oklch Line => Dark ? Neutral(0.318, 0.014) : Neutral(0.905, 0.008);
        public Oklch LineStrong => Dark ? Neutral(0.402, 0.016) : Neutral(0.845, 0.010);
        public Oklch Ink => Dark ? Neutral(0.958, 0.006) : Neutral(0.212, 0.018);
        public Oklch InkMuted => Dark ? Neutral(0.782, 0.010) : Neutral(0.408, 0.016);
        public Oklch InkFaint => Dark ? Neutral(0.624, 0.012) : Neutral(0.520, 0.014);

        public Color C(Oklch c) => OklchPalette.ToColor(c);

        public Color Surface0C => C(Surface0);
        public Color Surface1C => C(Surface1);
        public Color Surface2C => C(Surface2);
        public Color LineC => C(Line);
        public Color LineStrongC => C(LineStrong);
        public Color InkC => C(Ink);
        public Color InkMutedC => C(InkMuted);
        public Color InkFaintC => C(InkFaint);

        public SolidColorBrush B(Oklch c, double opacity = 1.0)
        {
            SolidColorBrush b = new SolidColorBrush(C(c)) { Opacity = opacity };
            b.Freeze();
            return b;
        }

        public SolidColorBrush BS(Color c, double opacity = 1.0)
        {
            SolidColorBrush b = new SolidColorBrush(c) { Opacity = opacity };
            b.Freeze();
            return b;
        }

        public SolidColorBrush BrandBrush => BS(OklchPalette.Colour(Role.Brand, Theme));
        public SolidColorBrush KeyBrush => BS(OklchPalette.Colour(Role.Key, Theme));

        /// <summary>State colour. Emissive rungs are used only on dark surfaces (light sources brighten at night).</summary>
        public Color StateColour(Model.Status status) => status switch
        {
            Model.Status.Pass => OklchPalette.Colour(Role.Success, Theme),
            Model.Status.Warn => OklchPalette.Colour(Role.Warn, Theme),
            Model.Status.Fail => OklchPalette.Colour(Role.Danger, Theme),
            Model.Status.Unsupported => OklchPalette.Colour(Role.Unsupported, Theme),
            Model.Status.Skipped => OklchPalette.Colour(Role.Skipped, Theme),
            Model.Status.Running => OklchPalette.Colour(Role.Brand, Theme),
            _ => OklchPalette.Colour(Role.InkFaint, Theme)
        };

        public Color StateColourEmissive(Model.Status status) => status switch
        {
            Model.Status.Pass => OklchPalette.EmissiveColour(Role.Success, Theme),
            Model.Status.Warn => OklchPalette.EmissiveColour(Role.Warn, Theme),
            Model.Status.Fail => OklchPalette.EmissiveColour(Role.Danger, Theme),
            Model.Status.Running => OklchPalette.EmissiveColour(Role.Brand, Theme),
            _ => OklchPalette.Colour(Role.InkFaint, Theme)
        };

        /// <summary>Worst-state colour drives the organism; Unsupported is deliberately not a failure.</summary>
        public Color WorstColour(Model.Status worst) => worst switch
        {
            Model.Status.Fail => StateColourEmissive(Model.Status.Fail),
            Model.Status.Warn => StateColourEmissive(Model.Status.Warn),
            Model.Status.Pass => StateColourEmissive(Model.Status.Pass),
            Model.Status.Unsupported => StateColour(Model.Status.Unsupported),
            _ => OklchPalette.Colour(Role.Brand, Theme)
        };
    }
}
