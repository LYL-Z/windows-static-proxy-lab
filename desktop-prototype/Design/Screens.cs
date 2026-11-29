using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Cab.Direction.Model;

namespace Cab.Direction.Design
{
    /// <summary>
    /// Builds the comparables. All four directions share the same frame, the same content
    /// (the 10 contract checks) and the same type scale; what changes is the visual language.
    /// </summary>
    public static class Screens
    {
        public const int W = 1280;
        public const int H = 800;
        private const double HeaderH = 56;
        private const double FooterH = 36;

        public static FrameworkElement Build(string direction, ThemeKind theme, bool running)
        {
            Palette p = Palette.For(direction, theme);
            IReadOnlyList<CheckItem> items = running ? PrototypeData.Running() : PrototypeData.Concluded();
            HealthModel model = HealthModel.FromItems(items);

            Grid content = direction switch
            {
                "A" => DirectionA(p, model),
                "B" => DirectionB(p, model),
                "C" => DirectionC(p, model),
                _ => DirectionD(p, model, running)
            };

            Grid root = new Grid { Background = new SolidColorBrush(p.Surface0C), Width = W, Height = H };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderH) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(FooterH) });

            FrameworkElement header = Header(p, direction, running);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            Grid.SetRow(content, 1);
            root.Children.Add(content);

            FrameworkElement footer = Footer(p, direction, theme, running);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            TextOptions.SetTextFormattingMode(root, TextFormattingMode.Display);
            TextOptions.SetTextRenderingMode(root, TextRenderingMode.Grayscale);
            return root;
        }

        // ---------------------------------------------------------------- frame

        private static FrameworkElement Header(Palette p, string direction, bool running)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock wordmark = Ui.Text(Ui.Track("CAB"), 13, p.InkC, Ui.Semi, Typography.Mono);
            wordmark.Margin = new Thickness(0);

            StackPanel left = Ui.Stack(Orientation.Horizontal, 14,
                wordmark,
                Ui.VHair(p.LineStrongC, 13, 0.85),
                Ui.Cjk("首页", 12.5, p.InkMutedC, Ui.Reg),
                Ui.Cjk("/", 12.5, p.InkFaintC, Ui.Reg, 0.7),
                Ui.Cjk("诊断", 12.5, running ? p.InkC : p.InkMutedC, running ? Ui.Med : Ui.Reg));
            left.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(left, 0);
            g.Children.Add(left);

            StackPanel right = Ui.Stack(Orientation.Horizontal, 10,
                Ui.Chip("PROTO", p.InkFaintC, p.LineC),
                Ui.Mono(p.Dark ? "夜间" : "日间", 10.5, p.InkFaintC));
            right.VerticalAlignment = VerticalAlignment.Center;
            right.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(right, 1);
            g.Children.Add(right);

            Border wrap = new Border
            {
                Padding = new Thickness(36, 0, 36, 0),
                BorderBrush = new SolidColorBrush(p.LineC) { Opacity = 0.55 },
                BorderThickness = new Thickness(0, 0, 0, 1),
                Child = g
            };
            return wrap;
        }

        private static FrameworkElement Footer(Palette p, string direction, ThemeKind theme, bool running)
        {
            string name = direction switch
            {
                "A" => "A 温暖自然",
                "B" => "B 精密工业",
                "C" => "C 空间科技",
                _ => "D 仪表级生命体"
            };

            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            TextBlock left = Ui.Cjk(
                "原型数据 PROTO · 形态由真实契约字段驱动（已得结论 / 样本数 / 耗时 / 事件数），非实时检测结果",
                10.5, p.InkFaintC, Ui.Reg, 0.85);
            Grid.SetColumn(left, 0);
            g.Children.Add(left);

            TextBlock right = Ui.Mono(
                name + " · " + (p.Dark ? "深色" : "浅色") + " · " + (running ? "诊断进行中" : "首页") + " · " + W + "×" + H,
                10.5, p.InkFaintC, 0.8);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(right, 1);
            g.Children.Add(right);

            return new Border
            {
                Padding = new Thickness(36, 0, 36, 0),
                BorderBrush = new SolidColorBrush(p.LineC) { Opacity = 0.4 },
                BorderThickness = new Thickness(0, 1, 0, 0),
                Child = g
            };
        }

        // ---------------------------------------------------------------- D: instrument organism

        private static Grid DirectionD(Palette p, HealthModel model, bool running)
        {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(536) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // ---- left: the organism
            Grid leftGrid = new Grid();
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            leftGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            StackPanel head = new StackPanel();
            head.Children.Add(Ui.Mono(Ui.Track("NETWORK STATE", true), 9.5, p.InkFaintC, 0.9));
            head.Children.Add(new Border { Height = 12 });
            head.Children.Add(Ui.Cjk(running ? "正在诊断" : Conclusion(model), 25, p.InkC, Ui.Med));
            head.Children.Add(new Border { Height = 8 });
            head.Children.Add(Ui.Cjk(
                running
                    ? "已得结论 " + model.Resolved + " / " + model.Total + " 项 · 事件 " + model.Incidents + " 次"
                    : "已得结论 " + model.Resolved + " / " + model.Total + " 项 · 跳过 " +
                      model.Items.Count(i => i.Status == Status.Skipped) + " 项",
                12.5, p.InkMutedC, Ui.Reg, 0.92));
            Grid.SetRow(head, 0);
            leftGrid.Children.Add(head);

            RimOrganism organism = new RimOrganism
            {
                Fraction = model.Progress,
                Aperture = model.Aperture,
                Accent = p.WorstColour(model.Worst),
                Counter = p.InkFaintC,
                BodyTop = p.C(p.Dark ? p.Surface2 : p.Surface1),
                BodyBottom = p.C(p.Dark ? p.Surface1 : p.Surface0),
                ApertureColor = p.Dark ? p.WorstColour(model.Worst) : p.InkC,
                ApertureRecess = !p.Dark,
                Live = running,
                Phase = 0.35,
                ReducedMotion = false,
                Width = 292,
                Height = 292,
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(-8, 6, 0, 0)
            };
            Grid.SetRow(organism, 1);
            leftGrid.Children.Add(organism);

            Grid metrics = new Grid();
            for (int i = 0; i < 3; i++)
            {
                metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            }
            AddMetric(metrics, 0, p, model.Resolved + " / " + model.Total, "已得结论");
            AddMetric(metrics, 1, p, model.Incidents.ToString(), "证据事件");
            AddMetric(metrics, 2, p, model.Worst == Status.Pending ? "—" : Ui.StatusWord(model.Worst), "最差结论");
            Grid.SetRow(metrics, 2);
            leftGrid.Children.Add(metrics);

            Border left = new Border
            {
                Padding = new Thickness(44, 34, 40, 30),
                Child = leftGrid
            };
            Grid.SetColumn(left, 0);
            g.Children.Add(left);

            // ---- right: the checklist, separated by a light seam, not a border
            Grid rightGrid = new Grid();
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rightGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid head2 = new Grid();
            head2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            head2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            head2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            head2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            head2.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            string[] heads = { "", "检查组", "样本", "状态", "耗时 ms" };
            for (int i = 0; i < heads.Length; i++)
            {
                TextBlock h = Ui.Cjk(heads[i], 10.5, p.InkFaintC, Ui.Med);
                h.HorizontalAlignment = i >= 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                Grid.SetColumn(h, i);
                head2.Children.Add(h);
            }
            Grid.SetRow(head2, 0);
            rightGrid.Children.Add(head2);

            StackPanel rows = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            for (int i = 0; i < model.Items.Count; i++)
            {
                CheckItem item = model.Items[i];
                rows.Children.Add(new Grid
                {
                    Height = 42,
                    Children =
                    {
                        Ui.Row(p, item, 22, 42, true, 13, null, true)
                    }
                });
                if (i < model.Items.Count - 1)
                {
                    rows.Children.Add(Ui.Hair(p.LineC, 0.7));
                }
            }
            Grid.SetRow(rows, 1);
            rightGrid.Children.Add(rows);

            StackPanel foot = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            foot.Children.Add(Ui.Hair(p.LineStrongC, 0.9));
            foot.Children.Add(new Border { Height = 10 });
            string line = running
                ? "正在执行： " + FocusName(model) + "　·　每一项都要拿到证据才算有结论，待检项不计入进度"
                : "结论： 1 项失败（UDP 2019 无响应）、2 项需复核；未支持项不计为通过";
            foot.Children.Add(Ui.Cjk(line, 11.5, p.InkMutedC, Ui.Reg, 0.9));
            foot.Children.Add(new Border { Height = 6 });
            foot.Children.Add(Ui.Cjk(
                "弧长 = 已得结论 / 10　孔径亮度 = 1 − 已结论中异常占比　弧色 = 最差结论",
                10.5, p.InkFaintC, Ui.Reg, 0.8));
            Grid.SetRow(foot, 2);
            rightGrid.Children.Add(foot);

            Border right = new Border
            {
                Padding = new Thickness(34, 32, 36, 24),
                Background = new SolidColorBrush(p.Surface1C),
                Child = rightGrid
            };
            Grid.SetColumn(right, 1);
            g.Children.Add(right);

            Seam seam = new Seam
            {
                Colour = p.WorstColour(model.Worst),
                BleedRight = true,
                BleedWidth = 30,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch
            };
            Grid.SetColumn(seam, 1);
            Grid.SetZIndex(seam, 10);
            g.Children.Add(seam);

            return g;
        }

        private static void AddMetric(Grid metrics, int column, Palette p, string value, string label)
        {
            StackPanel s = new StackPanel();
            s.Children.Add(Ui.Mono(value, 17, p.InkC, 0.95));
            s.Children.Add(new Border { Height = 2 });
            s.Children.Add(Ui.Cjk(label, 10.5, p.InkFaintC, Ui.Reg, 0.9));
            Grid.SetColumn(s, column);
            metrics.Children.Add(s);
        }

        private static string FocusName(HealthModel model)
        {
            CheckItem? running = model.Items.FirstOrDefault(i => i.Status == Status.Running);
            return running is null ? "—" : running.Title;
        }

        private static string Conclusion(HealthModel model)
        {
            if (model.Worst == Status.Fail)
            {
                return "需要处理";
            }
            if (model.Worst == Status.Warn)
            {
                return "基本可用";
            }
            return "连接正常";
        }

        // ---------------------------------------------------------------- A: warm natural

        private static Grid DirectionA(Palette p, HealthModel model)
        {
            Grid g = new Grid();

            Grid inner = new Grid { Margin = new Thickness(78, 44, 78, 22) };
            inner.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            inner.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Grid top = new Grid { HorizontalAlignment = HorizontalAlignment.Left };
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(600) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(188) });

            StackPanel text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Ui.Mono(Ui.Track("NETWORK", true), 9.5, p.InkFaintC, 0.9));
            text.Children.Add(new Border { Height = 14 });
            text.Children.Add(Ui.Cjk(Conclusion(model), 31, p.InkC, Ui.Reg));
            text.Children.Add(new Border { Height = 10 });
            text.Children.Add(Ui.Cjk(
                "十项检查，两处想请你留意：可达性 6/8，上传偏低。",
                13.5, p.InkMutedC, Ui.Reg, 0.95));
            Grid.SetColumn(text, 0);
            top.Children.Add(text);

            // One soft warm field, local to the ring. Two overlapping low-alpha discs read as a
            // single light source without a gradient mesh; kept tight so it never washes the page.
            Grid ringCell = new Grid { Height = 160, Width = 160, HorizontalAlignment = HorizontalAlignment.Right };
            ringCell.Children.Add(new SoftDisc
            {
                Colour = OklchPalette.Colour(Role.Key, p.Theme),
                InnerAlpha = p.Dark ? 0.26 : 0.30,
                Width = 214,
                Height = 214,
                Margin = new Thickness(-27, -27, -27, -27)
            });
            ringCell.Children.Add(new RimOrganism
            {
                Fraction = model.Progress,
                Aperture = model.Aperture,
                Accent = OklchPalette.Colour(Role.Key, p.Theme),
                Counter = p.InkFaintC,
                BodyTop = p.Surface1C,
                BodyBottom = p.Surface0C,
                ApertureColor = p.Dark ? OklchPalette.Colour(Role.Key, p.Theme) : p.InkC,
                ApertureRecess = !p.Dark,
                OutlineAlpha = p.Dark ? (byte)46 : (byte)120,
                Width = 146,
                Height = 146,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetColumn(ringCell, 1);
            top.Children.Add(ringCell);

            Grid.SetRow(top, 0);
            inner.Children.Add(top);

            StackPanel list = new StackPanel { Margin = new Thickness(0, 24, 0, 0) };
            foreach (CheckItem item in model.Items)
            {
                Grid row = new Grid { Height = 43 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(214) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });

                StateMark mark = new StateMark
                {
                    Token = Ui.Token(item.Status),
                    Colour = item.Status == Status.Fail || item.Status == Status.Warn
                        ? p.StateColour(item.Status)
                        : p.StateColourEmissive(item.Status),
                    SizePx = item.Status == Status.Running ? 14 : 9,
                    Phase = 0.35,
                    Width = 18,
                    Height = 18,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                Grid.SetColumn(mark, 0);
                row.Children.Add(mark);

                StackPanel nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                nameStack.Children.Add(Ui.Cjk(item.Title, 13.5, p.InkC, Ui.Reg,
                    item.Status == Status.Pending ? 0.6 : 0.95));
                Grid.SetColumn(nameStack, 1);
                row.Children.Add(nameStack);

                TextBlock summary = Ui.Cjk(item.Summary, 11.5, p.InkFaintC, Ui.Reg, 0.85);
                summary.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(summary, 2);
                row.Children.Add(summary);

                TextBlock word = Ui.Cjk(Ui.StatusWord(item.Status), 11.5, p.StateColour(item.Status), Ui.Reg);
                word.VerticalAlignment = VerticalAlignment.Center;
                word.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(word, 3);
                row.Children.Add(word);

                TextBlock ms = Ui.Mono(item.DurationMs.ToString("N0"), 11, p.InkFaintC, 0.8);
                ms.VerticalAlignment = VerticalAlignment.Center;
                ms.HorizontalAlignment = HorizontalAlignment.Right;
                Grid.SetColumn(ms, 4);
                row.Children.Add(ms);

                list.Children.Add(row);
            }
            Grid.SetRow(list, 1);
            inner.Children.Add(list);

            g.Children.Add(inner);
            return g;
        }

        // ---------------------------------------------------------------- B: precision industrial

        private static Grid DirectionB(Palette p, HealthModel model)
        {
            Grid g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(150) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(88) });

            Color danger = OklchPalette.Colour(Role.Danger, p.Theme);
            Color brandDark = p.InkC;

            // top: brand mark + path schematic (function as visual)
            Grid top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(300) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            StackPanel id = new StackPanel();
            id.Children.Add(new Border
            {
                Width = 14,
                Height = 14,
                Background = new SolidColorBrush(danger),
                HorizontalAlignment = HorizontalAlignment.Left
            });
            id.Children.Add(new Border { Height = 12 });
            id.Children.Add(Ui.Text(Ui.Track("CAB DIAGNOSTICS", true), 11, brandDark, Ui.Med, Typography.Mono));
            id.Children.Add(new Border { Height = 6 });
            id.Children.Add(Ui.Cjk("网络诊断", 12, p.InkMutedC, Ui.Reg));
            Grid.SetColumn(id, 0);
            top.Children.Add(id);

            StackPanel rail = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            rail.Children.Add(Ui.Mono("PATH", 9.5, p.InkFaintC, 0.9));
            rail.Children.Add(new Border { Height = 8 });
            string[] hops = { "客户端 127.0.0.1", "系统代理设置", "本机引擎 :7890", "出口路径 203.0.x.x" };
            Status[] hopState = { Status.Pass, Status.Pass, Status.Warn, Status.Fail };
            for (int i = 0; i < hops.Length; i++)
            {
                Grid hop = new Grid { Height = 22 };
                hop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
                hop.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(232) });
                hop.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border dot = new Border
                {
                    Width = 6,
                    Height = 6,
                    Background = new SolidColorBrush(p.StateColour(hopState[i])),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                Grid.SetColumn(dot, 0);
                hop.Children.Add(dot);

                TextBlock label = Ui.Cjk(hops[i], 11.5, p.InkMutedC, Ui.Reg, 0.95);
                Grid.SetColumn(label, 1);
                hop.Children.Add(label);

                TextBlock st = Ui.Cjk(Ui.StatusWord(hopState[i]), 10.5, p.StateColour(hopState[i]), Ui.Reg);
                Grid.SetColumn(st, 2);
                hop.Children.Add(st);
                rail.Children.Add(hop);
            }
            Grid.SetColumn(rail, 1);
            top.Children.Add(rail);

            Border topWrap = new Border
            {
                Padding = new Thickness(40, 30, 40, 0),
                Child = top
            };
            Grid.SetRow(topWrap, 0);
            g.Children.Add(topWrap);

            // middle: the table
            Grid table = new Grid();
            table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            table.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Border topRule = new Border
            {
                Height = 2,
                Background = new SolidColorBrush(brandDark),
                VerticalAlignment = VerticalAlignment.Bottom
            };
            Grid.SetRow(topRule, 0);
            table.Children.Add(topRule);

            Grid headRow = new Grid { Height = 28 };
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            headRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
            string[] heads = { "", "检查组", "样本", "状态", "耗时 ms" };
            for (int i = 0; i < heads.Length; i++)
            {
                TextBlock h = Ui.Cjk(heads[i], 10.5, p.InkFaintC, Ui.Med);
                h.HorizontalAlignment = i >= 2 ? HorizontalAlignment.Right : HorizontalAlignment.Left;
                Grid.SetColumn(h, i);
                headRow.Children.Add(h);
            }
            Grid.SetRow(headRow, 0);
            table.Children.Add(headRow);

            StackPanel body = new StackPanel();
            for (int i = 0; i < model.Items.Count; i++)
            {
                CheckItem item = model.Items[i];
                body.Children.Add(new Grid
                {
                    Height = 37,
                    Children = { Ui.Row(p, item, 22, 37, true, 12.5, null, false) }
                });
                body.Children.Add(Ui.Hair(p.LineC, 0.85));
            }
            Grid.SetRow(body, 1);
            table.Children.Add(body);

            Border tableWrap = new Border { Padding = new Thickness(40, 6, 40, 0), Child = table };
            Grid.SetRow(tableWrap, 1);
            g.Children.Add(tableWrap);

            // bottom: four numbers
            Grid summary = new Grid();
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });

            AddBigNumber(summary, 0, p, model.Items.Count(i => i.Status == Status.Pass).ToString(), "通过", p.StateColour(Status.Pass));
            AddBigNumber(summary, 1, p, model.Items.Count(i => i.Status == Status.Warn).ToString(), "警告", p.StateColour(Status.Warn));
            AddBigNumber(summary, 2, p, model.Items.Count(i => i.Status == Status.Fail).ToString(), "失败", p.StateColour(Status.Fail));
            AddBigNumber(summary, 3, p, model.Items.Count(i => i.Status == Status.Unsupported).ToString(), "未支持", p.StateColour(Status.Unsupported));
            TextBlock note = Ui.Cjk("未支持不是通过。跳过不计入进度。", 11, p.InkFaintC, Ui.Reg, 0.9);
            note.VerticalAlignment = VerticalAlignment.Center;
            note.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(note, 4);
            summary.Children.Add(note);

            Border sumWrap = new Border
            {
                Padding = new Thickness(40, 0, 40, 0),
                BorderBrush = new SolidColorBrush(brandDark),
                BorderThickness = new Thickness(0, 2, 0, 0),
                Margin = new Thickness(0, 6, 0, 12),
                Child = summary
            };
            Grid.SetRow(sumWrap, 2);
            g.Children.Add(sumWrap);

            return g;
        }

        private static void AddBigNumber(Grid summary, int column, Palette p, string value, string label, Color colour)
        {
            StackPanel s = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 22, 0, 0) };
            TextBlock v = Ui.Text(value, 22, colour, Ui.Semi, Typography.Mono);
            s.Children.Add(v);
            s.Children.Add(Ui.Cjk(label, 10.5, p.InkMutedC, Ui.Reg, 0.9));
            Grid.SetColumn(s, column);
            summary.Children.Add(s);
        }

        // ---------------------------------------------------------------- C: space tech

        private static Grid DirectionC(Palette p, HealthModel model)
        {
            Grid g = new Grid();

            SoftDisc field = new SoftDisc
            {
                Colour = OklchPalette.Colour(Role.Brand, p.Theme),
                InnerAlpha = p.Dark ? 0.20 : 0.10,
                Width = 900,
                Height = 900,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, -230, -40)
            };
            g.Children.Add(field);

            Grid latticeHost = new Grid
            {
                Width = 620,
                Height = 620,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 26, -18)
            };
            latticeHost.Children.Add(new PointLattice
            {
                RailColour = p.InkFaintC,
                Points = BuildLattice(model, p),
                Width = 620,
                Height = 620
            });

            StackPanel core = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            TextBlock bigNumber = Ui.Text(
                model.Resolved + "/" + model.Total, 40, p.InkC, Ui.Med, Typography.Mono);
            bigNumber.HorizontalAlignment = HorizontalAlignment.Center;
            TextBlock bigLabel = Ui.Cjk("已得结论", 10.5, p.InkFaintC, Ui.Reg, 0.9);
            bigLabel.HorizontalAlignment = HorizontalAlignment.Center;
            core.Children.Add(bigNumber);
            core.Children.Add(bigLabel);
            latticeHost.Children.Add(core);

            TextBlock legend = Ui.Cjk(
                "距心 = 该项耗时占比　点径 = 样本数开方　色 = 状态",
                10.5, p.InkFaintC, Ui.Reg, 0.85);
            legend.HorizontalAlignment = HorizontalAlignment.Right;
            legend.VerticalAlignment = VerticalAlignment.Bottom;
            legend.Margin = new Thickness(0, 0, 34, 22);
            latticeHost.Children.Add(legend);

            g.Children.Add(latticeHost);

            // left: simulated glass panel
            Border glass = new Border
            {
                Width = 452,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Background = new SolidColorBrush(p.Surface1C) { Opacity = p.Dark ? 0.62 : 0.72 },
                BorderBrush = new SolidColorBrush(p.LineStrongC) { Opacity = 0.55 },
                BorderThickness = new Thickness(0, 0, 1, 0),
                Padding = new Thickness(40, 34, 36, 24)
            };

            StackPanel panel = new StackPanel();
            panel.Children.Add(Ui.Mono("CHECK GROUPS", 9.5, p.InkFaintC, 0.9));
            panel.Children.Add(new Border { Height = 12 });
            panel.Children.Add(Ui.Cjk(Conclusion(model), 24, p.InkC, Ui.Med));
            panel.Children.Add(new Border { Height = 6 });
            panel.Children.Add(Ui.Mono(
                model.Resolved + " / " + model.Total + " resolved · " + model.Incidents + " incidents",
                11, p.InkFaintC, 0.9));
            panel.Children.Add(new Border { Height = 18 });

            for (int i = 0; i < model.Items.Count; i++)
            {
                CheckItem item = model.Items[i];
                Grid row = new Grid { Height = 34 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                StateMark mark = new StateMark
                {
                    Token = Ui.Token(item.Status),
                    Colour = p.StateColourEmissive(item.Status),
                    SizePx = item.Status == Status.Running ? 14 : 9,
                    Phase = 0.35,
                    Width = 18,
                    Height = 18,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                Grid.SetColumn(mark, 0);
                row.Children.Add(mark);

                TextBlock name = Ui.Cjk(item.Title, 12.5, p.InkC, Ui.Reg,
                    item.Status == Status.Pending ? 0.55 : 0.92);
                Grid.SetColumn(name, 1);
                row.Children.Add(name);

                TextBlock word = Ui.Cjk(Ui.StatusWord(item.Status), 11, p.StateColour(item.Status), Ui.Reg);
                Grid.SetColumn(word, 2);
                row.Children.Add(word);
                panel.Children.Add(row);
            }

            glass.Child = panel;
            g.Children.Add(glass);

            Seam seam = new Seam
            {
                Colour = p.WorstColour(model.Worst),
                BleedRight = true,
                BleedWidth = 36,
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                Margin = new Thickness(452, 0, 0, 0)
            };
            g.Children.Add(seam);

            return g;
        }

        private static List<(double AngleDeg, double RadiusFactor, double Weight, Color Colour, bool Emissive)> BuildLattice(
            HealthModel model, Palette p)
        {
            List<(double, double, double, Color, bool)> points = new List<(double, double, double, Color, bool)>();
            int maxDur = Math.Max(1, model.Items.Max(i => i.DurationMs));
            int maxSamples = Math.Max(1, model.Items.Max(i => i.Evidence.Samples));

            for (int i = 0; i < model.Items.Count; i++)
            {
                CheckItem item = model.Items[i];
                // Angle: contract order. Radius: this check's measured duration share.
                // Weight: sqrt(sample count) — a real evidence field.
                double angle = 360.0 * i / model.Items.Count + 18;
                double radius = 0.52 + 0.40 * (item.DurationMs / (double)maxDur);
                double weight = 1.4 + 3.0 * Math.Sqrt(item.Evidence.Samples / (double)maxSamples);
                points.Add((angle, radius, weight, p.StateColourEmissive(item.Status), p.Dark));
            }
            return points;
        }
    }
}
