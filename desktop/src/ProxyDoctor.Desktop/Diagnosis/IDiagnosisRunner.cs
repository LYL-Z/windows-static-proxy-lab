using System.Globalization;
using System.Windows.Input;

namespace ProxyDoctor.Desktop.Diagnosis;

/// <summary>
/// 单项检查的状态。Pending / Running 只属于窗口自己的状态机；执行器永远只返回终态。
/// Unsupported 表示“这台机器上无法执行”，它不会被、也不应该被显示成通过。
/// </summary>
public enum DiagnosisStatus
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
/// 一个检查组。Id 是集成方做映射时用的稳定键；Title 与 Purpose 只用于展示，
/// 不描述任何已经测得的结果。
/// </summary>
public sealed record DiagnosisArea(string Id, string Title, string Purpose);

/// <summary>
/// 窗口默认列出的 10 个检查组，顺序按“先本机、再网络、最后配置”的可执行顺序排。
/// 窗口不假设任何一项一定存在执行器：执行器返回 Unsupported 时必须说明原因。
/// </summary>
public static class DiagnosisAreaCatalog
{
    public static IReadOnlyList<DiagnosisArea> All { get; } = new DiagnosisArea[]
    {
        new("software-env", "软件环境", "系统版本、桌面/CLI 版本、打包白名单与依赖是否完整。"),
        new("system-proxy", "系统代理与路由", "Windows 代理开关、代理服务器、PAC 以及到本机监听的路由。"),
        new("client-listen", "客户端与监听", "客户端进程、回环监听端口和首跳上游。"),
        new("reachability", "国内外可达性", "境内与境外目标各自的连通性和状态码。"),
        new("ip-family", "IPv4 与 IPv6", "两种地址族分别能否出网，以及系统偏好。"),
        new("dns-doh", "DNS 与 DoH", "解析路径、DoH 端点与明显的污染迹象。"),
        new("udp-webrtc", "UDP 与 WebRTC", "UDP 出口、STUN 与 WebRTC 候选是否可用。"),
        new("transfer", "上传与下载", "实际上传/下载吞吐与丢包。"),
        new("performance", "网络性能", "分段延迟、抖动与稳定性。"),
        new("config-recovery", "配置完整性与恢复器状态", "隔离恢复器白名单、授权证据与上次恢复结果。")
    };
}

/// <summary>证据表的一行。字段名与值按执行器给出的原样展示，窗口不做推测。</summary>
public sealed record DiagnosisEvidenceRow(string Field, string Value);

/// <summary>
/// 一项检查可以展开的原始证据。字段与窗口里展开的证据表一一对应：
/// 目标 / 路径 / 样本数 / 成功 / 失败 / 阶段耗时 / 错误分类 / 测量时间。
/// </summary>
public sealed record DiagnosisEvidence(
    string Target,
    string Path,
    int SampleCount,
    int SucceedCount,
    int FailCount,
    TimeSpan PhaseElapsed,
    string? ErrorClass,
    DateTimeOffset MeasuredAt,
    IReadOnlyList<DiagnosisEvidenceRow>? Extra = null)
{
    /// <summary>按固定字段顺序展开成表行；Extra 追加在固定字段之后。</summary>
    public IReadOnlyList<DiagnosisEvidenceRow> ToRows()
    {
        var rows = new List<DiagnosisEvidenceRow>(8 + (Extra?.Count ?? 0))
        {
            new("目标", Value(Target)),
            new("路径", Value(Path)),
            new("样本数", SampleCount.ToString(CultureInfo.InvariantCulture)),
            new("成功", SucceedCount.ToString(CultureInfo.InvariantCulture)),
            new("失败", FailCount.ToString(CultureInfo.InvariantCulture)),
            new("阶段耗时", DiagnosisFormat.Duration(PhaseElapsed)),
            new("错误分类", Value(ErrorClass)),
            new("测量时间", MeasuredAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
        };
        if (Extra is null) return rows;
        foreach (var row in Extra)
        {
            if (row is null || string.IsNullOrWhiteSpace(row.Field)) continue;
            rows.Add(row);
        }
        return rows;
    }

    private static string Value(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value;
}

/// <summary>窗口里所有耗时都用这一种写法，避免同一份证据出现两种单位。</summary>
internal static class DiagnosisFormat
{
    public static string Duration(TimeSpan value)
    {
        if (value < TimeSpan.Zero) value = TimeSpan.Zero;
        return value.TotalSeconds >= 10
            ? value.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s"
            : value.TotalMilliseconds.ToString("0", CultureInfo.InvariantCulture) + " ms";
    }
}

/// <summary>
/// 单项执行结果。Status 必须是终态（Pass / Warn / Fail / Skipped / Unsupported）；
/// 取消用 OperationCanceledException 表达，不要用一个“通过”来表示没测。
/// </summary>
public sealed record DiagnosisItemResult(DiagnosisStatus Status, string Summary, DiagnosisEvidence? Evidence = null);

/// <summary>
/// 由后续集成方实现的执行器。窗口只通过它拿真实结果；没有实现的检查组请返回
/// Unsupported 并写出原因（或直接抛 NotImplementedException），不要返回 Pass。
/// 每项都在后台异步执行，调用方会传入取消令牌；取消时请抛出 OperationCanceledException。
/// </summary>
public interface IDiagnosisRunner
{
    Task<DiagnosisItemResult> RunItemAsync(DiagnosisArea area, CancellationToken cancellationToken);
}

/// <summary>
/// 窗口之外的宿主能力：复制文本、在检测结束后提供后续操作按钮。
/// 窗口本身不决定“打开恢复中心”意味着什么，导航语义由宿主回调提供。
/// </summary>
public interface IDiagnosisHost
{
    /// <summary>把文本交给平台剪贴板。抛异常时窗口只显示失败提示。</summary>
    void CopyText(string text);

    /// <summary>
    /// 返回这次检测之后的后续操作按钮。返回值里的命令就是按钮要执行的东西；
    /// 窗口只会渲染，不会理解任何一条业务语义。
    /// </summary>
    IReadOnlyList<DiagnosisFollowUpAction> CreateFollowUps(DiagnosisSummary summary);
}

/// <summary>汇总区里的一个后续操作按钮。</summary>
public sealed record DiagnosisFollowUpAction(string Id, string Title, string Hint, ICommand Command);

/// <summary>一次运行结束时交给宿主的汇总，供它决定给哪些后续操作。</summary>
public sealed record DiagnosisSummary(int Pass, int Warn, int Fail, int Unsupported, int Skipped, bool Cancelled)
{
    /// <summary>得到结论的项数（跳过不计入）。</summary>
    public int Resolved => Pass + Warn + Fail + Unsupported;
}
