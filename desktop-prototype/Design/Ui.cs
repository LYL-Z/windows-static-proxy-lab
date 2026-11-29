using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Cab.Direction.Model;

namespace Cab.Direction.Design
{
    /// <summary>Small construction helpers. No XAML: every pixel of every direction is code.</summary>
    public static class Ui
    {
        public static readonly FontWeight Reg = FontWeights.Normal;
        public static readonly FontWeight Med = FontWeights.Medium;
        public static readonly FontWeight Semi = FontWeights.SemiBold;

        public static TextBlock Text(
            string text, double size, Color colour, FontWeight weight,
            FontFamily? family = null, double opacity = 1.0)
        {
            TextBlock tb = new TextBlock
            {
                Text = text,
                FontSize = size,
                FontWeight = weight,
                FontFamily = family ?? Typography.Ui,
                Foreground = new SolidColorBrush(colour),
                VerticalAlignment = VerticalAlignment.Center
            };
            TextOptions.SetTextFormattingMode(tb, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(tb, TextRenderingMode.Grayscale);
            if (opacity < 1.0)
            {
                tb.Opacity = opacity;
            }
            return tb;
        }

        public static TextBlock Cjk(string text, double size, Color colour, FontWeight weight, double opacity = 1.0)
            => Text(text, size, colour, weight, Typography.UiCjk, opacity);

        public static TextBlock Mono(string text, double size, Color colour, double opacity = 1.0)
            => Text(text, size, colour, Reg, Typography.Mono, opacity);

        /// <summary>Wide tracking, the only way TextBlock can express it: hair spaces between glyphs.</summary>
        public static string Track(string text, bool wide = false)
        {
            string pad = wide ? "\u2009" : "\u200A";
            List<string> parts = new List<string>();
            foreach (char ch in text)
            {
                parts.Add(ch.ToString());
            }
            return string.Join(pad, parts);
        }

        public static StackPanel Stack(Orientation orientation, double spacing, params UIElement[] children)
        {
            StackPanel panel = new StackPanel { Orientation = orientation };
            for (int i = 0; i < children.Length; i++)
            {
                if (i > 0)
                {
                    if (orientation == Orientation.Horizontal)
                    {
                        children[i].SetValue(FrameworkElement.MarginProperty, new Thickness(spacing, 0, 0, 0));
                    }
                    else
                    {
                        children[i].SetValue(FrameworkElement.MarginProperty, new Thickness(0, spacing, 0, 0));
                    }
                }
                panel.Children.Add(children[i]);
            }
            return panel;
        }

        public static Border Pad(UIElement child, double left, double top, double right, double bottom)
            => new Border { Padding = new Thickness(left, top, right, bottom), Child = child };

        public static Border Pad(UIElement child, double all) => Pad(child, all, all, all, all);

        /// <summary>A 1px rule. Hairlines are the only structure allowed between rows.</summary>
        public static Border Hair(Color colour, double opacity = 1.0, double thickness = 1.0)
        {
            Border b = new Border
            {
                Height = thickness,
                Background = new SolidColorBrush(colour) { Opacity = opacity },
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };
            return b;
        }

        public static Border VHair(Color colour, double length, double opacity = 1.0)
            => new Border
            {
                Width = 1,
                Height = length,
                Background = new SolidColorBrush(colour) { Opacity = opacity },
                VerticalAlignment = VerticalAlignment.Center,
                SnapsToDevicePixels = true
            };

        public static Border Chip(string text, Color fg, Color border, double size = 10.5)
            => new Border
            {
                BorderBrush = new SolidColorBrush(border),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 2, 7, 2),
                VerticalAlignment = VerticalAlignment.Center,
                Child = Mono(text, size, fg)
            };

        public static string StatusWord(Status status) => status switch
        {
            Status.Pending => "待检",
            Status.Running => "执行中",
            Status.Pass => "通过",
            Status.Warn => "警告",
            Status.Fail => "失败",
            Status.Skipped => "跳过",
            Status.Unsupported => "未支持",
            _ => ""
        };

        public static StatusToken Token(Status status) => status switch
        {
            Status.Pending => StatusToken.Pending,
            Status.Running => StatusToken.Running,
            Status.Pass => StatusToken.Pass,
            Status.Warn => StatusToken.Warn,
            Status.Fail => StatusToken.Fail,
            Status.Skipped => StatusToken.Skipped,
            _ => StatusToken.Unsupported
        };

        /// <summary>
        /// One checklist row, shared by all four directions so the comparison is about identity,
        /// not about different information. Column widths are the caller's choice.
        /// </summary>
        public static Grid Row(
            Palette p, CheckItem item, double markColumn,
            double rowHeight, bool showSamples, double nameSize = 13.0, Color? overrideName = null,
            bool emissiveMarks = false)
        {
            Grid g = new Grid { Height = rowHeight };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(markColumn) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            if (showSamples)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            }
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });

            Color stateColour = p.StateColour(item.Status);
            Color markColour = emissiveMarks && p.Dark ? p.StateColourEmissive(item.Status) : stateColour;

            StateMark mark = new StateMark
            {
                Token = Ui.Token(item.Status),
                Colour = markColour,
                SizePx = item.Status == Status.Running ? 14 : 10,
                Phase = 0.35
            };
            mark.HorizontalAlignment = HorizontalAlignment.Left;
            mark.VerticalAlignment = VerticalAlignment.Center;
            mark.Width = 18;
            mark.Height = 18;
            Grid.SetColumn(mark, 0);
            g.Children.Add(mark);

            TextBlock name = Cjk(item.Title, nameSize, overrideName ?? p.InkC,
                item.Status == Status.Pending ? Reg : Med,
                item.Status == Status.Pending ? 0.62 : 0.94);
            Grid.SetColumn(name, 1);
            g.Children.Add(name);

            int col = 2;
            if (showSamples)
            {
                TextBlock samples = Mono(item.Evidence.Samples.ToString("00"), 11.5, p.InkFaintC, 0.85);
                samples.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(samples, col);
                g.Children.Add(samples);
                col++;
            }

            TextBlock word = Cjk(Ui.StatusWord(item.Status), 11.5, stateColour,
                item.Status is Status.Fail or Status.Warn ? Med : Reg);
            word.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(word, col);
            g.Children.Add(word);
            col++;

            string duration = item.Status == Status.Pending ? "—" : item.DurationMs.ToString("N0");
            TextBlock ms = Mono(duration, 11.5, p.InkMutedC, item.Status == Status.Pending ? 0.5 : 0.9);
            ms.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(ms, col);
            g.Children.Add(ms);

            return g;
        }
    }
}
