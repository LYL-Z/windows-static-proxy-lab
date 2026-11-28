using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using Color = System.Windows.Media.Color;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;

namespace ProxyDoctor.Desktop.Instruments;

/// <summary>One animation that needs frames. Returning false stops the pump.</summary>
public interface IMotionTick
{
    /// <summary>Advance by <paramref name="seconds"/>. Return true while more frames are needed.</summary>
    bool TickFrame(double seconds);

    /// <summary>Jump to the end state. Called when motion is switched off or a capture is taken.</summary>
    void Settle();

    /// <summary>One-line state, used by the motion audit to explain what is still animating.</summary>
    string Describe() => GetType().Name;
}

/// <summary>
/// The one animation clock in the process.
///
/// Design rules this class exists to enforce:
///   * "静止即停" —frames are requested only while at least one animation is unfinished. When the
///     last animation settles, the CompositionTarget.Rendering hook is removed, so an idle window
///     costs zero animation work (the app still samples the network on its own timers; animations
///     and monitoring are separate).
///   * "尊重 ClientAreaAnimation" —when Windows animation is off, <see cref="Enabled"/> is false
///     and every control snaps to its final value instead of tweening.
///   * "最小化停装饰 —<see cref="Suspended"/> is set by the window while it is minimised. Value
///     transitions still settle, but the decorative pulse/glint stops, so a minimised window does
///     not burn frames.
/// </summary>
public static class MotionPump
{
    private static readonly List<IMotionTick> Tickers = new();
    private static bool _hooked;
    private static long _stamp;

    /// <summary>Verification switch (<c>--motion</c>): animate even when Windows animation is off.</summary>
    public static bool ForceEnabled { get; set; }

    /// <summary>True while the owning window is minimised: decorative motion must stop.</summary>
    public static bool Suspended { get; set; }

    public static bool Enabled => ForceEnabled || SystemParameters.ClientAreaAnimation;

    /// <summary>How many animations are currently being driven. Zero means the pump is unhooked.</summary>
    public static int ActiveTickers => Tickers.Count;

    /// <summary>What is still animating, for the audit.</summary>
    public static string ActiveKinds => string.Join(", ", Tickers.Select(ticker => ticker.Describe()));

    public static bool Pumping => _hooked;

    public static void Add(IMotionTick tick)
    {
        if (tick is null || Tickers.Contains(tick)) return;
        Tickers.Add(tick);
        Hook();
    }

    public static void Remove(IMotionTick tick)
    {
        if (tick is null) return;
        Tickers.Remove(tick);
        if (Tickers.Count == 0) Unhook();
    }

    /// <summary>Called when ClientAreaAnimation changes: settle everything, then drop all tickers.</summary>
    public static void SettleAll()
    {
        foreach (var ticker in Tickers.ToArray()) ticker.Settle();
        Tickers.Clear();
        Unhook();
    }

    private static void Hook()
    {
        if (_hooked) return;
        _hooked = true;
        _stamp = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += OnRendering;
    }

    private static void Unhook()
    {
        if (!_hooked) return;
        _hooked = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private static void OnRendering(object? sender, EventArgs args)
    {
        var now = Stopwatch.GetTimestamp();
        var seconds = Math.Clamp((now - _stamp) / (double)Stopwatch.Frequency, 0, 0.05);
        _stamp = now;

        if (!Enabled)
        {
            SettleAll();
            return;
        }

        List<IMotionTick> finished = new();
        foreach (var ticker in Tickers.ToArray())
        {
            if (Tickers.Contains(ticker) && !ticker.TickFrame(seconds)) finished.Add(ticker);
        }
        foreach (var ticker in finished) Tickers.Remove(ticker);
        if (Tickers.Count == 0) Unhook();
    }
}

/// <summary>Shared tone to token mapping, so every mark, seam and arc agrees on what a tone means.</summary>
public static class ToneMap
{
    public static Design.Token ToToken(string? tone) => tone switch
    {
        "Pass" or "Verified" => Design.Token.Success,
        "Warn" or "Partial" => Design.Token.Warning,
        "Fail" or "Fault" => Design.Token.Danger,
        "Unsupported" or "NotVerified" => Design.Token.Unsupported,
        "Skipped" or "Idle" => Design.Token.Skipped,
        "Running" => Design.Token.Brand,
        "Cancelled" => Design.Token.Unknown,
        "Info" => Design.Token.Info,
        "Brand" => Design.Token.Brand,
        _ => Design.Token.Neutral
    };

    public static Color Colour(string? tone, Design.ThemeKind theme) => Design.Tokens.Colour(ToToken(tone), theme);

    public static Color ArcColour(string? tone, Design.ThemeKind theme) => Design.Tokens.Emissive(ToToken(tone), theme);

    /// <summary>Soft tint behind a row's state, resolved per theme.</summary>
    public static Color SoftColour(string? tone, Design.ThemeKind theme)
    {
        var token = ToToken(tone);
        var soft = token switch
        {
            Design.Token.Success => Design.Token.SuccessSoft,
            Design.Token.Warning => Design.Token.WarningSoft,
            Design.Token.Danger => Design.Token.DangerSoft,
            Design.Token.Unsupported => Design.Token.UnsupportedSoft,
            Design.Token.Skipped => Design.Token.SkippedSoft,
            Design.Token.Brand => Design.Token.BrandSoft,
            Design.Token.Info => Design.Token.InfoSoft,
            _ => Design.Token.UnknownSoft
        };
        return Design.Tokens.Colour(soft, theme);
    }
}

/// <summary>
/// The CAB instrument organism: a disc whose rim carries the conclusion and whose aperture carries
/// health.
///
/// The three visual channels of direction D, and their exact sources:
///   arc length  = concluded checks / total checks      (never ahead of the real count: see
///                                                        Oklab.Approach, which is monotone)
///   aperture    = 1 - (fail + 0.5*warn) / measured      (unlit grey when measured == 0)
///   arc colour  = worst conclusion                      (perceptually interpolated on change)
///
/// The rim is drawn in three passes (wide bloom, mid glow, bright core) with a Gaussian falloff
/// from the leading edge, because WPF has no additive blending and painting one gradient arc reads
/// as a plastic ring instead of light.
/// </summary>
public sealed class RimOrganismElement : FrameworkElement, IMotionTick
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(RimOrganismElement),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnTargetChanged));

    public static readonly DependencyProperty HealthProperty = DependencyProperty.Register(
        nameof(Health), typeof(double?), typeof(RimOrganismElement),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnTargetChanged));

    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(string), typeof(RimOrganismElement),
        new FrameworkPropertyMetadata("Neutral", FrameworkPropertyMetadataOptions.AffectsRender, OnTargetChanged));

    public static readonly DependencyProperty IsDarkProperty = DependencyProperty.Register(
        nameof(IsDark), typeof(bool), typeof(RimOrganismElement),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnAppearanceChanged));

    public static readonly DependencyProperty LiveProperty = DependencyProperty.Register(
        nameof(Live), typeof(bool), typeof(RimOrganismElement),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnTargetChanged));

    private double _progress;
    private double _health;
    private double _lit;          // 0 = aperture neutral (no evidence), 1 = aperture lit by health
    private Color _arc;
    private Color _aperture;
    private double _phase;
    private double _flash;        // completion pulse, 1 -> 0
    private bool _ticking;

    public RimOrganismElement()
    {
        Loaded += (_, _) => EnsureTicking();
        Unloaded += (_, _) => MotionPump.Remove(this);
    }

    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    /// <summary>Health in [0,1], or null for "no evidence" (unlit neutral aperture).</summary>
    public double? Health
    {
        get => (double?)GetValue(HealthProperty);
        set => SetValue(HealthProperty, value);
    }

    public string Tone
    {
        get => (string)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public bool IsDark
    {
        get => (bool)GetValue(IsDarkProperty);
        set => SetValue(IsDarkProperty, value);
    }

    /// <summary>True while a run is in progress: enables the breathing rim and the glint.</summary>
    public bool Live
    {
        get => (bool)GetValue(LiveProperty);
        set => SetValue(LiveProperty, value);
    }

    private Design.ThemeKind Theme => Design.Tokens.Kind(IsDark);

    /// <summary>One completion pulse (0..1). Called by the panel once when a run ends.</summary>
    public void Pulse()
    {
        _flash = 1;
        EnsureTicking();
    }

    /// <summary>
    /// Re-attach to the frame pump after the window was restored from minimise. Without this the
    /// rim would stay frozen on the last frame until the next data change.
    /// </summary>
    public void Resume()
    {
        if (MotionPump.Enabled && !MotionPump.Suspended) EnsureTicking();
    }

    public void Settle()
    {
        var theme = Theme;
        _progress = Math.Clamp(Progress, 0, 1);
        _health = Health ?? 0;
        _lit = Health is null ? 0 : 1;
        _arc = ToneMap.ArcColour(Tone, theme);
        _aperture = ToneMap.Colour(Tone, theme);
        _flash = 0;
        _phase = 0;
        InvalidateVisual();
    }

    public string Describe() =>
        $"Rim(p={_progress:0.000}->{Math.Clamp(Progress, 0, 1):0.000} h={_health:0.000} lit={_lit:0.000} " +
        $"rawHealth={(Health?.ToString("0.000") ?? "null")} flash={_flash:0.00} live={Live} vis={IsVisible})";

    public bool TickFrame(double seconds)
    {
        if (!IsVisible || MotionPump.Suspended) return false;

        var theme = Theme;
        var targetProgress = Math.Clamp(Progress, 0, 1);
        var targetHealth = Health ?? 0;
        var targetLit = Health is null ? 0.0 : 1.0;
        var targetArc = ToneMap.ArcColour(Tone, theme);
        var targetAperture = ToneMap.Colour(Tone, theme);

        var moving = false;

        // Monotone approach: the painted arc can never overtake the concluded count.
        var nextProgress = Design.Oklab.Approach(_progress, targetProgress, seconds, 0.20, 0.10);
        moving |= Math.Abs(nextProgress - _progress) > 1e-5;
        _progress = Math.Abs(nextProgress - targetProgress) < 0.0015 ? targetProgress : nextProgress;

        var nextHealth = Design.Oklab.Approach(_health, targetHealth, seconds, 0.24, 0.24);
        moving |= Math.Abs(nextHealth - _health) > 1e-5;
        _health = Math.Abs(nextHealth - targetHealth) < 0.002 ? targetHealth : nextHealth;

        var nextLit = Design.Oklab.Approach(_lit, targetLit, seconds, 0.20, 0.20);
        moving |= Math.Abs(nextLit - _lit) > 1e-5;
        _lit = Math.Abs(nextLit - targetLit) < 0.002 ? targetLit : nextLit;

        // Perceptual colour transition: 220 ms to 95% of the new hue/chroma/lightness. Toward()
        // snaps when it reaches the round-trip error, so the frame pump can trust "reached target".
        var colourStep = 1 - Math.Exp(-seconds / 0.09);
        _arc = Design.Oklab.Toward(_arc, targetArc, colourStep);
        _aperture = Design.Oklab.Toward(_aperture, targetAperture, colourStep);
        moving |= _arc != targetArc || _aperture != targetAperture;

        if (_flash > 0)
        {
            _flash = Math.Max(0, _flash - seconds / 1.1);
            moving = true;
        }

        var decorative = Live && !MotionPump.Suspended && MotionPump.Enabled;
        if (decorative)
        {
            // Breathing only exists while the run is in flight; it is decoration, so it stops when
            // the window is minimised or Windows animation is off.
            _phase += seconds;
            moving = true;
        }

        if (moving) InvalidateVisual();
        return moving || decorative;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        var theme = Theme;
        var centre = new Point(width / 2, height / 2);
        var radius = Math.Min(width, height) / 2 - 2;
        if (radius <= 6) return;

        var bodyTop = Design.Tokens.Colour(Design.Token.SurfaceRaised, theme);
        var bodyBottom = Design.Tokens.Colour(Design.Token.Surface, theme);
        var line = Design.Tokens.Colour(Design.Token.Border, theme);
        var lineStrong = Design.Tokens.Colour(Design.Token.BorderStrong, theme);

        // Body: flat-ish vertical gradient. No per-pixel noise; the form is the rim.
        var body = new LinearGradientBrush(bodyTop, bodyBottom, new Point(0.35, 0), new Point(0.65, 1));
        body.Freeze();
        dc.DrawEllipse(body, null, centre, radius, radius);

        var outline = new Pen(new SolidColorBrush(Design.Oklab.WithAlpha(lineStrong, 0.55)), 1.0);
        outline.Freeze();
        dc.DrawEllipse(null, outline, centre, radius, radius);

        // Contact shadow: the disc sits ON the surface, so it casts almost no shadow.
        var contact = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(34, 0, 0, 0), 0.86),
                new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0)
            }
        };
        contact.Freeze();
        dc.DrawEllipse(contact, null, centre, radius + 6, radius + 6);

        DrawAperture(dc, centre, radius, theme);

        var neutral = _lit <= 0.001;        var arcColour = neutral ? Design.Tokens.Colour(Design.Token.Neutral, theme) : _arc;
        if (neutral) arcColour = Design.Oklab.WithAlpha(arcColour, 0.55);

        if (_progress <= 0.0005)
        {
            // Nothing concluded: a hairline ring only. Absence is shown by absence, not by a dim
            // fake arc —a dim arc reads as "almost finished" from across a room.
            var hair = new Pen(new SolidColorBrush(Design.Oklab.WithAlpha(arcColour, 0.45)), 1.0);
            hair.Freeze();
            dc.DrawEllipse(null, hair, centre, radius - 1.5, radius - 1.5);
            if (_flash > 0) DrawFlash(dc, centre, radius);
            return;
        }

        var sweep = 359.9 * Math.Clamp(_progress, 0, 1);

        // Pass 1 (wide bloom) + pass 2 (mid glow) + pass 3 (bright core).
        DrawArc(dc, centre, radius - 1.5, sweep, arcColour, 9.0, 0.085, 2.6);
        DrawArc(dc, centre, radius - 1.5, sweep, arcColour, 4.6, 0.17, 2.4);
        DrawArc(dc, centre, radius - 1.5, sweep, arcColour, 2.1, 0.98, 2.2);

        // Two-sided rim light: the opposite side picks up a short, cold edge.
        DrawCounterRim(dc, centre, radius - 1.5, sweep, line);

        // Unlit remainder: a 1 px hairline so the full circle reads as a scale.
        var rest = new Pen(new SolidColorBrush(Design.Oklab.WithAlpha(lineStrong, 0.42)), 1.0);
        rest.Freeze();
        dc.DrawGeometry(null, rest, ArcGeometry(centre, radius - 1.5, sweep, 359.9));

        var glint = Live && MotionPump.Enabled && !MotionPump.Suspended
            ? 0.55 + 0.45 * Math.Sin(_phase * 2.4)
            : 0.0;
        if (glint > 0.01) DrawGlint(dc, PointOnArc(centre, radius - 1.5, sweep), glint);

        if (_flash > 0) DrawFlash(dc, centre, radius);
    }

    private void DrawAperture(DrawingContext dc, Point centre, double radius, Design.ThemeKind theme)
    {
        var apertureRadius = radius * 0.44;
        var apertureColour = _aperture;
        var amount = Math.Clamp(_health, 0, 1);
        var dark = theme == Design.ThemeKind.Dark;

        // No evidence -> a flat, unlit neutral disc. This is the fix for "resolved=0 => full health":
        // the alpha here is a constant 0.10, it does not depend on anything that could be "1".
        var lit = Math.Clamp(_lit, 0, 1);
        byte inner = (byte)Math.Round(26 * (1 - lit) + (dark ? 26 + 120 * amount : 26 + 62 * amount) * lit);
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Design.Oklab.WithAlpha(apertureColour, inner / 255.0), 0.0),
                new GradientStop(Design.Oklab.WithAlpha(apertureColour, inner * 0.34 / 255.0), 0.46),
                new GradientStop(Design.Oklab.WithAlpha(apertureColour, 0), 1.0)
            }
        };
        brush.Freeze();
        dc.DrawEllipse(brush, null, centre, apertureRadius, apertureRadius);

        if (lit < 0.999)
        {
            // Neutral state: a faint inner shadow ring so the hole reads as a hole, not as a glow.
            var ring = new Pen(new SolidColorBrush(Design.Oklab.WithAlpha(
                Design.Tokens.Colour(Design.Token.Neutral, theme), 0.35 * (1 - lit))), 1.0);
            ring.Freeze();
            dc.DrawEllipse(null, ring, centre, apertureRadius, apertureRadius);
        }
    }

    private void DrawFlash(DrawingContext dc, Point centre, double radius)
    {
        var alpha = 0.20 * _flash;
        var brush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Design.Oklab.WithAlpha(_aperture, 0), 0.62),
                new GradientStop(Design.Oklab.WithAlpha(_aperture, alpha), 0.92),
                new GradientStop(Design.Oklab.WithAlpha(_aperture, 0), 1.0)
            }
        };
        brush.Freeze();
        dc.DrawEllipse(brush, null, centre, radius, radius);
    }

    private void DrawCounterRim(DrawingContext dc, Point centre, double radius, double sweep, Color cold)
    {
        var mid = sweep * 0.5;
        var start = mid + 180 - 26;
        var pen = new Pen(new SolidColorBrush(Design.Oklab.WithAlpha(cold, 0.40)), 1.4);
        pen.Freeze();
        dc.DrawGeometry(null, pen, ArcGeometry(centre, radius, start, start + 52));
    }

    private static void DrawGlint(DrawingContext dc, Point point, double alpha)
    {
        byte a = (byte)Math.Round(210 * Math.Clamp(alpha, 0, 1));
        var halo = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(a, 255, 255, 255), 0),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 1)
            }
        };
        halo.Freeze();
        dc.DrawEllipse(halo, null, point, 11, 11);

        var star = new Pen(new SolidColorBrush(Color.FromArgb((byte)(a * 0.8), 255, 255, 255)), 1.0);
        star.Freeze();
        dc.DrawLine(star, new Point(point.X - 6, point.Y), new Point(point.X + 6, point.Y));
        dc.DrawLine(star, new Point(point.X, point.Y - 6), new Point(point.X, point.Y + 6));
    }

    private static void DrawArc(DrawingContext dc, Point centre, double radius, double sweep, Color colour,
        double thickness, double alpha, double gaussianK)
    {
        const int segments = 120;
        for (var index = 0; index < segments; index++)
        {
            var from = index / (double)segments;
            var to = (index + 1) / (double)segments;
            // Distance from the leading edge, normalised over the lit arc: the glow is strongest at
            // the head and decays as exp(-k*f^2), which is what makes the arc read as emitted light.
            var f = 1.0 - from;
            var falloff = Math.Exp(-gaussianK * f * f);
            var a = (byte)Math.Round(255 * alpha * (0.18 + 0.82 * falloff));
            if (a < 2) continue;
            var pen = new Pen(new SolidColorBrush(Design.Oklab.WithAlpha(colour, a / 255.0)), thickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round
            };
            pen.Freeze();
            dc.DrawGeometry(null, pen, ArcGeometry(centre, radius, sweep * from, sweep * to));
        }
    }

    private static StreamGeometry ArcGeometry(Point centre, double radius, double startDegrees, double endDegrees)
    {
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(PointOnArc(centre, radius, startDegrees), false, false);
            context.ArcTo(PointOnArc(centre, radius, endDegrees), new Size(radius, radius), 0,
                Math.Abs(endDegrees - startDegrees) > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnArc(Point centre, double radius, double degrees)
    {
        var radians = (degrees - 90) * Math.PI / 180.0;
        return new Point(centre.X + radius * Math.Cos(radians), centre.Y + radius * Math.Sin(radians));
    }

    private static bool SameColour(Color a, Color b) => Design.Oklab.Near(a, b);

    private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is RimOrganismElement element) element.EnsureTicking();
    }

    private static void OnAppearanceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not RimOrganismElement element) return;
        // Theme swap: the colour set changed, so start from the new palette instead of tweening
        // between two themes (a 200 ms cross-theme fade looks like a bug, not like a transition).
        element.Settle();
    }

    private void EnsureTicking()
    {
        if (_ticking && MotionPump.Pumping) return;
        if (!MotionPump.Enabled)
        {
            Settle();
            return;
        }
        _ticking = true;
        MotionPump.Add(this);
    }
}

/// <summary>
/// The 1 px seam with a 30 px bleed that replaces panel borders in direction D. A border says
/// "two boxes"; a seam with light escaping from one side says "one surface, split".
/// </summary>
public sealed class SeamElement : FrameworkElement
{
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(string), typeof(SeamElement),
        new FrameworkPropertyMetadata("Neutral", FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsDarkProperty = DependencyProperty.Register(
        nameof(IsDark), typeof(bool), typeof(SeamElement),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BleedWidthProperty = DependencyProperty.Register(
        nameof(BleedWidth), typeof(double), typeof(SeamElement),
        new FrameworkPropertyMetadata(30.0, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty IsHorizontalProperty = DependencyProperty.Register(
        nameof(IsHorizontal), typeof(bool), typeof(SeamElement),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.AffectsMeasure));

    public bool IsHorizontal
    {
        get => (bool)GetValue(IsHorizontalProperty);
        set => SetValue(IsHorizontalProperty, value);
    }

    public string Tone
    {
        get => (string)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public bool IsDark
    {
        get => (bool)GetValue(IsDarkProperty);
        set => SetValue(IsDarkProperty, value);
    }

    public double BleedWidth
    {
        get => (double)GetValue(BleedWidthProperty);
        set => SetValue(BleedWidthProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (IsHorizontal)
            return new Size(double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width, 0);
        return new Size(BleedWidth + 2, double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;
        var theme = Design.Tokens.Kind(IsDark);
        var colour = ToneMap.Colour(Tone, theme);
        if (IsHorizontal) { DrawHorizontal(dc, width, height, colour); return; }

        var bleed = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            {
                new GradientStop(Design.Oklab.WithAlpha(colour, 0.20), 0),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0), 1)
            }
        };
        bleed.Freeze();
        dc.DrawRectangle(bleed, null, new Rect(0, 0, Math.Min(BleedWidth, width), height));

        var line = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Design.Oklab.WithAlpha(colour, 0), 0),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0.82), 0.18),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0.94), 0.82),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0), 1)
            }
        };
        line.Freeze();
        dc.DrawRectangle(line, null, new Rect(0.5, 0, 1, height));
    }

    /// <summary>
    /// Horizontal variant: a 1 px rule under a page heading with the accent bleeding 30 px down.
    /// It replaces the old "page header + box border" pattern, which spent one border per section.
    /// </summary>
    private void DrawHorizontal(DrawingContext dc, double width, double height, Color colour)
    {
        var bleedHeight = Math.Min(BleedWidth, height);
        var bleed = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(0, 1),
            GradientStops =
            {
                new GradientStop(Design.Oklab.WithAlpha(colour, 0.16), 0),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0), 1)
            }
        };
        bleed.Freeze();
        dc.DrawRectangle(bleed, null, new Rect(0, 0, width, bleedHeight));

        var line = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            GradientStops =
            {
                new GradientStop(Design.Oklab.WithAlpha(colour, 0), 0),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0.72), 0.06),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0.42), 0.55),
                new GradientStop(Design.Oklab.WithAlpha(colour, 0), 1)
            }
        };
        line.Freeze();
        dc.DrawRectangle(line, null, new Rect(0, 0.5, width, 1));
    }
}

/// <summary>
/// A 10 px state mark. Vector glyphs (not coloured dots) because at this size a dot only says
/// "something", while a check/cross/exclamation says "what" without reading a label.
/// </summary>
public sealed class StateMarkElement : FrameworkElement, IMotionTick
{
    public static readonly DependencyProperty ToneProperty = DependencyProperty.Register(
        nameof(Tone), typeof(string), typeof(StateMarkElement),
        new FrameworkPropertyMetadata("Pending", FrameworkPropertyMetadataOptions.AffectsRender, OnToneChanged));

    public static readonly DependencyProperty IsDarkProperty = DependencyProperty.Register(
        nameof(IsDark), typeof(bool), typeof(StateMarkElement),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender, OnToneChanged));

    private Color _colour;
    private double _appear;
    private double _spin;

    public StateMarkElement()
    {
        Loaded += (_, _) => Entrance();
        Unloaded += (_, _) => MotionPump.Remove(this);
    }

    public string Tone
    {
        get => (string)GetValue(ToneProperty);
        set => SetValue(ToneProperty, value);
    }

    public bool IsDark
    {
        get => (bool)GetValue(IsDarkProperty);
        set => SetValue(IsDarkProperty, value);
    }

    /// <summary>Scale/fade entrance used when a row is added or its result lands.</summary>
    public void Entrance()
    {
        _appear = 0;
        EnsureTicking();
    }

    public void Settle()
    {
        _colour = ToneMap.Colour(Tone, Design.Tokens.Kind(IsDark));
        _appear = 1;
        InvalidateVisual();
    }

    public string Describe() =>
        $"Mark(tone={Tone} appear={_appear:0.00} colour=#{_colour.R:X2}{_colour.G:X2}{_colour.B:X2} " +
        $"target={ToneMap.Colour(Tone, Design.Tokens.Kind(IsDark))} vis={IsVisible})";

    public bool TickFrame(double seconds)
    {
        if (!IsVisible || MotionPump.Suspended) return false;
        var target = ToneMap.Colour(Tone, Design.Tokens.Kind(IsDark));
        var moving = false;
        if (_appear < 1)
        {
            _appear = Math.Min(1, _appear + seconds / 0.18);
            moving = true;
        }
        var step = 1 - Math.Exp(-seconds / 0.08);
        _colour = Design.Oklab.Toward(_colour, target, step);
        if (_colour != target) moving = true;
        if (Tone == "Running")
        {
            _spin += seconds * 0.9;
            moving = true;
        }
        if (moving) InvalidateVisual();
        return moving;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width <= 0 || height <= 0) return;

        var colour = _colour.A == 0 ? ToneMap.Colour(Tone, Design.Tokens.Kind(IsDark)) : _colour;
        var appear = Math.Clamp(_appear, 0, 1);
        var scale = 0.6 + 0.4 * appear;
        dc.PushTransform(new ScaleTransform(scale, scale, width / 2, height / 2));
        dc.PushOpacity(appear);

        var centre = new Point(width / 2, height / 2);
        var half = Math.Min(width, height) / 2;
        var pen = new Pen(new SolidColorBrush(colour), 1.35)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round
        };
        pen.Freeze();
        var fill = new SolidColorBrush(colour);
        fill.Freeze();

        switch (Tone)
        {
            case "Running":
                {
                    var radius = Math.Max(4.5, half - 1);
                    var start = _spin * 360.0;
                    var geometry = new StreamGeometry();
                    using (var context = geometry.Open())
                    {
                        context.BeginFigure(ArcPoint(centre, radius, start), false, false);
                        context.ArcTo(ArcPoint(centre, radius, start + 250), new Size(radius, radius), 0, true,
                            SweepDirection.Clockwise, true, false);
                    }
                    geometry.Freeze();
                    var ring = new Pen(fill, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                    ring.Freeze();
                    dc.DrawGeometry(null, ring, geometry);
                    break;
                }
            case "Pass":
                dc.DrawLine(pen, new Point(centre.X - 3.4, centre.Y + 0.2), new Point(centre.X - 1.0, centre.Y + 2.6));
                dc.DrawLine(pen, new Point(centre.X - 1.0, centre.Y + 2.6), new Point(centre.X + 3.6, centre.Y - 2.8));
                break;
            case "Warn":
                dc.DrawLine(pen, new Point(centre.X, centre.Y - 3.6), new Point(centre.X, centre.Y + 0.8));
                dc.DrawEllipse(fill, null, new Point(centre.X, centre.Y + 3.2), 1.0, 1.0);
                break;
            case "Fail":
                dc.DrawLine(pen, new Point(centre.X - 3.2, centre.Y - 3.2), new Point(centre.X + 3.2, centre.Y + 3.2));
                dc.DrawLine(pen, new Point(centre.X + 3.2, centre.Y - 3.2), new Point(centre.X - 3.2, centre.Y + 3.2));
                break;
            case "Skipped":
                dc.DrawLine(pen, new Point(centre.X - 3.4, centre.Y), new Point(centre.X + 3.4, centre.Y));
                break;
            case "Unsupported":
                dc.DrawEllipse(null, pen, centre, half - 1.4, half - 1.4);
                dc.DrawLine(pen, new Point(centre.X - 1.8, centre.Y), new Point(centre.X + 1.8, centre.Y));
                break;
            default:
                dc.DrawEllipse(null, new Pen(new SolidColorBrush(Design.Oklab.WithAlpha(colour, 0.55)), 1.1),
                    centre, half - 1.4, half - 1.4);
                break;
        }

        dc.Pop();
        dc.Pop();
    }

    private static Point ArcPoint(Point centre, double radius, double degrees)
    {
        var radians = (degrees - 90) * Math.PI / 180.0;
        return new Point(centre.X + radius * Math.Cos(radians), centre.Y + radius * Math.Sin(radians));
    }

    private static void OnToneChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not StateMarkElement element) return;
        element._appear = MotionPump.Enabled ? 0.45 : 1;
        element.EnsureTicking();
    }

    private void EnsureTicking()
    {
        if (!MotionPump.Enabled)
        {
            Settle();
            return;
        }
        MotionPump.Add(this);
    }
}

/// <summary>
/// Button switch physicality: a real spring on the press scale.
///
///   x'' = -k (x - target) - c x'      k = 420, c = 26 (slightly under-damped)
///
/// The spring is integrated by <see cref="MotionPump"/>, so a pressed button does not keep a
/// CompositionTarget.Rendering hook alive after it has settled. 120-200 ms of visible motion is the
/// spec; with these constants the scale reaches ~95% in 130 ms and the overshoot is ~2%.
/// </summary>
public static class PressPhysics
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(PressPhysics), new PropertyMetadata(false, OnIsEnabledChanged));

    public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

    public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not true) return;
        if (element.RenderTransform is ScaleTransform) return;
        var transform = new ScaleTransform(1, 1);
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.RenderTransform = transform;
        var spring = new SpringTicker(element, transform);
        element.SetValue(SpringProperty, spring);
        element.PreviewMouseLeftButtonDown += (_, _) => spring.Press();
        element.PreviewMouseLeftButtonUp += (_, _) => spring.Release();
        element.MouseLeave += (_, _) => spring.Release();
        element.LostMouseCapture += (_, _) => spring.Release();
        element.IsEnabledChanged += (_, args) =>
        {
            if (args.NewValue is false) spring.Release();
        };
        element.Unloaded += (_, _) => MotionPump.Remove(spring);
    }

    private static readonly DependencyProperty SpringProperty = DependencyProperty.RegisterAttached(
        "Spring", typeof(SpringTicker), typeof(PressPhysics), new PropertyMetadata(null));

    private sealed class SpringTicker : IMotionTick
    {
        private const double Stiffness = 420;
        private const double Damping = 26;
        private const double PressedScale = 0.972;

        private readonly FrameworkElement _owner;
        private readonly ScaleTransform _transform;
        private double _value = 1;
        private double _velocity;
        private double _target = 1;

        public SpringTicker(FrameworkElement owner, ScaleTransform transform)
        {
            _owner = owner;
            _transform = transform;
        }

        public void Press()
        {
            _target = PressedScale;
            Start();
        }

        public void Release()
        {
            _target = 1;
            Start();
        }

        public void Settle()
        {
            _value = _target;
            _velocity = 0;
            Apply();
        }

        public bool TickFrame(double seconds)
        {
            if (!MotionPump.Enabled)
            {
                Settle();
                return false;
            }
            // Semi-implicit Euler with a fixed 1/240 s substep: stable at any frame time.
            var remaining = seconds;
            while (remaining > 0)
            {
                var step = Math.Min(remaining, 1.0 / 240.0);
                remaining -= step;
                var acceleration = -Stiffness * (_value - _target) - Damping * _velocity;
                _velocity += acceleration * step;
                _value += _velocity * step;
                if (_value < 0.86) { _value = 0.86; _velocity = 0; }
                if (_value > 1.04) { _value = 1.04; _velocity = 0; }
            }
            Apply();
            var settled = Math.Abs(_value - _target) < 0.0015 && Math.Abs(_velocity) < 0.02;
            if (settled)
            {
                _value = _target;
                _velocity = 0;
                Apply();
            }
            return !settled;
        }

        private void Apply()
        {
            _transform.ScaleX = _value;
            _transform.ScaleY = _value;
        }

        private void Start()
        {
            if (!MotionPump.Enabled)
            {
                Settle();
                return;
            }
            if (_owner.IsVisible) MotionPump.Add(this);
        }
    }
}
