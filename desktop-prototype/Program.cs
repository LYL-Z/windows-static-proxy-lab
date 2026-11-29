using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Cab.Direction.Design;

namespace Cab.Direction
{
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Dictionary<string, string> options = Parse(args);
            if (options.ContainsKey("print-tokens"))
            {
                PrintTokens();
                return 0;
            }

            Application app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };

            if (options.TryGetValue("render", out string? outDir))
            {
                string dir = Path.GetFullPath(string.IsNullOrWhiteSpace(outDir) ? "screenshots" : outDir);
                Directory.CreateDirectory(dir);
                List<string> written = RenderAll(dir);
                foreach (string path in written)
                {
                    Console.WriteLine(path);
                }
                Console.WriteLine("rendered " + written.Count + " frames into " + dir);
                return 0;
            }

            string direction = options.TryGetValue("dir", out string? d) ? d.ToUpperInvariant() : "D";
            ThemeKind theme = options.TryGetValue("theme", out string? t) && t.StartsWith("l", StringComparison.OrdinalIgnoreCase)
                ? ThemeKind.Light
                : ThemeKind.Dark;
            bool running = options.TryGetValue("state", out string? s) && s.StartsWith("run", StringComparison.OrdinalIgnoreCase);
            bool topmost = options.ContainsKey("topmost");

            ShowLive(app, direction, theme, running, topmost);

            app.Run();
            return 0;
        }

        private static Dictionary<string, string> Parse(string[] args)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (!a.StartsWith("--", StringComparison.Ordinal))
                {
                    continue;
                }
                string key = a.Substring(2);
                string value = "";
                int eq = key.IndexOf('=');
                if (eq >= 0)
                {
                    value = key.Substring(eq + 1);
                    key = key.Substring(0, eq);
                }
                else if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    value = args[i + 1];
                    i++;
                }
                map[key] = value;
            }
            return map;
        }

        private static readonly (string Direction, ThemeKind Theme, bool Running, string File)[] Frames =
        {
            ("A", ThemeKind.Light, false, "A-warm-natural-home-light.png"),
            ("A", ThemeKind.Dark, false, "A-warm-natural-home-dark.png"),
            ("B", ThemeKind.Light, false, "B-precision-industrial-home-light.png"),
            ("B", ThemeKind.Dark, false, "B-precision-industrial-home-dark.png"),
            ("C", ThemeKind.Light, false, "C-spatial-tech-home-light.png"),
            ("C", ThemeKind.Dark, false, "C-spatial-tech-home-dark.png"),
            ("D", ThemeKind.Light, false, "D-instrument-organism-home-light.png"),
            ("D", ThemeKind.Dark, false, "D-instrument-organism-home-dark.png"),
            ("D", ThemeKind.Light, true, "D-instrument-organism-running-light.png"),
            ("D", ThemeKind.Dark, true, "D-instrument-organism-running-dark.png")
        };

        private static List<string> RenderAll(string dir)
        {
            List<string> paths = new List<string>();
            foreach ((string direction, ThemeKind theme, bool running, string file) in Frames)
            {
                FrameworkElement screen = Screens.Build(direction, theme, running);
                string path = Path.Combine(dir, file);
                Render(screen, path);
                paths.Add(path);
            }
            return paths;
        }

        private static void Render(FrameworkElement screen, string path)
        {
            Size size = new Size(Screens.W, Screens.H);
            screen.Measure(size);
            screen.Arrange(new Rect(size));
            screen.UpdateLayout();

            RenderTargetBitmap bmp = new RenderTargetBitmap(
                Screens.W, Screens.H, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(screen);

            PngBitmapEncoder encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using FileStream fs = File.Create(path);
            encoder.Save(fs);
        }

        private static void ShowLive(Application app, string direction, ThemeKind theme, bool running, bool topmost)
        {
            Window window = new Window
            {
                Title = "CAB · 设计方向原型（T 切主题 / F1–F4 换方向 / S 切状态）",
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanMinimize,
                Background = Brushes.Black,
                SizeToContent = SizeToContent.Manual,
                Topmost = topmost,
                UseLayoutRounding = true
            };

            Rect area = SystemParameters.WorkArea;
            window.Width = Math.Min(1296, Math.Max(720, area.Width - 48));
            window.Height = Math.Min(856, Math.Max(520, area.Height - 48));

            string currentDir = direction;
            ThemeKind currentTheme = theme;
            bool currentRunning = running;

            void Rebuild()
            {
                // The design grid is 1280x800. On a 1366x768 laptop that does not fit, so the live
                // window scales the whole tree down instead of clipping it. Vector tree => the scale
                // is lossless for fills and strokes; text re-rasterises at the new size.
                Rect work = SystemParameters.WorkArea;
                double availW = Math.Max(640, work.Width - 24);
                double availH = Math.Max(480, work.Height - 24);
                FrameworkElement screen = Screens.Build(currentDir, currentTheme, currentRunning);
                Viewbox fit = new Viewbox
                {
                    Stretch = Stretch.Uniform,
                    StretchDirection = StretchDirection.DownOnly,
                    Child = screen,
                    MaxWidth = availW,
                    MaxHeight = availH
                };
                window.Content = fit;
            }

            window.KeyDown += (_, e) =>
            {
                switch (e.Key)
                {
                    case Key.T:
                        currentTheme = currentTheme == ThemeKind.Dark ? ThemeKind.Light : ThemeKind.Dark;
                        Rebuild();
                        break;
                    case Key.S:
                        currentRunning = !currentRunning;
                        Rebuild();
                        break;
                    case Key.F1:
                        currentDir = "A";
                        Rebuild();
                        break;
                    case Key.F2:
                        currentDir = "B";
                        Rebuild();
                        break;
                    case Key.F3:
                        currentDir = "C";
                        Rebuild();
                        break;
                    case Key.F4:
                        currentDir = "D";
                        Rebuild();
                        break;
                    case Key.Escape:
                        app.Shutdown();
                        break;
                }
            };

            Rebuild();
            window.Show();
        }

        private static void PrintTokens()
        {
            Console.WriteLine("role            light      dark       note");
            string[] roles =
            {
                "Surface0", "Surface1", "Surface2", "Line", "LineStrong",
                "Ink", "InkMuted", "InkFaint", "Brand", "Key",
                "Success", "Warn", "Danger", "Unsupported", "Skipped"
            };
            foreach (string r in roles)
            {
                Role role = Enum.Parse<Role>(r);
                string light = OklchPalette.Get(role, ThemeKind.Light).ToRgb().Hex;
                string dark = OklchPalette.Get(role, ThemeKind.Dark).ToRgb().Hex;
                Oklch lo = OklchPalette.Get(role, ThemeKind.Light);
                Oklch dk = OklchPalette.Get(role, ThemeKind.Dark);
                Console.WriteLine(string.Format(CultureInfo.InvariantCulture,
                    "{0,-14}  {1}  {2}   L {3:0.000}/{4:0.000}  C {5:0.000}/{6:0.000}  h {7:0}",
                    r, light, dark, lo.L, dk.L, lo.C, dk.C, lo.H));
            }
        }
    }
}
