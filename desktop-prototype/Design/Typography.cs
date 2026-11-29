using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using Cab.Direction.Model;

namespace Cab.Direction.Design
{
    /// <summary>
    /// Type scale and grid. One scale, used by every direction, so the three can be compared
    /// on information architecture rather than on arbitrary font sizes.
    /// Base grid 4px; vertical rhythm 4/8/12/16/24/32/48; long-form CJK leading from the
    /// reference material (CJK body ~1.7x, UI rows ~1.5x, Latin inside CJK at 0.92x optical size).
    /// </summary>
    public static class Typography
    {
        public const double Grid = 4;
        public const double Baseline = 4;

        public static readonly FontFamily Ui =
            new FontFamily("Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI");

        public static readonly FontFamily UiCjk =
            new FontFamily("Microsoft YaHei UI, Segoe UI Variable Text, Segoe UI");

        public static readonly FontFamily Mono =
            new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI");

        public static readonly double[] Spacing = { 2, 4, 8, 12, 16, 24, 32, 48, 64 };

        public static double Snap(double v) => Math.Round(v / Grid) * Grid;
    }
}
