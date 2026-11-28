using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ProxyDoctor.Desktop.Diagnosis;

/// <summary>
/// 一个检查组在窗口里的投影：状态、真实耗时、错误文本和可展开的证据。
/// 状态只由 <see cref="DiagnosisViewModel"/> 推进；这里不发起任何探测，也不假设结果。
/// </summary>
public sealed partial class DiagnosisItemViewModel : ObservableObject
{
    private readonly Func<DiagnosisItemViewModel, Task> _retest;
    private readonly Action<string> _copy;

    public DiagnosisItemViewModel(DiagnosisArea area, Func<DiagnosisItemViewModel, Task> retest, Action<string> copy)
    {
        Area = area ?? throw new ArgumentNullException(nameof(area));
        _retest = retest ?? throw new ArgumentNullException(nameof(retest));
        _copy = copy ?? throw new ArgumentNullException(nameof(copy));
    }

    public DiagnosisArea Area { get; }
    public string Id => Area.Id;
    public string Title => Area.Title;
    public string Purpose => Area.Purpose;

    [ObservableProperty]
    private DiagnosisStatus _status = DiagnosisStatus.Pending;

    [ObservableProperty]
    private string _summary = "尚未执行。";

    [ObservableProperty]
    private string? _errorClass;

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private TimeSpan? _elapsed;

    [ObservableProperty]
    private IReadOnlyList<DiagnosisEvidenceRow> _evidenceRows = Array.Empty<DiagnosisEvidenceRow>();

    [ObservableProperty]
    private string? _copyHint;

    /// <summary>只有 Running 会画旋转细环；其余状态画 10px 圆点。</summary>
    public bool IsRunning => Status == DiagnosisStatus.Running;

    /// <summary>单项“重测”只在已有终态时出现，执行中不出现。</summary>
    public bool CanRetest => Status is not (DiagnosisStatus.Pending or DiagnosisStatus.Running);

    public bool HasEvidence => EvidenceRows.Count > 0;
    public bool ShowNoEvidence => !HasEvidence;

    /// <summary>给 XAML 的数据触发器用，避免枚举值在绑定里被隐式转换。</summary>
    public string StatusName => Status.ToString();
    public string StatusText => DiagnosisText.StatusLabel(Status);
    public string ElapsedText => Elapsed is { } elapsed ? DiagnosisFormat.Duration(elapsed) : "—";
    public string ExpandGlyph => IsExpanded ? "▾" : "▸";

    partial void OnStatusChanged(DiagnosisStatus value)
    {
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(CanRetest));
        OnPropertyChanged(nameof(StatusName));
        OnPropertyChanged(nameof(StatusText));
    }

    partial void OnElapsedChanged(TimeSpan? value) => OnPropertyChanged(nameof(ElapsedText));

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ExpandGlyph));

    partial void OnEvidenceRowsChanged(IReadOnlyList<DiagnosisEvidenceRow> value)
    {
        OnPropertyChanged(nameof(HasEvidence));
        OnPropertyChanged(nameof(ShowNoEvidence));
    }

    /// <summary>重测只把这一项交给父视图模型；其余项的结果必须保持不变。</summary>
    [RelayCommand]
    private Task RetestAsync() => _retest(this);

    /// <summary>复制这一项的证据文本，交给宿主提供的剪贴板回调。</summary>
    [RelayCommand]
    private void CopyEvidence()
    {
        try
        {
            _copy(BuildEvidenceText());
            CopyHint = "已复制这一项的证据。";
        }
        catch (Exception ex)
        {
            CopyHint = "复制失败：" + ex.GetType().Name + "。";
        }
    }

    /// <summary>展开区里“复制证据”拿到的文本：状态、摘要和证据字段行。</summary>
    public string BuildEvidenceText()
    {
        var builder = new StringBuilder();
        builder.Append("【").Append(Title).Append("】").Append(StatusText).Append(" · ").AppendLine(ElapsedText);
        builder.AppendLine(Summary);
        foreach (var row in EvidenceRows)
            builder.Append(row.Field).Append('：').AppendLine(row.Value);
        if (EvidenceRows.Count == 0 && !string.IsNullOrWhiteSpace(ErrorClass))
            builder.Append("错误分类：").AppendLine(ErrorClass);
        return builder.ToString().TrimEnd();
    }

    /// <summary>回到“待检测”，用于全部重测；证据与耗时一起清掉。</summary>
    internal void Reset()
    {
        Status = DiagnosisStatus.Pending;
        Elapsed = null;
        ErrorClass = null;
        EvidenceRows = Array.Empty<DiagnosisEvidenceRow>();
        Summary = "尚未执行。";
        CopyHint = null;
        IsExpanded = false;
    }

    /// <summary>开始执行这一项。进度不会因为它变成 Running 而增加。</summary>
    internal void Begin()
    {
        Status = DiagnosisStatus.Running;
        Elapsed = null;
        ErrorClass = null;
        EvidenceRows = Array.Empty<DiagnosisEvidenceRow>();
        CopyHint = null;
        Summary = "正在执行：这一项会在后台读取真实证据。";
    }

    /// <summary>套用执行器返回的终态。非终态被视为契约破坏，按失败展示。</summary>
    internal void Apply(DiagnosisItemResult result, TimeSpan elapsed)
    {
        if (result is null) throw new ArgumentNullException(nameof(result));
        Elapsed = elapsed;
        if (result.Status is DiagnosisStatus.Pending or DiagnosisStatus.Running)
        {
            ErrorClass = "ContractViolation";
            EvidenceRows = Array.Empty<DiagnosisEvidenceRow>();
            Summary = "执行器返回了非终态（" + result.Status + "），这次结果不予采信。";
            Status = DiagnosisStatus.Fail;
            return;
        }
        ErrorClass = result.Evidence?.ErrorClass;
        EvidenceRows = result.Evidence?.ToRows() ?? Array.Empty<DiagnosisEvidenceRow>();
        Summary = string.IsNullOrWhiteSpace(result.Summary) ? DiagnosisText.StatusLabel(result.Status) : result.Summary;
        Status = result.Status;
    }

    /// <summary>执行器自己抛出异常：保留错误分类和原始消息，按失败处理。</summary>
    internal void Fail(Exception exception, TimeSpan elapsed)
    {
        if (exception is null) throw new ArgumentNullException(nameof(exception));
        Elapsed = elapsed;
        ErrorClass = exception.GetType().Name;
        EvidenceRows = new DiagnosisEvidenceRow[]
        {
            new("错误分类", exception.GetType().Name),
            new("错误信息", exception.Message)
        };
        Summary = "执行器抛出异常：" + exception.GetType().Name + "。";
        Status = DiagnosisStatus.Fail;
    }

    /// <summary>取消或未开始时用的跳过态；它不会计入进度。</summary>
    internal void Skip(string reason)
    {
        Elapsed = null;
        ErrorClass = null;
        EvidenceRows = Array.Empty<DiagnosisEvidenceRow>();
        Summary = reason;
        Status = DiagnosisStatus.Skipped;
    }

    /// <summary>重测前快照：单项重测被取消时用它恢复旧结论。</summary>
    internal DiagnosisItemSnapshot Capture() => new(Status, Summary, ErrorClass, Elapsed, EvidenceRows);

    internal void Restore(DiagnosisItemSnapshot snapshot)
    {
        if (snapshot is null) throw new ArgumentNullException(nameof(snapshot));
        Summary = snapshot.Summary;
        ErrorClass = snapshot.ErrorClass;
        Elapsed = snapshot.Elapsed;
        EvidenceRows = snapshot.EvidenceRows;
        Status = snapshot.Status;
    }
}

/// <summary>重测之前的单项状态。</summary>
internal sealed record DiagnosisItemSnapshot(
    DiagnosisStatus Status,
    string Summary,
    string? ErrorClass,
    TimeSpan? Elapsed,
    IReadOnlyList<DiagnosisEvidenceRow> EvidenceRows);
