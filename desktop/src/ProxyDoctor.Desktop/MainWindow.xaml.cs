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
using WpfBorder = System.Windows.Controls.Border;
using WpfControl = System.Windows.Controls.Control;

namespace ProxyDoctor.Desktop;

public partial class MainWindow : Window
{
    private readonly ShellViewModel _model = new();
    private readonly TranslateTransform _contentShift = new();
    private double _renderScale = 1.0;
    private string? _auditPath;
    private System.Windows.Size? _layoutRequest;
    private FrameworkElement? _captureHost;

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

        Loaded += async (_, _) =>
        {
            _model.StartMonitor();
            Closed += (_, _) => _model.StopMonitor();
            await _model.DiagnoseCommand.ExecuteAsync(null);
            if (App.Recover)
                await _model.RunIsolatedRecoveryCommand.ExecuteAsync(null);
            if (App.Section is not null)
                _model.Section = App.Section;
            if (App.CapturePath is null && _auditPath is null) return;

            await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            if (!PrepareLayoutHost()) return;
            if (_auditPath is not null)
                await File.WriteAllTextAsync(_auditPath, await AuditAllSectionsAsync());
            if (App.CapturePath is not null)
            {
                _model.Section = App.Section ?? "overview";
                await Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                await Dispatcher.InvokeAsync(SaveCapture, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            }
            System.Windows.Application.Current.Shutdown();
        };
    }

    private void OnModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(ShellViewModel.Dark)) ApplyTheme(_model.Dark);
        if (args.PropertyName == nameof(ShellViewModel.Section)) AnimateSectionChange();
    }

    private void OnSystemParameterChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) Motion.SyncEnabled();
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
