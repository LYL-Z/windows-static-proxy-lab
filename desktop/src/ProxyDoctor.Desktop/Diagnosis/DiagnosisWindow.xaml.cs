using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;

namespace ProxyDoctor.Desktop.Diagnosis;

/// <summary>
/// “故障诊断”窗口。它自己不做任何探测，只把 <see cref="IDiagnosisRunner"/> 的结果逐项画出来；
/// 复制与“打开恢复中心 / 查看性能中心”之类的后续操作全部由 <see cref="IDiagnosisHost"/> 提供，
/// 窗口不解释任何业务语义。关闭窗口会取消仍在执行的检查组。
/// </summary>
public partial class DiagnosisWindow : Window
{
    private readonly DiagnosisViewModel _viewModel;

    /// <summary>
    /// 界面预览：没有接线执行器时，每一项都会如实显示成“未支持”，不会显示成通过。
    /// </summary>
    public DiagnosisWindow()
        : this(new PreviewRunner(), null)
    {
    }

    public DiagnosisWindow(IDiagnosisRunner runner)
        : this(runner, null)
    {
    }

    public DiagnosisWindow(IDiagnosisRunner runner, IDiagnosisHost? host)
    {
        InitializeComponent();
        ApplyTokenFallbacks();
        _viewModel = new DiagnosisViewModel(
            runner,
            host ?? new DiagnosisDelegateHost { Copy = TryCopyToClipboard },
            SystemParameters.ClientAreaAnimation);
        DataContext = _viewModel;
        Loaded += OnLoaded;
        Closed += OnClosed;
        Closing += OnClosing;
    }

    /// <summary>
    /// 冻结令牌由主题 ResourceDictionary 提供。主题还没合入时，DynamicResource 找不到键会
    /// 退回属性默认值（在暗色桌面上会出现黑底黑字）。这里只对“查不到的键”注入系统色兜底，
    /// 一旦主题字典提供了同名键，DynamicResource 会自动改回主题值；这不是第二套配色。
    /// </summary>
    private void ApplyTokenFallbacks()
    {
        Fallback("Surface", System.Windows.SystemColors.WindowBrush);
        Fallback("SurfaceRaised", System.Windows.SystemColors.ControlBrush);
        Fallback("Border", System.Windows.SystemColors.ControlDarkBrush);
        Fallback("TextPrimary", System.Windows.SystemColors.WindowTextBrush);
        Fallback("TextSecondary", System.Windows.SystemColors.WindowTextBrush);
        Fallback("TextTertiary", System.Windows.SystemColors.GrayTextBrush);
        Fallback("Brand", System.Windows.SystemColors.HighlightBrush);
        Fallback("Success", System.Windows.Media.Brushes.SeaGreen);
        Fallback("Warning", System.Windows.Media.Brushes.DarkOrange);
        Fallback("Danger", System.Windows.Media.Brushes.Firebrick);
        Fallback("Unknown", System.Windows.SystemColors.GrayTextBrush);
        Fallback("FontUi", System.Windows.SystemFonts.MessageFontFamily);
        Fallback("FontMono", new System.Windows.Media.FontFamily("Consolas"));
        Fallback("RadiusMd", new CornerRadius(8));
    }

    private void Fallback(string key, object value)
    {
        if (TryFindResource(key) is null) Resources[key] = value;
    }

    private void OnLoaded(object sender, RoutedEventArgs e) =>
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;

    private void OnClosed(object? sender, EventArgs e) =>
        SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;

    /// <summary>关闭窗口时取消令牌：未开始的项会停在“已跳过”，不写成通过或失败。</summary>
    private void OnClosing(object? sender, CancelEventArgs e) => _viewModel.RequestCancel();

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation))
            _viewModel.AnimationsEnabled = SystemParameters.ClientAreaAnimation;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private static void TryCopyToClipboard(string text)
    {
        try
        {
            System.Windows.Clipboard.SetText(text);
        }
        catch (ExternalException ex)
        {
            throw new InvalidOperationException("剪贴板被其他程序占用，稍后再试。", ex);
        }
    }

    private sealed class PreviewRunner : IDiagnosisRunner
    {
        public Task<DiagnosisItemResult> RunItemAsync(DiagnosisArea area, CancellationToken cancellationToken) =>
            Task.FromResult(new DiagnosisItemResult(
                DiagnosisStatus.Unsupported,
                "界面预览：还没有接线 IDiagnosisRunner，这一项没有执行任何探测。",
                null));
    }
}

/// <summary>
/// 把宿主能力折成委托的适配器：集成方只要给出一个复制回调和后续操作工厂即可，
/// 不必为窗口单独写宿主类。没有设置 Copy 时复制按钮不会产生任何效果。
/// </summary>
public sealed class DiagnosisDelegateHost : IDiagnosisHost
{
    public Action<string>? Copy { get; init; }

    public Func<DiagnosisSummary, IReadOnlyList<DiagnosisFollowUpAction>>? FollowUps { get; init; }

    public void CopyText(string text) => Copy?.Invoke(text);

    public IReadOnlyList<DiagnosisFollowUpAction> CreateFollowUps(DiagnosisSummary summary) =>
        FollowUps?.Invoke(summary) ?? Array.Empty<DiagnosisFollowUpAction>();
}
