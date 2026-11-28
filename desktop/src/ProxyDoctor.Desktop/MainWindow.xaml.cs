using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using ProxyDoctor.Desktop.Design;
using ProxyDoctor.Desktop.Instruments;
using WpfBorder = System.Windows.Controls.Border;
using WpfControl = System.Windows.Controls.Control;

namespace ProxyDoctor.Desktop;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _model = new();
    private readonly TranslateTransform _contentShift = new();
    private double _renderScale = 1.0;
    private string? _auditPath;
    private string? _tokenPath;
    private string? _verifyTokenPath;
    private string? _motionAuditPath;
    private string? _recordDirectory;
    private string? _captureSetDirectory;
    private string? _captureState;
    private int _expandRow;
    private double _scrollTo = -1;
    private int _recordSeconds = 18;
    private int _recordFps = 6;
    private System.Windows.Size? _layoutRequest;
    private FrameworkElement? _captureHost;
    private bool _minimisedSeen;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _model;
        ContentHost.RenderTransform = _contentShift;
        _model.ConfirmRecovery = ShowRecoveryConsent;
        _model.PropertyChanged += OnModelPropertyChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;
        ReadStartupArguments();
        SourceInitialized += (_, _) => ApplyWindowChrome(_model.Dark);
        StateChanged += OnWindowStateChanged;
        if (_model.Instrument is { } instrument) instrument.Completed += OnInstrumentCompleted;

        Loaded += async (_, _) =>
        {
            if (_tokenPath is not null) { WriteTokenTable(_tokenPath); ShutdownNow(); return; }
            if (_verifyTokenPath is not null) { WriteTokenVerification(_verifyTokenPath); ShutdownNow(); return; }

            _model.StartMonitor();
            Closed += (_, _) => _model.StopMonitor();
            if (App.Section is not null) _model.Section = App.Section;

            if (_recordDirectory is not null) { await RecordSequenceAsync(); ShutdownNow(); return; }
            if (_motionAuditPath is not null) { await MotionAuditAsync(); ShutdownNow(); return; }
            if (_captureSetDirectory is not null) { await CaptureSetAsync(); ShutdownNow(); return; }

            if (App.CapturePath is null && _auditPath is null)
            {
                await _model.DiagnoseCommand.ExecuteAsync(null);
                if (App.Recover) await _model.RunIsolatedRecoveryCommand.ExecuteAsync(null);
                return;
            }

            if (_auditPath is not null)
            {
                await _model.DiagnoseCommand.ExecuteAsync(null);
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                if (!PrepareLayoutHost()) { ShutdownNow(); return; }
                await File.WriteAllTextAsync(_auditPath, await AuditAllSectionsAsync());
            }

            if (App.CapturePath is not null)
            {
                _model.Section = App.Section ?? "overview";
                await RunForCaptureStateAsync();
                if (!PrepareLayoutHost()) { ShutdownNow(); return; }
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                await Dispatcher.InvokeAsync(SaveCapture, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            ShutdownNow();
        };
    }

    private static void ShutdownNow() =>
        System.Windows.Application.Current?.Shutdown();

    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ShellViewModel.Dark)) ApplyTheme(_model.Dark);
        if (args.PropertyName == nameof(ShellViewModel.Section)) AnimateSectionChange();
    }

    private void OnSystemParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName != nameof(SystemParameters.ClientAreaAnimation)) return;
        Motion.SyncEnabled();
        // Windows animation was just switched off (or on): settle every tween instead of leaving
        // half-finished values on screen, then drop the frame pump entirely.
        MotionPump.SettleAll();
    }

    /// <summary>
    /// Minimising stops decorative animation (the rim's breath, the glint, the rotating mark) but
    /// must not stop monitoring: the samples live on the ShellViewModel's own timers, which this
    /// handler never touches.
    /// </summary>
    private void OnWindowStateChanged(object? sender, EventArgs args)
    {
        var minimised = WindowState == WindowState.Minimized;
        if (minimised) _minimisedSeen = true;
        MotionPump.Suspended = minimised;
        if (minimised) MotionPump.SettleAll();
        else Rim?.Resume();
    }

    private void OnInstrumentCompleted(InstrumentReading reading)
    {
        // One settle pulse on the rim: the completion signal is motion, not a new colour.
        if (Rim is not null && MotionPump.Enabled) Rim.Pulse();
    }

    /// <summary>
    /// One real run, then every page is captured in both themes. A full diagnosis costs roughly a
    /// minute of real probing, so a per-screenshot process would spend that minute eight times.
    /// </summary>
    private async Task CaptureSetAsync()
    {
        var directory = _captureSetDirectory!;
        Directory.CreateDirectory(directory);
        await _model.DiagnoseCommand.ExecuteAsync(null);
        MotionPump.SettleAll();
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        if (!PrepareLayoutHost()) return;

        string[] sections = ["overview", "checks", "monitor", "privacy", "clients", "recovery", "events", "guide"];
        foreach (var section in sections)
            await CaptureSectionAsync(directory, section, "light");

        _model.Dark = true;
        await Task.Delay(300);
        foreach (var section in new[] { "overview", "checks", "clients", "recovery" })
            await CaptureSectionAsync(directory, section, "dark");
        _model.Dark = false;
        await Task.Delay(300);
    }

    private async Task CaptureSectionAsync(string directory, string section, string theme)
    {
        _model.Section = section;
        await Task.Delay(220);
        MotionPump.SettleAll();
        await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
        var name = section == "overview" ? "home" : section;
        SaveFrame(Path.Combine(directory, $"d-{name}-{theme}.png"));
    }

    /// <summary>
    /// The capture state decides where in the run the still frame is taken:
    ///   idle       no run at all (neutral aperture, zero evidence),
    ///   running    half-way through a real run (arc at the real concluded count),
    ///   cancelled  after the person pressed 取消检测 half-way through,
    ///   done       after the run finished (default).
    /// </summary>
    private async Task RunForCaptureStateAsync()
    {
        var state = (_captureState ?? "done").ToLowerInvariant();
        if (state == "idle") return;

        var run = _model.DiagnoseCommand.ExecuteAsync(null);
        if (state == "running")
        {
            var instrument = _model.Instrument!;
            var deadline = DateTimeOffset.Now.AddSeconds(150);
            var seenRunning = false;
            while (DateTimeOffset.Now < deadline)
            {
                if (instrument.IsRunning) seenRunning = true;
                if (seenRunning && instrument.Reading.Concluded >= 3) break;
                if (seenRunning && !instrument.IsRunning) break;   // finished sooner than expected
                await Task.Delay(100);
            }
            await Task.Delay(250);
            MotionPump.SettleAll();
            return;
        }

        if (state == "cancelled")
        {
            var instrument = _model.Instrument!;
            var deadline = DateTimeOffset.Now.AddSeconds(150);
            var seenRunning = false;
            while (DateTimeOffset.Now < deadline)
            {
                if (instrument.IsRunning) seenRunning = true;
                if (seenRunning && instrument.Reading.Concluded >= 2) break;
                if (seenRunning && !instrument.IsRunning) break;
                await Task.Delay(100);
            }
            instrument.CancelCommand.Execute(null);
            await run;
            await Task.Delay(200);
            MotionPump.SettleAll();
            return;
        }

        await run;
        MotionPump.SettleAll();
        if (_expandRow > 0)
        {
            // Deterministic still frame of one expanded check group (the disclosure animation has
            // already run; the audit measures the settled state).
            var rows = _model.Instrument!.Rows;
            if (_expandRow <= rows.Count) rows[_expandRow - 1].IsExpanded = true;
            await Task.Delay(400);
            MotionPump.SettleAll();
        }
        if (_scrollTo >= 0)
        {
            // Still frame of a scrolled viewport (the seven read-outs live below the fold at
            // 1280x800, so one screenshot scrolls to them).
            ContentScroll.ScrollToVerticalOffset(_scrollTo);
            await Task.Delay(350);
            MotionPump.SettleAll();
        }
    }

    /// <summary>
    /// F72: the person grants one isolated exercise for one target by clicking confirm
    /// in the dialog. Cancelling, closing the window or Esc grants nothing.
    /// </summary>
    private bool ShowRecoveryConsent(RecoveryConsentBrief brief)
    {
        var window = new RecoveryConsentWindow(brief) { Owner = this };
        return window.ShowDialog() == true;
    }

    /// <summary>
    /// Replaces the single merged theme bundle (Themes/Light.xaml or Themes/Dark.xaml). Every page,
    /// control template and the Diagnosis window resolve colours through DynamicResource, so this
    /// one swap repaints all of them; no page owns a colour, font or radius of its own.
    /// </summary>
    private void ApplyTheme(bool dark)
    {
        var resources = System.Windows.Application.Current?.Resources;
        if (resources is null) return;
        var merged = resources.MergedDictionaries;
        merged.Clear();
        merged.Add(new ResourceDictionary
        {
            Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative)
        });
        ApplyWindowChrome(dark);
    }

    /// <summary>
    /// Theme-aware title bar on Windows 11. Failure is ignored so the app still runs on older builds.
    /// </summary>
    private void ApplyWindowChrome(bool dark)
    {
        try
        {
            var handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            var value = dark ? 1 : 0;
            if (DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)) != 0)
                DwmSetWindowAttribute(handle, 19, ref value, sizeof(int));
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    private void AnimateSectionChange()
    {
        if (ContentHost is null || !Motion.Enabled) return;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var duration = Motion.Page;
        ContentHost.BeginAnimation(OpacityProperty,
            new DoubleAnimation(0.35, 1.0, duration) { EasingFunction = ease });
        _contentShift.BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(6, 0, duration) { EasingFunction = ease });
    }

    /// <summary>
    /// Developer/verification switches only; the shipped app starts with the defaults.
    ///   --theme light|dark    start theme (screenshots)
    ///   --size 1280x800       window size in DIPs (clipping checks)
    ///   --layout 1600x900     lay the client area out at this size even if the screen is smaller
    ///   --dpi 150             render the capture at 150% (no system setting is touched)
    ///   --demo                fixed sample data, no network probes (repeatable layout audits)
    ///   --audit path.txt      write the layout audit for every section, then exit
    /// </summary>
    private void ReadStartupArguments()
    {
        var args = Environment.GetCommandLineArgs();
        string? Value(string name)
        {
            for (var index = 0; index < args.Length - 1; index++)
                if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase))
                    return args[index + 1];
            return null;
        }

        var theme = Value("--theme");
        if (theme is not null) _model.Dark = string.Equals(theme, "dark", StringComparison.OrdinalIgnoreCase);
        if (Value("--demo") is not null) _model.Demo = true;

        var size = Value("--size");
        if (size is not null)
        {
            var parts = size.Split('x', 'X');
            if (parts.Length == 2 &&
                double.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var width) &&
                double.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var height))
            {
                Width = width;
                Height = height;
            }
        }

        if (int.TryParse(Value("--dpi"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var percent) &&
            percent is >= 100 and <= 400)
            _renderScale = percent / 100.0;

        if (Value("--layout") is { } layout && layout.Split('x', 'X') is { Length: 2 } layoutParts &&
            double.TryParse(layoutParts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var layoutWidth) &&
            double.TryParse(layoutParts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var layoutHeight) &&
            layoutWidth >= 480 && layoutHeight >= 360)
        {
            // A window with a sizing frame is clamped by Windows to the display's maximum track
            // size, so 1600x900 cannot be shown on the 1536-DIP-wide display used here. The whole
            // visual tree is laid out in an off-screen host of exactly this size instead.
            _layoutRequest = new System.Windows.Size(layoutWidth, layoutHeight);
        }

        _auditPath = Value("--audit");
        _tokenPath = Value("--print-tokens");
        _verifyTokenPath = Value("--verify-tokens");
        _motionAuditPath = Value("--motion-audit");
        _recordDirectory = Value("--record");
        _captureSetDirectory = Value("--capture-set");
        _captureState = Value("--capture-state");
        if (int.TryParse(Value("--expand-row"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var expandRow) &&
            expandRow is >= 0 and < 10)
            _expandRow = expandRow;
        if (double.TryParse(Value("--scroll-to"), NumberStyles.Float, CultureInfo.InvariantCulture, out var scrollTo) &&
            scrollTo is >= 0 and < 4000)
            _scrollTo = scrollTo;
        if (args.Contains("--motion", StringComparer.OrdinalIgnoreCase)) MotionPump.ForceEnabled = true;
        if (int.TryParse(Value("--record-seconds"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) &&
            seconds is >= 3 and <= 60)
            _recordSeconds = seconds;
        if (int.TryParse(Value("--record-fps"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var fps) &&
            fps is >= 2 and <= 30)
            _recordFps = fps;
        _model.FaultTarget = Value("--fault-target");
        _model.SkipNetworkProbes = args.Contains("--offline-areas", StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Prints the authored palette (OKLCH in, sRGB hex out) together with the WCAG contrast each
    /// foreground role actually reaches on the surface it is used on. This is the generator for
    /// Themes/Tokens.Light.xaml and Themes/Tokens.Dark.xaml and the evidence for the AA claims.
    /// </summary>
    private void WriteTokenTable(string path)
    {
        var builder = new StringBuilder();
        builder.AppendLine("# CAB palette — derived from OKLCH, printed from Themes/Palette.cs");
        builder.AppendLine("# role            light      dark       | light okLCH             | contrast on Surface");
        var surfaceLight = Design.Tokens.Colour(Design.Token.Surface, Design.ThemeKind.Light);
        var surfaceDark = Design.Tokens.Colour(Design.Token.Surface, Design.ThemeKind.Dark);
        foreach (Design.Token token in Enum.GetValues<Design.Token>())
        {
            var light = Design.Tokens.Get(token, Design.ThemeKind.Light);
            var dark = Design.Tokens.Get(token, Design.ThemeKind.Dark);
            builder.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-16} {1}  {2}  | okLCH({3:0.000} {4:0.000} {5:0.0})  | {6:0.00}:1 light / {7:0.00}:1 dark",
                Design.Tokens.Key(token), light.ToRgb().Hex, dark.ToRgb().Hex,
                light.L, light.C, light.H,
                Design.Oklab.Contrast(light.ToColor(), surfaceLight),
                Design.Oklab.Contrast(dark.ToColor(), surfaceDark)));
        }
        builder.AppendLine();
        builder.AppendLine("# WCAG AA checks — body text on the page surface");
        foreach (var pair in new (string Name, Design.Token Token)[]
                 {
                     ("TextPrimary", Design.Token.TextPrimary),
                     ("TextSecondary", Design.Token.TextSecondary),
                     ("TextTertiary/InkFaint", Design.Token.TextTertiary),
                     ("Brand", Design.Token.Brand),
                     ("Success", Design.Token.Success),
                     ("Warning", Design.Token.Warning),
                     ("Danger", Design.Token.Danger),
                     ("Unsupported", Design.Token.Unsupported)
                 })
        {
            var onLight = Design.Oklab.Contrast(Design.Tokens.Colour(pair.Token, Design.ThemeKind.Light), surfaceLight);
            var onDark = Design.Oklab.Contrast(Design.Tokens.Colour(pair.Token, Design.ThemeKind.Dark), surfaceDark);
            builder.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0,-22} light {1:0.00}:1  dark {2:0.00}:1  {3}",
                pair.Name, onLight, onDark, onLight >= 4.5 ? "AA pass" : "AA FAIL"));
        }
        builder.AppendLine(string.Format(CultureInfo.InvariantCulture,
            "OnBrand on Brand      light {0:0.00}:1  dark {1:0.00}:1",
            Design.Oklab.Contrast(Design.Tokens.Colour(Design.Token.OnBrand, Design.ThemeKind.Light),
                Design.Tokens.Colour(Design.Token.Brand, Design.ThemeKind.Light)),
            Design.Oklab.Contrast(Design.Tokens.Colour(Design.Token.OnBrand, Design.ThemeKind.Dark),
                Design.Tokens.Colour(Design.Token.Brand, Design.ThemeKind.Dark))));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, builder.ToString());
    }

    /// <summary>
    /// Re-derives every token and compares it with the brush the running application actually
    /// resolved. This is what keeps "the theme is defined in OKLab" from becoming a comment: any
    /// hand edit to Tokens.*.xaml that drifts from Palette.cs is reported here by name.
    /// </summary>
    private void WriteTokenVerification(string path)
    {
        var builder = new StringBuilder();
        var failures = 0;
        foreach (var dark in new[] { false, true })
        {
            var theme = Design.Tokens.Kind(dark);
            var bundle = dark ? "Themes/Dark.xaml" : "Themes/Light.xaml";
            var dictionary = new ResourceDictionary { Source = new Uri(bundle, UriKind.Relative) };
            foreach (Design.Token token in Enum.GetValues<Design.Token>())
            {
                var key = Design.Tokens.Key(token);
                var expected = Design.Tokens.Colour(token, theme);
                if (dictionary[key] is not SolidColorBrush brush)
                {
                    builder.AppendLine($"MISSING  {bundle}  {key}");
                    failures++;
                    continue;
                }
                var actual = brush.Color;
                if (actual.R != expected.R || actual.G != expected.G || actual.B != expected.B)
                {
                    failures++;
                    builder.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "DRIFT    {0}  {1}  xaml={2} palette=#{3:X2}{4:X2}{5:X2}",
                        bundle, key, actual, expected.R, expected.G, expected.B));
                }
            }
        }
        builder.AppendLine(failures == 0
            ? "tokens: OK — every brush equals its OKLCH derivation (0 drift)"
            : $"tokens: {failures} problems");

        // The defect this guards: the two themes used to carry two different brands
        // (light #8C4A32 at h40, dark #4CC2FF at h235 — 165 degrees apart). RecoveryConsentWindow
        // still binds App.Accent, so the alias itself is checked for both identity with Brand and
        // for staying inside the warm hue family.
        foreach (var dark in new[] { false, true })
        {
            var theme = Design.Tokens.Kind(dark);
            var bundle = dark ? "Themes/Dark.xaml" : "Themes/Light.xaml";
            var dictionary = new ResourceDictionary { Source = new Uri(bundle, UriKind.Relative) };
            if (dictionary["App.Accent"] is not SolidColorBrush accent)
            {
                builder.AppendLine($"MISSING  {bundle}  App.Accent");
                failures++;
                continue;
            }
            var brand = Design.Tokens.Colour(Design.Token.Brand, theme);
            var brandHue = Design.Oklab.FromColor(brand).H;
            var accentHue = Design.Oklab.FromColor(accent.Color).H;
            var same = accent.Color.R == brand.R && accent.Color.G == brand.G && accent.Color.B == brand.B;
            var warm = accentHue is > 0 and < 90;
            builder.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "App.Accent {0} = {1} hue {2:0.0}° · Brand hue {3:0.0}° · same={4} warmFamily={5}",
                bundle, accent.Color, accentHue, brandHue, same, warm));
            if (!same || !warm) failures++;
        }

        builder.AppendLine(failures == 0 ? "aliases: OK — both themes carry the same warm brand" : $"aliases: {failures} problems");
        builder.AppendLine($"clientAreaAnimation={SystemParameters.ClientAreaAnimation}");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, builder.ToString());
    }

    /// <summary>
    /// Records real animation frames straight out of the live visual tree while a real run is
    /// happening, so the demo clip is a sequence of true frames rather than a storyboard drawn for
    /// the camera. Frames are written as PNG and assembled with ffmpeg (desktop/docs/demo.md).
    /// </summary>
    private async Task RecordSequenceAsync()
    {
        var directory = _recordDirectory!;
        Directory.CreateDirectory(directory);
        foreach (var stale in Directory.GetFiles(directory, "frame-*.png")) File.Delete(stale);

        var totalFrames = Math.Max(2, _recordSeconds * _recordFps);
        var interval = TimeSpan.FromSeconds(1.0 / _recordFps);
        var started = DateTimeOffset.Now;
        var index = 0;
        var instrument = _model.Instrument!;
        // Timed operations, so the clip shows interaction and not only a passive run: expand one
        // check group, collapse it, open another page, come back home.
        var script = new (double At, Action Cue)[]
        {
            (5.0, () => { if (instrument.Rows.Count > 2) instrument.Rows[2].IsExpanded = true; }),
            (9.5, () => { if (instrument.Rows.Count > 2) instrument.Rows[2].IsExpanded = false; }),
            (11.5, () => _model.Section = "checks"),
            (14.5, () => _model.Section = "overview")
        };
        var cursor = 0;
        var run = _model.DiagnoseCommand.ExecuteAsync(null);
        while (DateTimeOffset.Now - started < TimeSpan.FromSeconds(_recordSeconds) && index < totalFrames)
        {
            await Task.Delay(interval);
            var elapsed = (DateTimeOffset.Now - started).TotalSeconds;
            while (cursor < script.Length && elapsed >= script[cursor].At)
            {
                script[cursor].Cue();
                cursor++;
            }
            SaveFrame(Path.Combine(directory, $"frame-{index:0000}.png"));
            index++;
        }
        // Settle the script if the loop exited before a cue was due.
        while (cursor < script.Length) { script[cursor].Cue(); cursor++; }
        await run;
        for (var extra = 0; extra < 2; extra++)
        {
            await Task.Delay(450);
            _model.Section = "overview";
            MotionPump.SettleAll();
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            SaveFrame(Path.Combine(directory, $"frame-{index:0000}.png"));
            index++;
        }
        await File.WriteAllTextAsync(Path.Combine(directory, "frames.txt"),
            $"frames={index}{Environment.NewLine}fps={_recordFps}{Environment.NewLine}seconds={_recordSeconds}{Environment.NewLine}");
    }

    private void SaveFrame(string path)
    {
        var root = _captureHost ?? Content as FrameworkElement;
        if (root is null || root.ActualWidth < 1 || root.ActualHeight < 1) return;
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
            96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>
    /// Proves the motion invariants that are easy to claim and hard to observe:
    ///   1. at rest the pump is NOT hooked (zero active animations, no Rendering handler);
    ///   2. while a run is in flight it IS hooked;
    ///   3. after the run it returns to zero, and minimising settles decoration while monitoring
    ///      keeps sampling.
    /// </summary>
    private async Task MotionAuditAsync()
    {
        var builder = new StringBuilder();
        void Record(string label) => builder.AppendLine(
            $"{label}: activeTickers={MotionPump.ActiveTickers} pumping={MotionPump.Pumping} " +
            $"kinds=[{MotionPump.ActiveKinds}] " +
            $"clientAreaAnimation={SystemParameters.ClientAreaAnimation} forced={MotionPump.ForceEnabled}");

        await Task.Delay(1200);
        MotionPump.SettleAll();
        await Task.Delay(600);
        Record("rest-before-run");

        var run = _model.DiagnoseCommand.ExecuteAsync(null);
        await Task.Delay(2500);
        Record("during-run");
        await run;
        await Task.Delay(2500);
        Record("rest-after-run");

        WindowState = WindowState.Minimized;
        await Task.Delay(400);
        Record("minimised");
        builder.AppendLine("windowStateChangedToMinimised=" + _minimisedSeen);
        builder.AppendLine("monitorTicksWhileMinimised=" + _model.MonitorTicks);
        WindowState = WindowState.Normal;
        await Task.Delay(600);
        Record("restored");
        MotionPump.SettleAll();
        await Task.Delay(600);
        Record("rest-final");

        Directory.CreateDirectory(Path.GetDirectoryName(_motionAuditPath!)!);
        await File.WriteAllTextAsync(_motionAuditPath!, builder.ToString());
    }

    /// <summary>
    /// A resizable window is clamped by Windows to the display's maximum track size, so a 1600x900
    /// client cannot exist on the 1536-DIP-wide display used for verification. When --layout asks for
    /// a size, move the visual tree into an off-screen host of exactly that size and lay it out there:
    /// the same styles, bindings and templates run, only the available client area differs.
    /// </summary>
    private bool PrepareLayoutHost()
    {
        if (_layoutRequest is not { } size) return true;
        if (Content is not UIElement content) return true;
        var host = new ContentControl
        {
            Width = size.Width,
            Height = size.Height,
            Background = (System.Windows.Media.Brush)FindResource("Surface"),
            DataContext = DataContext,
            FontFamily = FontFamily,
            FontSize = FontSize,
            Foreground = Foreground,
            HorizontalContentAlignment = System.Windows.HorizontalAlignment.Stretch,
            VerticalContentAlignment = System.Windows.VerticalAlignment.Stretch,
            UseLayoutRounding = true
        };
        Content = null;
        host.Content = content;
        host.Measure(size);
        host.Arrange(new Rect(size));
        host.UpdateLayout();
        _captureHost = host;
        return true;
    }

    private void SaveCapture()
    {
        var path = App.CapturePath;
        if (string.IsNullOrWhiteSpace(path)) return;
        // Render the client area, not the Window frame: ActualWidth/Height on Window include the
        // non-client title bar, which would leave a blank strip at the bottom of the PNG.
        var root = _captureHost ?? Content as FrameworkElement;
        if (root is null || root.ActualWidth < 1 || root.ActualHeight < 1) return;
        var width = root.ActualWidth;
        var height = root.ActualHeight;
        var pixelWidth = Math.Max(1, (int)Math.Ceiling(width * _renderScale));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(height * _renderScale));
        var bitmap = new RenderTargetBitmap(pixelWidth, pixelHeight, 96 * _renderScale, 96 * _renderScale,
            System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(root);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private async Task<string> AuditAllSectionsAsync()
    {
        string[] sections = ["overview", "checks", "monitor", "privacy", "clients", "recovery", "events", "guide"];
        var builder = new StringBuilder();
        foreach (var section in sections)
        {
            _model.Section = section;
            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            builder.AppendLine(AuditLayout(section));
            builder.AppendLine();
        }
        return builder.ToString();
    }

    /// <summary>
    /// Text-clipping audit. Every visible TextBlock is re-measured with FormattedText using the
    /// same typeface, size and LineHeight, then compared with the box the layout actually gave it.
    /// "clipped-x/y" means the text needs more room than the layout reserved; "overflow-x" means the
    /// element sits outside the client area (no horizontal scrolling is offered).
    /// </summary>
    private string AuditLayout(string section)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var root = _captureHost ?? Content as FrameworkElement;
        var builder = new StringBuilder();
        builder.AppendLine($"section={section}");
        builder.AppendLine($"theme={(_model.Dark ? "dark" : "light")}");
        builder.AppendLine($"windowDip={ActualWidth.ToString("0.#", CultureInfo.InvariantCulture)}x{ActualHeight.ToString("0.#", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"clientDip={(root?.ActualWidth ?? 0).ToString("0.#", CultureInfo.InvariantCulture)}x{(root?.ActualHeight ?? 0).ToString("0.#", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"viewport={(ContentScroll?.ActualWidth ?? 0).ToString("0.#", CultureInfo.InvariantCulture)}x{(ContentScroll?.ViewportHeight ?? 0).ToString("0.#", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"content={(ContentHost?.ActualWidth ?? 0).ToString("0.#", CultureInfo.InvariantCulture)}x{(ContentHost?.ActualHeight ?? 0).ToString("0.#", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"contentOverflow={Math.Max(0, (ContentHost?.ActualHeight ?? 0) - (ContentScroll?.ViewportHeight ?? 0)).ToString("0.#", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"pixelsPerDip={dpi.PixelsPerDip.ToString("0.###", CultureInfo.InvariantCulture)}");
        builder.AppendLine($"dpiAwareness={DescribeDpiAwareness()}");
        builder.AppendLine($"clientAreaAnimation={SystemParameters.ClientAreaAnimation}");
        builder.AppendLine($"motionTickers={MotionPump.ActiveTickers} motionPumpHooked={MotionPump.Pumping}");
        builder.AppendLine($"renderScale={_renderScale.ToString("0.##", CultureInfo.InvariantCulture)}");

        var checkedCount = 0;
        var issues = new List<string>();
        foreach (var text in FindVisualChildren<TextBlock>(root as DependencyObject ?? this))
        {
            // The off-screen layout host is not connected to a presentation source, so IsVisible can
            // be false for the whole tree; walk the visual parents instead.
            if (text.Visibility != Visibility.Visible || !IsEffectivelyVisible(text)) continue;
            if (string.IsNullOrWhiteSpace(text.Text) || text.ActualWidth < 1) continue;
            var contentWidth = text.ActualWidth - text.Padding.Left - text.Padding.Right;
            var contentHeight = text.ActualHeight - text.Padding.Top - text.Padding.Bottom;
            if (contentWidth < 1) continue;
            checkedCount++;
            try
            {
                var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
                var natural = new FormattedText(text.Text, CultureInfo.CurrentUICulture, System.Windows.FlowDirection.LeftToRight,
                    typeface, text.FontSize, System.Windows.Media.Brushes.Black, dpi.PixelsPerDip);
                if (!double.IsNaN(text.LineHeight) && text.LineHeight > 0)
                    natural.LineHeight = text.LineHeight;
                var naturalWidth = natural.WidthIncludingTrailingWhitespace;

                if (text.TextWrapping == TextWrapping.NoWrap)
                {
                    if (text.TextTrimming == TextTrimming.None && naturalWidth > contentWidth + 1.5)
                        issues.Add($"clipped-x \"{Excerpt(text.Text)}\" needs={naturalWidth:0.#} has={contentWidth:0.#}");
                }
                else if (naturalWidth > contentWidth + 1.5)
                {
                    // The layout really constrained this text: it needs more lines than it got.
                    // A TextTrimming value means ellipsis is deliberate, so it is not a defect.
                    natural.MaxTextWidth = contentWidth;
                    var needed = natural.Height;
                    if (text.TextTrimming != TextTrimming.None) continue;
                    if (!double.IsNaN(text.MaxHeight) && text.MaxHeight > 0 && needed > text.MaxHeight + 1.5)
                        issues.Add($"clipped-y \"{Excerpt(text.Text)}\" needs={needed:0.#} maxheight={text.MaxHeight:0.#}");
                    else if (contentHeight >= 1 && needed > contentHeight + 1.5)
                        issues.Add($"clipped-y \"{Excerpt(text.Text)}\" needs={needed:0.#} has={contentHeight:0.#}");
                }

                if (root is not null)
                {
                    var bounds = text.TransformToAncestor(root).TransformBounds(new Rect(text.RenderSize));
                    if (bounds.Right > root.ActualWidth + 1)
                        issues.Add($"overflow-x \"{Excerpt(text.Text)}\" right={bounds.Right:0.#} client={root.ActualWidth:0.#}");
                }
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
        }

        builder.AppendLine($"textblocks={checkedCount} issues={issues.Count}");
        foreach (var issue in issues.Take(40)) builder.AppendLine(issue);
        return builder.ToString();
    }

    private static bool IsEffectivelyVisible(DependencyObject element)
    {
        for (var current = element; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (current is UIElement ui && ui.Visibility != Visibility.Visible) return false;
            // A collapsed disclosure (MaxHeight 0) or a transparent overlay is not "on screen" for
            // a text-clipping audit even though WPF still measures its child.
            if (current is FrameworkElement fe && (fe.MaxHeight == 0 || fe.Height == 0 || fe.Opacity == 0)) return false;
            if (VisualTreeHelper.GetParent(current) is null) return true;
        }
        return true;
    }

    private static string Excerpt(string text)
    {
        var single = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        return single.Length <= 44 ? single : single[..44] + "…";
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var index = 0; index < count; index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var nested in FindVisualChildren<T>(child)) yield return nested;
        }
    }

    private static string DescribeDpiAwareness()
    {
        try
        {
            if (GetProcessDpiAwareness(IntPtr.Zero, out var awareness) != 0) return "unknown";
            return awareness switch
            {
                0 => "unaware",
                1 => "system-aware",
                2 => "per-monitor-aware",
                _ => "unknown"
            };
        }
        catch (DllNotFoundException) { return "unavailable"; }
        catch (EntryPointNotFoundException) { return "unavailable"; }
    }

    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("shcore.dll", PreserveSig = true)]
    private static extern int GetProcessDpiAwareness(IntPtr process, out int awareness);
}

/// <summary>Section visibility/title helpers used by MainWindow.xaml.</summary>
public sealed class SectionVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value as string, parameter as string, StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class SectionTitleConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        (value as string) switch
        {
            "overview" => "网络控制中心",
            "checks" => "检查",
            "monitor" => "监测",
            "privacy" => "隐私",
            "clients" => "客户端",
            "recovery" => "恢复",
            "events" => "事件",
            "guide" => "开始使用",
            _ => "网络控制中心"
        };

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>True when the bound section name equals the converter parameter; drives nav selection.</summary>
public sealed class SectionEqualsConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        string.Equals(value as string, parameter as string, StringComparison.Ordinal);

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class InverseBooleanConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not true;
}

public sealed class IdleLiveConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        var busy = values.Length > 0 && values[0] is true;
        var demo = values.Length > 1 && values[1] is true;
        return !busy && !demo;
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Optional line icon for a sidebar item; the path data is 16x16.</summary>
public static class Nav
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(System.Windows.Media.Geometry), typeof(Nav), new PropertyMetadata(null));

    public static System.Windows.Media.Geometry? GetIcon(DependencyObject element) =>
        (System.Windows.Media.Geometry?)element.GetValue(IconProperty);

    public static void SetIcon(DependencyObject element, System.Windows.Media.Geometry? value) =>
        element.SetValue(IconProperty, value);
}

/// <summary>
/// Micro-interaction motion. Button templates expose a transparent PART_Hover overlay; this
/// behaviour animates its opacity (140 ms, CubicEase EaseOut) to the brush named by the
/// attached HoverBrush property. Durations come from Primitives.xaml, and everything is
/// instantaneous when SystemParameters.ClientAreaAnimation is false.
/// </summary>
public static class Motion
{
    public static readonly DependencyProperty HoverBrushProperty = DependencyProperty.RegisterAttached(
        "HoverBrush", typeof(System.Windows.Media.Brush), typeof(Motion),
        new PropertyMetadata(null, OnHoverBrushChanged));

    internal static bool Enabled { get; private set; } = SystemParameters.ClientAreaAnimation;

    internal static Duration Micro => BuildDuration("Motion.MicroSeconds", 0.14);

    internal static Duration Page => BuildDuration("Motion.PageSeconds", 0.22);

    internal static void SyncEnabled() => Enabled = SystemParameters.ClientAreaAnimation;

    public static System.Windows.Media.Brush? GetHoverBrush(DependencyObject element) =>
        (System.Windows.Media.Brush?)element.GetValue(HoverBrushProperty);

    public static void SetHoverBrush(DependencyObject element, System.Windows.Media.Brush? value) =>
        element.SetValue(HoverBrushProperty, value);

    private static void OnHoverBrushChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs args)
    {
        if (dependencyObject is not FrameworkElement element) return;
        element.MouseEnter -= OnMouseEnter;
        element.MouseEnter += OnMouseEnter;
        element.MouseLeave -= OnMouseLeave;
        element.MouseLeave += OnMouseLeave;
        element.IsEnabledChanged -= OnIsEnabledChanged;
        element.IsEnabledChanged += OnIsEnabledChanged;
    }

    private static void OnMouseEnter(object sender, System.Windows.Input.MouseEventArgs args) =>
        Animate(sender as FrameworkElement, true);

    private static void OnMouseLeave(object sender, System.Windows.Input.MouseEventArgs args) =>
        Animate(sender as FrameworkElement, false);

    private static void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs args)
    {
        if (args.NewValue is false) Animate(sender as FrameworkElement, false);
    }

    private static void Animate(FrameworkElement? element, bool active)
    {
        if (element is not WpfControl control || control.Template is not { } template) return;
        if (template.FindName("PART_Hover", control) is not WpfBorder part) return;
        if (active && GetHoverBrush(element) is { } brush) part.Background = brush;
        var target = active ? 1.0 : 0.0;
        if (!Enabled)
        {
            part.BeginAnimation(UIElement.OpacityProperty, null);
            part.Opacity = target;
            return;
        }
        part.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(target, Micro)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private static Duration BuildDuration(string key, double fallbackSeconds)
    {
        var seconds = System.Windows.Application.Current?.TryFindResource(key) is double value && value > 0
            ? value
            : fallbackSeconds;
        return new Duration(TimeSpan.FromSeconds(seconds));
    }
}
