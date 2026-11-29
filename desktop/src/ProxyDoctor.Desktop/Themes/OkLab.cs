using System;
using System.Windows.Media;
// UseWindowsForms adds System.Drawing to the implicit usings, so these three names are ambiguous
// in every file of this project. Pin them once, here and in the instrument view.
using Color = System.Windows.Media.Color;

namespace ProxyDoctor.Desktop.Design;

/// <summary>
/// sRGB &lt;-&gt; OKLab / OKLCH (Björn Ottosson, 2020, public-domain formula).
///
/// Why the extra colour space: two different things in this app need "the colour between A and
/// B", and neither is an sRGB per-channel fade.
///   1. Theme tokens (Themes/Palette.cs) are authored as (L, C, h) triples, so light and dark are
///      the same hue family and only the lightness rung moves. That is what stops a theme switch
///      from looking like a brand switch.
///   2. State transitions (Themes/Instruments: rim colour, aperture, row marks) interpolate in
///      OKLab, so "warning yellow -> danger red" passes through orange, not through a muddy grey
///      that sRGB blending produces.
///
/// Out-of-gamut results lose chroma step by step (24 passes) instead of clipping each channel,
/// because clipping re-hues the colour and that is exactly the artefact this file exists to avoid.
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

    /// <summary>Same hue/chroma, different lightness rung (the ±1 stop used by dark-theme emissive).</summary>
    public Oklch WithL(double l) => new Oklch(l, C, H);

    public Oklch PlusL(double delta) => new Oklch(L + delta, C, H);

    public Oklch WithAlpha(double scale) => new Oklch(L, C * scale, H);

    public Rgb ToRgb()
    {
        var chroma = C;
        for (var attempt = 0; attempt < 24; attempt++)
        {
            if (TryToRgb(L, chroma, H, out var rgb)) return rgb;
            chroma *= 0.94;
        }
        return TryToRgb(L, 0, H, out var grey) ? grey : new Rgb(0, 0, 0);
    }

    public Color ToColor() => ToRgb().ToColor();

    public override string ToString() => $"oklch({L:0.###} {C:0.###} {H:0.#})";

    private static bool TryToRgb(double l, double c, double h, out Rgb rgb)
    {
        var radians = h * Math.PI / 180.0;
        var a = c * Math.Cos(radians);
        var b = c * Math.Sin(radians);

        var lCube = l + 0.3963377774 * a + 0.2158037573 * b;
        var mCube = l - 0.1055613458 * a - 0.0638541728 * b;
        var sCube = l - 0.0894841775 * a - 1.2914855480 * b;

        var l3 = lCube * lCube * lCube;
        var m3 = mCube * mCube * mCube;
        var s3 = sCube * sCube * sCube;

        var r = +4.0767416621 * l3 - 3.3077115913 * m3 + 0.2309699292 * s3;
        var g = -1.2684380046 * l3 + 2.6097574011 * m3 - 0.3413193965 * s3;
        var bl = -0.0041960863 * l3 - 0.7034186147 * m3 + 1.7076147010 * s3;

        var inGamut = ToSrgb(r, out var red) & ToSrgb(g, out var green) & ToSrgb(bl, out var blue);
        rgb = new Rgb(red, green, blue);
        return inGamut;
    }

    private static bool ToSrgb(double linear, out byte value)
    {
        if (linear < -0.0005 || linear > 1.0005)
        {
            value = (byte)(linear <= 0 ? 0 : 255);
            return false;
        }
        var clamped = Math.Clamp(linear, 0, 1);
        var encoded = clamped <= 0.0031308 ? 12.92 * clamped : 1.055 * Math.Pow(clamped, 1.0 / 2.4) - 0.055;
        value = (byte)Math.Round(Math.Clamp(encoded, 0, 1) * 255.0);
        return true;
    }
}

/// <summary>8-bit sRGB triple. The hex spelling is an output of the maths, never an input.</summary>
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

    public Color ToColor() => Color.FromRgb(R, G, B);
}

/// <summary>Colour maths shared by the token table and every animated colour transition.</summary>
public static class Oklab
{
    /// <summary>sRGB channel -&gt; linear-light value, used for luminance and for OKLab.</summary>
    public static double ToLinear(byte channel)
    {
        var v = channel / 255.0;
        return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
    }

    public static byte FromLinear(double linear)
    {
        var clamped = Math.Clamp(linear, 0, 1);
        var encoded = clamped <= 0.0031308 ? 12.92 * clamped : 1.055 * Math.Pow(clamped, 1.0 / 2.4) - 0.055;
        return (byte)Math.Round(Math.Clamp(encoded, 0, 1) * 255.0);
    }

    /// <summary>WCAG 2.x relative luminance.</summary>
    public static double RelativeLuminance(Color colour) =>
        0.2126 * ToLinear(colour.R) + 0.7152 * ToLinear(colour.G) + 0.0722 * ToLinear(colour.B);

    /// <summary>WCAG 2.x contrast ratio. The verification switch prints these so AA claims stay measurable.</summary>
    public static double Contrast(Color first, Color second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        var lighter = Math.Max(a, b);
        var darker = Math.Min(a, b);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static Color WithAlpha(Color colour, double alpha) =>
        Color.FromArgb((byte)Math.Round(Math.Clamp(alpha, 0, 1) * 255), colour.R, colour.G, colour.B);

    /// <summary>Source-over compositing of a translucent colour onto an opaque one.</summary>
    public static Color Over(Color foreground, Color background)
    {
        if (foreground.A >= 255) return foreground;
        var alpha = foreground.A / 255.0;
        byte Mix(byte f, byte b) => (byte)Math.Round(f * alpha + b * (1 - alpha));
        return Color.FromRgb(Mix(foreground.R, background.R), Mix(foreground.G, background.G), Mix(foreground.B, background.B));
    }

    /// <summary>sRGB (gamma-encoded, as WPF stores it) -&gt; OKLab. Alpha is ignored.</summary>
    public static Oklch FromColor(Color colour)
    {
        var r = ToLinear(colour.R);
        var g = ToLinear(colour.G);
        var b = ToLinear(colour.B);

        var lCube = Math.Cbrt(0.4122214708 * r + 0.5363325363 * g + 0.0514459929 * b);
        var mCube = Math.Cbrt(0.2119034982 * r + 0.6806995451 * g + 0.1073969566 * b);
        var sCube = Math.Cbrt(0.0883024619 * r + 0.2817188376 * g + 0.6299787005 * b);

        var l = 0.2104542553 * lCube + 0.7936177850 * mCube - 0.0040720468 * sCube;
        var a = 1.9779984951 * lCube - 2.4285922050 * mCube + 0.4505937099 * sCube;
        var bAxis = 0.0259040371 * lCube + 0.7827717662 * mCube - 0.8086757660 * sCube;

        var chroma = Math.Sqrt(a * a + bAxis * bAxis);
        var hue = Math.Atan2(bAxis, a) * 180.0 / Math.PI;
        if (hue < 0) hue += 360.0;
        return new Oklch(l, chroma, hue);
    }

    /// <summary>OKLab coordinates, the form an interpolation needs (C/h would sweep the wrong way).</summary>
    private readonly struct Lab
    {
        public readonly double L;
        public readonly double A;
        public readonly double B;
        public readonly double Alpha;

        public Lab(double l, double a, double b, double alpha)
        {
            L = l;
            A = a;
            B = b;
            Alpha = alpha;
        }
    }

    private static Lab ToLab(Color colour)
    {
        var oklch = FromColor(colour);
        var radians = oklch.H * Math.PI / 180.0;
        return new Lab(oklch.L, oklch.C * Math.Cos(radians), oklch.C * Math.Sin(radians), colour.A / 255.0);
    }

    private static Color FromLab(Lab lab)
    {
        var chroma = Math.Sqrt(lab.A * lab.A + lab.B * lab.B);
        var hue = Math.Atan2(lab.B, lab.A) * 180.0 / Math.PI;
        if (hue < 0) hue += 360.0;
        var rgb = new Oklch(lab.L, chroma, hue).ToRgb().ToColor();
        return Color.FromArgb((byte)Math.Round(Math.Clamp(lab.Alpha, 0, 1) * 255), rgb.R, rgb.G, rgb.B);
    }

    /// <summary>
    /// Perceptual interpolation: L, a and b move linearly, hue is implied by the a/b path, and
    /// alpha is interpolated separately. A monotone ramp on lightness is preserved, which is what
    /// makes a state change read as "the same instrument changing" instead of "a different colour".
    /// </summary>
    public static Color Lerp(Color from, Color to, double t)
    {
        if (t <= 0) return from;
        if (t >= 1) return to;
        var a = ToLab(from);
        var b = ToLab(to);
        return FromLab(new Lab(
            a.L + (b.L - a.L) * t,
            a.A + (b.A - a.A) * t,
            a.B + (b.B - a.B) * t,
            a.Alpha + (b.Alpha - a.Alpha) * t));
    }

    /// <summary>Channel-wise "close enough" test. OKLab round trips are not bit-exact.</summary>
    public static bool Near(Color a, Color b, int tolerance = 2) =>
        Math.Abs(a.R - b.R) <= tolerance && Math.Abs(a.G - b.G) <= tolerance &&
        Math.Abs(a.B - b.B) <= tolerance && Math.Abs(a.A - b.A) <= tolerance;

    /// <summary>
    /// One interpolation step that is <b>guaranteed to terminate</b>.
    ///
    /// sRGB -> OKLab -> sRGB is not a perfect inverse (out-of-gamut colours lose chroma), so a
    /// repeated exponential interpolation can stall a few 8-bit steps away from its target: the
    /// value keeps being "recomputed" but never equals the target, and an animation that tests
    /// "are we there yet" then never finishes. That is exactly how the frame pump ended up still
    /// hooked seconds after the screen looked settled. This helper snaps to the target when the
    /// step is below the round-trip error or makes no progress at all, so `current != target` is a
    /// trustworthy "still animating" test.
    /// </summary>
    public static Color Toward(Color current, Color target, double step)
    {
        if (step >= 1 || Near(current, target)) return target;
        var next = Lerp(current, target, step);
        if (next.R == current.R && next.G == current.G && next.B == current.B && next.A == current.A)
            return target;
        return Near(next, target) ? target : next;
    }

    /// <summary>
    /// Monotone approach used by the progress arc: the value only ever moves *towards* the target,
    /// so a rising arc can never overtake the real number of concluded checks, and a falling one
    /// (new run) reaches the new target without ever showing a stale higher value.
    ///
    ///   rising  : v' = v + (target - v) * (1 - exp(-dt / tau))
    ///   falling : v' = target + (v - target) * exp(-dt / tau_drop)
    ///
    /// Both forms keep v' between v and target for any dt >= 0, which is the invariant the
    /// screenshot/acceptance build checks.
    /// </summary>
    public static double Approach(double current, double target, double dtSeconds, double tau = 0.16, double tauDrop = 0.08)
    {
        if (double.IsNaN(current) || double.IsInfinity(current)) return target;
        var tauUsed = target >= current ? Math.Max(1e-4, tau) : Math.Max(1e-4, tauDrop);
        var k = 1 - Math.Exp(-Math.Max(0, dtSeconds) / tauUsed);
        var next = current + (target - current) * Math.Clamp(k, 0, 1);
        // Belt and braces against floating point: never cross the target.
        return target >= current ? Math.Min(next, target) : Math.Max(next, target);
    }
}
