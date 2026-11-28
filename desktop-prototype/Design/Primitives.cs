using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;

namespace Cab.Direction.Design
{
    /// <summary>
    /// The CAB "instrument organism": a dark disc whose rim carries the state.
    ///
    /// Rules taken from the reference material and made executable:
    ///  - rim light only, never a filled glow (IMG_3187 / 113722): the interior stays flat and quiet;
    ///  - the lit arc is a GI factor, not a linear fade: alpha(u) = exp(-2.6 * f^2), f = normalised
    ///    distance from the leading edge along the arc (113335);
    ///  - two passes: a wide translucent pass for bloom + a thin bright core, because WPF has no
    ///    additive blend mode and fake bloom is cheaper than a ShaderEffect (113335);
    ///  - the aperture (the hole) carries luminance instead of the body (IMG_2601): form reads
    ///    from where light escapes, not from where paint sits;
    ///  - a 4-point glint sits on the leading edge (IMG_3187);
    ///  - at rest nothing animates and nothing is redrawn.
    /// </summary>
    public sealed class RimOrganism : FrameworkElement
    {
        public double Fraction { get; set; }
        public double Aperture { get; set; } = 0.6;
        public Color Accent { get; set; }
        public Color Counter { get; set; }
        public Color BodyTop { get; set; }
        public Color BodyBottom { get; set; }
        public Color ApertureColor { get; set; }
        /// <summary>
        /// On dark ground the aperture emits; on light ground the same aperture can only read as
        /// a shadow. One parameter, two materials — the exact inversion the reference specs use.
        /// </summary>
        public bool ApertureRecess { get; set; }
        public bool Live { get; set; }
        public double Phase { get; set; }
        public double GlintAlpha { get; set; } = 1.0;
        public bool ReducedMotion { get; set; }
        public byte OutlineAlpha { get; set; } = 44;

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            Point centre = new Point(w / 2, h / 2);
            double radius = Math.Min(w, h) / 2 - 2;

            // Body: a flat-ish vertical gradient, top lighter. No per-pixel noise (鐢绘硶鍘熷垯 1).
            LinearGradientBrush body = new LinearGradientBrush(BodyTop, BodyBottom, new Point(0.35, 0), new Point(0.65, 1));
            body.Freeze();
            dc.DrawEllipse(body, null, centre, radius, radius);

            Pen outline = new Pen(new SolidColorBrush(WithAlpha(Counter, OutlineAlpha)), 1.0);
            outline.Freeze();
            dc.DrawEllipse(null, outline, centre, radius, radius);

            // Depth: the disc sits ON the surface, so it casts only a very short contact shadow.
            RadialGradientBrush contact = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(38, 0, 0, 0), 0.86),
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0)
                }
            };
            contact.Freeze();
            dc.DrawEllipse(contact, null, centre, radius + 6, radius + 6);

            // Aperture: the light lives in the hole.
            double apertureR = radius * 0.44;
            double apertureAmount = Math.Clamp(Aperture, 0, 1);
            byte apertureAlpha = ApertureRecess
                ? (byte)Math.Round(26 + 62 * apertureAmount)
                : (byte)Math.Round(26 + 120 * apertureAmount);
            RadialGradientBrush aperture = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(WithAlpha(ApertureColor, apertureAlpha), 0.0),
                    new GradientStop(WithAlpha(ApertureColor, (byte)(apertureAlpha * 0.34)), 0.46),
                    new GradientStop(WithAlpha(ApertureColor, 0), 1.0)
                }
            };
            aperture.Freeze();
            dc.DrawEllipse(aperture, null, centre, apertureR, apertureR);

            if (Fraction <= 0.0005)
            {
                // Nothing concluded yet: a hairline ring only. Absence is shown by absence,
                // not by a dimmed fake arc.
                Pen hair = new Pen(new SolidColorBrush(WithAlpha(Accent, 46)), 1.0);
                hair.Freeze();
                dc.DrawEllipse(null, hair, centre, radius - 1.5, radius - 1.5);
                return;
            }

            double sweep = 359.9 * Math.Clamp(Fraction, 0, 1);
            int segments = 120;

            // Pass 1 + 2: wide bloom, then mid glow, both using the GI falloff.
            DrawArc(dc, centre, radius - 1.5, sweep, segments, Accent, 9.0, 0.085, 2.6);
            DrawArc(dc, centre, radius - 1.5, sweep, segments, Accent, 4.6, 0.17, 2.4);
            // Pass 3: bright core.
            DrawArc(dc, centre, radius - 1.5, sweep, segments, Accent, 2.1, 0.98, 2.2);

            // Counter rim: the opposite side picks up a cold edge (two-sided rim light, IMG_3173).
            DrawCounterRim(dc, centre, radius - 1.5, sweep);

            // Unlit remainder: a 1px hairline so the full circle is legible as a scale.
            Pen restPen = new Pen(new SolidColorBrush(WithAlpha(Counter, 42)), 1.0);
            restPen.Freeze();
            dc.DrawGeometry(null, restPen, ArcGeometry(centre, radius - 1.5, sweep, 359.9));

            // Leading-edge glint: a 4-point cross, the cheapest specular there is.
            Point tip = PointOnArc(centre, radius - 1.5, sweep);
            double glint = ReducedMotion ? 0 : GlintAlpha;
            if (glint > 0.01)
            {
                DrawGlint(dc, tip, glint);
            }
        }

        private void DrawCounterRim(DrawingContext dc, Point centre, double radius, double sweep)
        {
            // A short, cold, low-alpha arc diametrically opposite the live one.
            double mid = sweep * 0.5;
            double start = mid + 180 - 26;
            Pen pen = new Pen(new SolidColorBrush(WithAlpha(Counter, 40)), 1.4);
            pen.Freeze();
            dc.DrawGeometry(null, pen, ArcGeometry(centre, radius, start, start + 52));
        }

        private static void DrawGlint(DrawingContext dc, Point p, double alpha)
        {
            byte a = (byte)Math.Round(210 * Math.Clamp(alpha, 0, 1));
            RadialGradientBrush halo = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(a, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1)
                }
            };
            halo.Freeze();
            dc.DrawEllipse(halo, null, p, 11, 11);

            Pen star = new Pen(new SolidColorBrush(Color.FromArgb((byte)(a * 0.8), 255, 255, 255)), 1.0);
            star.Freeze();
            dc.DrawLine(star, new Point(p.X - 6, p.Y), new Point(p.X + 6, p.Y));
            dc.DrawLine(star, new Point(p.X, p.Y - 6), new Point(p.X, p.Y + 6));
        }

        private static void DrawArc(
            DrawingContext dc, Point centre, double radius, double sweep, int segments,
            Color colour, double thickness, double alpha, double gaussianK)
        {
            for (int i = 0; i < segments; i++)
            {
                double u0 = i / (double)segments;
                double u1 = (i + 1) / (double)segments;
                // Distance from the leading edge, normalised over the lit arc: the glow is
                // strongest at the head and decays as exp(-k f^2).
                double f = 1.0 - u0;
                double falloff = Math.Exp(-gaussianK * f * f);
                byte a = (byte)Math.Round(255 * alpha * (0.18 + 0.82 * falloff));
                if (a < 2)
                {
                    continue;
                }
                Pen pen = new Pen(new SolidColorBrush(WithAlpha(colour, a)), thickness)
                {
                    StartLineCap = PenLineCap.Round,
                    EndLineCap = PenLineCap.Round
                };
                pen.Freeze();
                dc.DrawGeometry(null, pen, ArcGeometry(centre, radius, sweep * u0, sweep * u1));
            }
        }

        private static StreamGeometry ArcGeometry(Point centre, double radius, double startDeg, double endDeg)
        {
            StreamGeometry geo = new StreamGeometry();
            using (StreamGeometryContext ctx = geo.Open())
            {
                Point start = PointOnArc(centre, radius, startDeg);
                Point end = PointOnArc(centre, radius, endDeg);
                ctx.BeginFigure(start, false, false);
                ctx.ArcTo(end, new Size(radius, radius), 0,
                    Math.Abs(endDeg - startDeg) > 180, SweepDirection.Clockwise, true, false);
            }
            geo.Freeze();
            return geo;
        }

        private static Point PointOnArc(Point centre, double radius, double deg)
        {
            double rad = (deg - 90) * Math.PI / 180.0;
            return new Point(centre.X + radius * Math.Cos(rad), centre.Y + radius * Math.Sin(rad));
        }

        private static Color WithAlpha(Color c, byte a) => Color.FromArgb(a, c.R, c.G, c.B);
    }

    /// <summary>
    /// State mark. Vector micro-glyphs at 10px for density; the ASCII pixel glyph family
    /// (borrowed from the seal device in the material) is used at large sizes instead.
    /// </summary>
    public sealed class StateMark : FrameworkElement
    {
        public StatusToken Token { get; set; }
        public Color Colour { get; set; }
        public double Phase { get; set; }
        public bool ReducedMotion { get; set; }
        public double SizePx { get; set; } = 10;

        protected override void OnRender(DrawingContext dc)
        {
            double s = SizePx;
            double c = s / 2;
            Point centre = new Point(ActualWidth / 2, ActualHeight / 2);
            Pen pen = new Pen(new SolidColorBrush(Colour), 1.35) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            pen.Freeze();
            SolidColorBrush fill = new SolidColorBrush(Colour);
            fill.Freeze();

            switch (Token)
            {
                case StatusToken.Pending:
                    dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(120, Colour.R, Colour.G, Colour.B)), 1.2), centre, c - 1, c - 1);
                    break;
                case StatusToken.Running:
                    {
                        // 14px open ring, 270 degree, matching the shipped diagnosis window spec.
                        double r = Math.Max(6, c);
                        double start = Phase * 360.0;
                        StreamGeometry geo = new StreamGeometry();
                        using (StreamGeometryContext ctx = geo.Open())
                        {
                            Point p0 = ArcPoint(centre, r, start);
                            Point p1 = ArcPoint(centre, r, start + 270);
                            ctx.BeginFigure(p0, false, false);
                            ctx.ArcTo(p1, new Size(r, r), 0, true, SweepDirection.Clockwise, true, false);
                        }
                        geo.Freeze();
                        Pen ring = new Pen(fill, 1.6) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
                        ring.Freeze();
                        dc.DrawGeometry(null, ring, geo);
                        break;
                    }
                case StatusToken.Pass:
                    dc.DrawLine(pen, new Point(centre.X - 3.4, centre.Y + 0.2), new Point(centre.X - 1.0, centre.Y + 2.6));
                    dc.DrawLine(pen, new Point(centre.X - 1.0, centre.Y + 2.6), new Point(centre.X + 3.6, centre.Y - 2.8));
                    break;
                case StatusToken.Warn:
                    dc.DrawLine(pen, new Point(centre.X, centre.Y - 3.6), new Point(centre.X, centre.Y + 0.8));
                    dc.DrawEllipse(fill, null, new Point(centre.X, centre.Y + 3.2), 1.0, 1.0);
                    break;
                case StatusToken.Fail:
                    dc.DrawLine(pen, new Point(centre.X - 3.2, centre.Y - 3.2), new Point(centre.X + 3.2, centre.Y + 3.2));
                    dc.DrawLine(pen, new Point(centre.X + 3.2, centre.Y - 3.2), new Point(centre.X - 3.2, centre.Y + 3.2));
                    break;
                case StatusToken.Skipped:
                    dc.DrawLine(pen, new Point(centre.X - 3.4, centre.Y), new Point(centre.X + 3.4, centre.Y));
                    break;
                case StatusToken.Unsupported:
                    dc.DrawEllipse(null, new Pen(fill, 1.2), centre, c - 0.8, c - 0.8);
                    dc.DrawLine(pen, new Point(centre.X - 1.6, centre.Y - 0.6), new Point(centre.X + 1.6, centre.Y - 0.6));
                    break;
            }
        }

        private static Point ArcPoint(Point centre, double r, double deg)
        {
            double rad = (deg - 90) * Math.PI / 180.0;
            return new Point(centre.X + r * Math.Cos(rad), centre.Y + r * Math.Sin(rad));
        }
    }

    public enum StatusToken
    {
        Pending,
        Running,
        Pass,
        Warn,
        Fail,
        Skipped,
        Unsupported
    }

    /// <summary>
    /// A 1px vertical light seam between two regions, with the accent bleeding into the dark side.
    /// Taken from the two poster frames: the seam is where the only saturated colour lives, so
    /// the panel boundary needs no border at all.
    /// </summary>
    public sealed class Seam : FrameworkElement
    {
        public Color Colour { get; set; }
        public bool BleedRight { get; set; } = true;
        public double BleedWidth { get; set; } = 26;

        protected override Size MeasureOverride(Size availableSize)
            => new Size(BleedWidth + 2, double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);

        protected override Size ArrangeOverride(Size finalSize) => finalSize;

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0)
            {
                return;
            }

            double x = BleedRight ? 0.5 : w - 0.5;
            LinearGradientBrush bleed = new LinearGradientBrush
            {
                StartPoint = new Point(BleedRight ? 0 : 1, 0),
                EndPoint = new Point(BleedRight ? 1 : 0, 0),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(52, Colour.R, Colour.G, Colour.B), 0),
                    new GradientStop(Color.FromArgb(0, Colour.R, Colour.G, Colour.B), 1)
                }
            };
            bleed.Freeze();
            double bw = Math.Min(BleedWidth, w);
            double bx = BleedRight ? 0 : w - bw;
            dc.DrawRectangle(bleed, null, new Rect(bx, 0, bw, h));

            LinearGradientBrush line = new LinearGradientBrush
            {
                StartPoint = new Point(0, 0),
                EndPoint = new Point(0, 1),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, Colour.R, Colour.G, Colour.B), 0),
                    new GradientStop(Color.FromArgb(210, Colour.R, Colour.G, Colour.B), 0.18),
                    new GradientStop(Color.FromArgb(240, Colour.R, Colour.G, Colour.B), 0.82),
                    new GradientStop(Color.FromArgb(0, Colour.R, Colour.G, Colour.B), 1)
                }
            };
            line.Freeze();
            dc.DrawRectangle(line, null, new Rect(x, 0, 1, h));
        }
    }

    /// <summary>
    /// Very large, very soft radial field used as ambient light behind a composition.
    /// One big low-frequency shape, never a gradient mesh (鐢绘硶鍘熷垯 1: flat layers).
    /// </summary>
    public sealed class SoftDisc : FrameworkElement
    {
        public Color Colour { get; set; }
        public double InnerAlpha { get; set; } = 0.16;
        public double MidStop { get; set; } = 0.55;

        protected override void OnRender(DrawingContext dc)
        {
            if (ActualWidth <= 0 || ActualHeight <= 0)
            {
                return;
            }
            RadialGradientBrush b = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb((byte)(255 * InnerAlpha), Colour.R, Colour.G, Colour.B), 0),
                    new GradientStop(Color.FromArgb((byte)(255 * InnerAlpha * 0.5), Colour.R, Colour.G, Colour.B), MidStop),
                    new GradientStop(Color.FromArgb(0, Colour.R, Colour.G, Colour.B), 1)
                }
            };
            b.Freeze();
            dc.DrawEllipse(b, null, new Point(ActualWidth / 2, ActualHeight / 2), ActualWidth / 2, ActualHeight / 2);
        }
    }

    /// <summary>
    /// Point-lattice: one dot per concluded check on a polar lattice.
    /// Dot radius = sqrt(sample count) (real evidence field); dot lightness = state.
    /// Density and order come from the contract ordering, not from randomness.
    /// </summary>
    public sealed class PointLattice : FrameworkElement
    {
        public IReadOnlyList<(double AngleDeg, double RadiusFactor, double Weight, Color Colour, bool Emissive)> Points { get; set; }
            = Array.Empty<(double, double, double, Color, bool)>();
        public Color RailColour { get; set; }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth;
            double h = ActualHeight;
            if (w <= 0 || h <= 0 || Points.Count == 0)
            {
                return;
            }
            Point centre = new Point(w / 2, h / 2);
            double maxR = Math.Min(w, h) / 2 - 10;

            Pen rail = new Pen(new SolidColorBrush(Color.FromArgb(52, RailColour.R, RailColour.G, RailColour.B)), 1);
            rail.Freeze();
            dc.DrawEllipse(null, rail, centre, maxR * 0.40, maxR * 0.40);
            dc.DrawEllipse(null, rail, centre, maxR * 0.63, maxR * 0.63);
            dc.DrawEllipse(null, rail, centre, maxR * 0.84, maxR * 0.84);
            dc.DrawEllipse(null, rail, centre, maxR * 0.995, maxR * 0.995);

            foreach ((double angleDeg, double radiusFactor, double weight, Color colour, bool emissive) in Points)
            {
                double rad = (angleDeg - 90) * Math.PI / 180.0;
                double rr = maxR * radiusFactor;
                Point p = new Point(centre.X + rr * Math.Cos(rad), centre.Y + rr * Math.Sin(rad));

                if (emissive)
                {
                    RadialGradientBrush halo = new RadialGradientBrush
                    {
                        GradientStops =
                        {
                            new GradientStop(Color.FromArgb(110, colour.R, colour.G, colour.B), 0),
                            new GradientStop(Color.FromArgb(0, colour.R, colour.G, colour.B), 1)
                        }
                    };
                    halo.Freeze();
                    dc.DrawEllipse(halo, null, p, weight * 4.2, weight * 4.2);
                }

                dc.DrawEllipse(new SolidColorBrush(colour), null, p, weight, weight);
            }
        }
    }

}
