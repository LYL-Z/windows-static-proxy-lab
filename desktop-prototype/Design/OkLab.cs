using System;

namespace Cab.Direction.Design
{
    /// <summary>
    /// sRGB &lt;-&gt; OKLab (Björn Ottosson, 2020, public domain formula).
    /// Every colour in this prototype is authored as an OKLab/OKLCH triple and converted here,
    /// so "the theme is defined in perceptual space" is literally true rather than a claim.
    /// </summary>
    public readonly struct Oklch
    {
        public readonly double L;
        public readonly double C;
        public readonly double H;

        public Oklch(double l, double c, double h)
        {
            L = l;
            C = c;
            H = h;
        }

        public Oklch WithL(double l) => new Oklch(l, C, H);

        /// <summary>Move along the same hue/chroma by a lightness delta (used for ±1 stop).</summary>
        public Oklch PlusL(double d) => new Oklch(L + d, C, H);

        /// <summary>Out-of-gamut colours lose chroma step by step instead of clipping to a different hue.</summary>
        public Rgb ToRgb()
        {
            double c = C;
            for (int i = 0; i < 24; i++)
            {
                if (TryToRgb(L, c, H, out Rgb rgb))
                {
                    return rgb;
                }
                c *= 0.94;
            }
            return TryToRgb(L, 0, H, out Rgb grey) ? grey : new Rgb(0, 0, 0);
        }

        public override string ToString() => $"oklch({L:0.###} {C:0.###} {H:0.#})";

        private static bool TryToRgb(double L, double C, double H, out Rgb rgb)
        {
            double hr = H * Math.PI / 180.0;
            double a = C * Math.Cos(hr);
            double b = C * Math.Sin(hr);

            double l_ = L + 0.3963377774 * a + 0.2158037573 * b;
            double m_ = L - 0.1055613458 * a - 0.0638541728 * b;
            double s_ = L - 0.0894841775 * a - 1.2914855480 * b;

            double l = l_ * l_ * l_;
            double m = m_ * m_ * m_;
            double s = s_ * s_ * s_;

            double r = +4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
            double g = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
            double bl = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;

            bool ok = ToSrgb(r, out byte R) & ToSrgb(g, out byte G) & ToSrgb(bl, out byte B);
            rgb = new Rgb(R, G, B);
            return ok;
        }

        private static bool ToSrgb(double linear, out byte value)
        {
            if (linear < -0.0005 || linear > 1.0005)
            {
                value = (byte)(linear <= 0 ? 0 : 255);
                return false;
            }
            double clamped = Math.Clamp(linear, 0, 1);
            double v = clamped <= 0.0031308 ? 12.92 * clamped : 1.055 * Math.Pow(clamped, 1.0 / 2.4) - 0.055;
            value = (byte)Math.Round(Math.Clamp(v, 0, 1) * 255.0);
            return true;
        }
    }

    /// <summary>8-bit sRGB triple plus its hex spelling (the hex is an *output*, never an input).</summary>
    public readonly struct Rgb
    {
        public readonly byte R;
        public readonly byte G;
        public readonly byte B;

        public Rgb(byte r, byte g, byte b)
        {
            R = r;
            G = g;
            B = b;
        }

        public string Hex => $"#{R:X2}{G:X2}{B:X2}";

        public Rgb WithAlpha(byte a) => new Rgb(R, G, B);
    }
}
