using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ProxyDoctor.Desktop.Diagnosis;

namespace ProxyDoctor.Desktop.Instruments;

/// <summary>
/// Presentation adapter for the instrument. It owns nothing that decides anything:
///   * the 10-group state machine is the shipped <see cref="DiagnosisViewModel"/>,
///   * the evidence is the shipped <see cref="InstrumentRunner"/>,
///   * the numbers are <see cref="InstrumentReading"/>,
///   * the words are <see cref="InstrumentText"/>.
/// Its only job is to turn those into bindable properties, and to decide *which* of the three run
/// endings happened (cancelled is an event of the session, not a property of the data).
/// </summary>
public sealed partial class InstrumentPanelViewModel : ObservableObject
{
    private readonly InstrumentRunner _runner;
    private readonly DiagnosisViewModel _machine;
    private bool _cancelRequested;

    public InstrumentPanelViewModel(string? faultTarget = null)
    {
        _runner = new InstrumentRunner { FaultTarget = string.IsNullOrWhiteSpace(faultTarget) ? null : faultTarget };
        _machine = new DiagnosisViewModel(_runner, new ClipboardHost(), MotionPump.Enabled);
        foreach (var item in _machine.Items) item.PropertyChanged += OnItemPropertyChanged;
        Rows = new ObservableCollection<InstrumentAreaRow>(_machine.Items.Select(item => new InstrumentAreaRow(item)));
        UpdateReading();
    }

    public ObservableCollection<InstrumentAreaRow> Rows { get; }

    /// <summary>Verification-only extra probe target; null in a normal run.</summary>
    public string? FaultTarget
    {
        get => _runner.FaultTarget;
        set => _runner.FaultTarget = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>Verification-only: do not send network requests, so the four network groups stay unmeasured.</summary>
    public bool SkipNetworkProbes
    {
        get => _runner.SkipNetworkProbes;
        set => _runner.SkipNetworkProbes = value;
    }


    public ObservableCollection<InstrumentMetric> Metrics { get; } = new();

    public InstrumentReading Reading { get; private set; } = InstrumentReading.Empty;

    /// <summary>Raised once when a run reaches an end, so the window can play the completion pulse.</summary>
    public event Action<InstrumentReading>? Completed;

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private bool _hasRun;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private double? _health;
    [ObservableProperty] private string _toneToken = "Neutral";
    [ObservableProperty] private string _runToneToken = "Idle";
    [ObservableProperty] private string _headline = "尚未检测";
    [ObservableProperty] private string _subLine = "0 / 10 项有结论 · 孔径保持中性";
    [ObservableProperty] private string _boundary = "";
    [ObservableProperty] private string _runLabel = "尚未开始";
    [ObservableProperty] private string _outageText = "";
    [ObservableProperty] private bool _isOutageExpanded;
    [ObservableProperty] private string _outageSummary = "独立故障事件数 0";
    [ObservableProperty] private string _focusTitle = "";
    [ObservableProperty] private string _measuredMeta = "尚未测量";

    public string FormulaLine => InstrumentText.FormulaLine;
    public bool IsIdle => !IsRunning && !HasRun;
    public string ProgressValueText => InstrumentText.Percent(Reading.Progress);

    /// <summary>Runs the 10 groups, then classifies the ending and publishes the final reading.</summary>
    public async Task<InstrumentReading> RunAsync()
    {
        if (IsRunning) return Reading;
        _cancelRequested = false;
        _runner.Reset();
        _machine.HasRun = false;
        IsRunning = true;
        HasRun = false;
        UpdateReading();
        try
        {
            await _machine.RunAllAsync();
        }
        finally
        {
            IsRunning = false;
            HasRun = true;
            var provisional = BuildReading(RunOutcome.Running);
            var outcome = InstrumentReading.DecideOutcome(false, _cancelRequested,
                provisional.Concluded, provisional.MeasuredCount, provisional.Total);
            var final = BuildReading(outcome);
            Reading = final;
            Publish(final);
            Completed?.Invoke(final);
        }
        return Reading;
    }

    [RelayCommand]
    private void Cancel()
    {
        if (!IsRunning) return;
        _cancelRequested = true;
        _machine.RequestCancel();
    }

    [RelayCommand]
    private void ToggleOutages() => IsOutageExpanded = !IsOutageExpanded;

    [RelayCommand]
    private void ToggleRow(InstrumentAreaRow? row)
    {
        if (row is null) return;
        row.IsExpanded = !row.IsExpanded;
    }

    private void OnItemPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(DiagnosisItemViewModel.Status)
            or nameof(DiagnosisItemViewModel.Elapsed)
            or nameof(DiagnosisItemViewModel.Summary))
        {
            foreach (var row in Rows) row.Refresh(_runner.FactsFor(row.Id));
            var running = IsRunning || _machine.IsRunning;
            UpdateReading(running ? RunOutcome.Running : HasRun ? Reading.Outcome : RunOutcome.Idle);
        }
    }

    private void UpdateReading(RunOutcome? outcomeOverride = null)
    {
        var outcome = outcomeOverride
            ?? (IsRunning ? RunOutcome.Running : HasRun ? Reading.Outcome : RunOutcome.Idle);
        var reading = BuildReading(outcome);
        Reading = reading;
        Publish(reading);
    }

    private void Publish(InstrumentReading reading)
    {
        Progress = reading.Progress;
        Health = reading.Aperture;
        ToneToken = InstrumentText.Tone(reading);
        RunToneToken = InstrumentText.RunTone(reading);
        Headline = InstrumentText.Headline(reading);
        SubLine = InstrumentText.SubLine(reading);
        Boundary = InstrumentText.Boundary(reading);
        RunLabel = InstrumentText.RunLabel(reading.Outcome);
        OutageText = InstrumentText.OutageText(reading);
        OutageSummary = $"独立故障事件数 {reading.Incidents}";
        FocusTitle = reading.FocusTitle;
        MeasuredMeta = reading.MeasuredAt is { } at
            ? $"最近测量 {InstrumentText.ShortDate(at)}"
            : "尚未测量";

        Metrics.Clear();
        foreach (var metric in InstrumentText.Metrics(reading)) Metrics.Add(metric);

        OnPropertyChanged(nameof(Reading));
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(ProgressValueText));
    }

    private InstrumentReading BuildReading(RunOutcome outcome)
    {
        var now = DateTimeOffset.Now;
        var areas = Rows.Select(row => row.ToReading(_runner.FactsFor(row.Id))).ToList();
        return InstrumentReading.From(areas, outcome, now);
    }

    /// <summary>Clipboard access for the "copy evidence" action of the shipped state machine.</summary>
    private sealed class ClipboardHost : IDiagnosisHost
    {
        public void CopyText(string text)
        {
            if (string.IsNullOrEmpty(text)) throw new ArgumentException("没有可复制的文本。", nameof(text));
            System.Windows.Clipboard.SetText(text);
        }

        public IReadOnlyList<DiagnosisFollowUpAction> CreateFollowUps(DiagnosisSummary summary) =>
            Array.Empty<DiagnosisFollowUpAction>();
    }
}

/// <summary>One check group as a row of the instrument's list.</summary>
public sealed partial class InstrumentAreaRow : ObservableObject
{
    private readonly DiagnosisItemViewModel _item;
    private AreaFacts _facts = AreaFacts.Empty;

    public InstrumentAreaRow(DiagnosisItemViewModel item)
    {
        _item = item ?? throw new ArgumentNullException(nameof(item));
        Refresh();
    }

    public string Id => _item.Id;
    public string Title => _item.Title;
    public string Purpose => _item.Purpose;

    public CheckOutcome Outcome => Map(_item.Status);
    public string ToneToken => InstrumentText.OutcomeToken(Outcome);
    public string OutcomeLabel => InstrumentText.OutcomeLabel(Outcome);
    public bool IsRunning => Outcome == CheckOutcome.Running;

    [ObservableProperty] private int _samples;
    [ObservableProperty] private int _failures;
    [ObservableProperty] private string _durationText = "—";
    [ObservableProperty] private string _summary = "尚未执行。";
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private bool _isExpanded;

    public string ExpandGlyph => IsExpanded ? "▾" : "▸";
    public string SampleText => Samples.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public string FailureText => Failures.ToString(System.Globalization.CultureInfo.InvariantCulture);
    public bool HasDetails => !string.IsNullOrWhiteSpace(Details);

    partial void OnIsExpandedChanged(bool value) => OnPropertyChanged(nameof(ExpandGlyph));

    partial void OnDetailsChanged(string value) => OnPropertyChanged(nameof(HasDetails));

    public void Refresh(AreaFacts? facts = null)
    {
        if (facts is not null) _facts = facts;
        Samples = _facts.Samples;
        Failures = _facts.Failures;
        DurationText = _facts.Duration > TimeSpan.Zero ? InstrumentText.Duration(_facts.Duration) : _item.ElapsedText;
        Summary = _item.Summary;
        Details = InstrumentText.Details(ToReading(_facts));
        OnPropertyChanged(nameof(Outcome));
        OnPropertyChanged(nameof(ToneToken));
        OnPropertyChanged(nameof(OutcomeLabel));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(SampleText));
        OnPropertyChanged(nameof(FailureText));
    }

    public AreaReading ToReading(AreaFacts facts) => new(
        Id,
        Title,
        Outcome,
        facts.Samples,
        facts.Failures,
        facts.Duration > TimeSpan.Zero ? facts.Duration : _item.Elapsed ?? TimeSpan.Zero,
        facts.ErrorClass ?? _item.ErrorClass,
        facts.MeasuredAt == default ? null : facts.MeasuredAt,
        _item.Summary,
        facts.SafeNotes);

    private static CheckOutcome Map(DiagnosisStatus status) => status switch
    {
        DiagnosisStatus.Pending => CheckOutcome.Pending,
        DiagnosisStatus.Running => CheckOutcome.Running,
        DiagnosisStatus.Pass => CheckOutcome.Pass,
        DiagnosisStatus.Warn => CheckOutcome.Warn,
        DiagnosisStatus.Fail => CheckOutcome.Fail,
        DiagnosisStatus.Skipped => CheckOutcome.Skipped,
        DiagnosisStatus.Unsupported => CheckOutcome.Unsupported,
        _ => CheckOutcome.Pending
    };
}
