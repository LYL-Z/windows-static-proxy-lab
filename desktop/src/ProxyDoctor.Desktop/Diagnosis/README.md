# 故障诊断窗口（Diagnosis）

`DiagnosisWindow` 是本产品新增的“故障诊断”窗口：**先列出全部 10 个检查组，再逐项真实执行**，
进度只来自“已得到结论的项数 / 总项数”，没有定时器。它比参考弹窗多做三件事：逐项推进、
可以取消、每项都能展开原始证据并复制。

窗口和视图模型**不发起任何探测**：所有真实读取都通过 `IDiagnosisRunner` 回调，由集成方实现。
窗口本身不读凭据、不读写注册表、不改系统代理。没有接线执行器时，每一项如实显示为
`UNSUPPORTED`，不会被显示成通过。

---

## 1. 文件与职责

| 文件 | 作用 |
| --- | --- |
| `IDiagnosisRunner.cs` | 契约：状态枚举、10 个检查组目录、证据字段、`IDiagnosisRunner`、`IDiagnosisHost`、汇总与后续操作模型 |
| `DiagnosisViewModel.cs` | 状态机：逐项调度、进度、取消、汇总、Markdown 报告与 `-Redact` 脱敏 |
| `DiagnosisItemViewModel.cs` | 单项的状态 / 真实耗时 / 错误文本 / 证据表 / 展开与复制 |
| `DiagnosisWindow.xaml` | 视觉：48px 行、10px 状态点、14px 旋转细环、汇总区、报告区；只通过 `DynamicResource` 取冻结令牌 |
| `DiagnosisWindow.xaml.cs` | 构造窗口、关闭时取消、`ClientAreaAnimation` 跟随、剪贴板、`DiagnosisDelegateHost` 适配器、令牌缺失时的系统色兜底 |

---

## 2. 状态机、进度与取消

| 状态 | 含义 | 是否计入进度 |
| --- | --- | --- |
| `Pending` | 还没执行 | 否 |
| `Running` | 正在执行（左侧是旋转细环） | 否 |
| `Pass` | 有证据地通过 | 是 |
| `Warn` | 需要人看一眼 | 是 |
| `Fail` | 执行了且失败 | 是 |
| `Unsupported` | 这台机器上不可执行，**不是通过** | 是（这是结论，不是假装成功） |
| `Skipped` | 本次没有执行（取消 / 未开始） | 否 |

- 进度公式固定为 `(Pass + Warn + Fail + Unsupported) / 10`，没有任何定时器或“预计剩余时间”。
- 取消（`RequestCancel()`，关闭窗口也会调用）后：已经得到的结论保留，正在执行和未开始的项变成 `Skipped`。
- 单项重测被取消时，这一项会恢复成重测之前的旧结论（旧证据本来有效），不会变成“跳过”。
- 执行器契约：每项必须返回终态。
  - 返回 `Pending` / `Running` → 按失败展示（`ContractViolation`），结果不予采信；
  - 抛 `NotImplementedException` → 显示 `Unsupported` 并带原因；
  - 抛其它异常 → 显示 `Fail`，保留异常类型与消息；
  - 抛 `OperationCanceledException` 且令牌已取消 → 显示 `Skipped`。
- 每一项都通过 `Task.Run` 在线程池执行，所以即使执行器内部是同步探测，窗口仍然可以拖动、关闭。
- 每个窗口只持有一个取消令牌源；新的一轮开始前旧的会被释放。

---

## 3. 集成钩子（接线就三步）

### 3.1 实现 `IDiagnosisRunner`

```csharp
public interface IDiagnosisRunner
{
    Task<DiagnosisItemResult> RunItemAsync(DiagnosisArea area, CancellationToken cancellationToken);
}
```

- 只读；不读凭据；不写系统代理。
- 必须可取消：把 `cancellationToken` 传到网络/进程调用里，取消时抛 `OperationCanceledException`。
- 拿不到证据就返回 `Unsupported`（带原因），**不要**为了好看返回 `Pass`。
- 证据用 `DiagnosisEvidence` 提交，窗口会按固定字段展开：目标 / 路径 / 样本数 / 成功 / 失败 /
  阶段耗时 / 错误分类 / 测量时间，`Extra` 可以追加字段。

10 个检查组按顺序传入（`DiagnosisAreaCatalog.All`），`Id` 是稳定键：

| # | `Id` | 标题 |
| --- | --- | --- |
| 1 | `software-env` | 软件环境 |
| 2 | `system-proxy` | 系统代理与路由 |
| 3 | `client-listen` | 客户端与监听 |
| 4 | `reachability` | 国内外可达性 |
| 5 | `ip-family` | IPv4 与 IPv6 |
| 6 | `dns-doh` | DNS 与 DoH |
| 7 | `udp-webrtc` | UDP 与 WebRTC |
| 8 | `transfer` | 上传与下载 |
| 9 | `performance` | 网络性能 |
| 10 | `config-recovery` | 配置完整性与恢复器状态 |

骨架（映射到现有 `ProxyDoctor.Core` 的只读能力时，替换每个分支即可）：

```csharp
public sealed class DesktopDiagnosisRunner : IDiagnosisRunner
{
    public Task<DiagnosisItemResult> RunItemAsync(DiagnosisArea area, CancellationToken cancellationToken) =>
        area.Id switch
        {
            "software-env" => CheckSoftwareAsync(cancellationToken),
            "system-proxy" => CheckSystemProxyAsync(cancellationToken),
            // ...
            _ => Task.FromResult(new DiagnosisItemResult(
                DiagnosisStatus.Unsupported, "这一版没有该检查组的执行器。"))
        };
}
```

建议映射（都在 Core 里已有只读实现，接入时仍然要遵守上面三条）：
`DiagnosticEngine.ReadLocal` / `CheckRunner.RunOne` / `CheckRunner.RunAll` / `MonitorEngine` /
`IsolatedRecovery.Preview`。不要为了“跑得更快”跳过 token。

### 3.2 实现 `IDiagnosisHost`（汇总区的后续操作 + 复制）

窗口只负责把宿主返回的操作画成按钮，不解释任何业务语义：

```csharp
public interface IDiagnosisHost
{
    void CopyText(string text);
    IReadOnlyList<DiagnosisFollowUpAction> CreateFollowUps(DiagnosisSummary summary);
}
```

最省事的接法是用 `DiagnosisDelegateHost`（在本目录的 `DiagnosisWindow.xaml.cs` 里）：

```csharp
var host = new DiagnosisDelegateHost
{
    Copy = text => System.Windows.Clipboard.SetText(text),
    FollowUps = summary =>
    {
        var actions = new List<DiagnosisFollowUpAction>();
        if (summary.Fail > 0 || summary.Warn > 0)
            actions.Add(new DiagnosisFollowUpAction(
                "recovery", "打开恢复中心", "查看隔离恢复器的授权与恢复证据。",
                new RelayCommand(() => shell.Section = "recovery")));
        actions.Add(new DiagnosisFollowUpAction(
            "performance", "查看性能中心", "看分段延迟与抖动。",
            new RelayCommand(() => shell.Section = "monitor")));
        return actions;
    }
};
```

- `summary` 里已经有 `Pass/Warn/Fail/Unsupported/Skipped/Cancelled`，宿主可以据此决定给哪些按钮。
  取消的那一轮不会调用 `CreateFollowUps`（那一轮没有“完成后”的后续操作），所以宿主实际拿到的是
  已经跑完的一轮，`Cancelled` 为 `false`。
- 窗口自己只会额外补一个“重跑失败项”（只重跑 `Fail` 的项），这条不经过宿主。
- `Section` 的可选值以当前 `ShellViewModel` 为准（本分支是 `recovery` / `monitor` 等），接线前确认一次。
- 不传 host 也可以打开窗口：此时只有剪贴板兜底，没有恢复中心/性能中心按钮。

### 3.3 打开窗口

```csharp
var window = new DiagnosisWindow(runner, host) { Owner = this };
window.Show();          // 或 ShowDialog()
```

- 窗口不注册任何全局状态，也不依赖 `MainWindow`；唯一需要主代理加的就是这一处调用（外加宿主）。
- `new DiagnosisWindow()` 是界面预览构造：全部检查组显示 `Unsupported`，方便在真实执行器接好之前看布局。
- 关闭窗口会自动取消仍在执行的检查组，宿主不需要额外清理。
- 打开窗口前请确认主题字典已经合并（见第 4 节）；没合并也能打开，颜色会走系统色兜底。

---

## 4. 依赖的令牌键名

**全部通过 `DynamicResource` 引用**，本目录不定义任何颜色/字体资源。`DynamicResource` 不做类型转换，
所以主题字典里必须是这些 CLR 类型：

| 键名 | 类型 | 用在哪里 |
| --- | --- | --- |
| `Surface` | `Brush` | 窗口背景；主按钮上的文字（与 `Brand` 形成对比） |
| `SurfaceRaised` | `Brush` | 行悬停底色、展开的证据面板、报告面板 |
| `Border` | `Brush` | 行分隔线、进度条底、次按钮边框 |
| `TextPrimary` | `Brush` | 标题、检查组名、正文 |
| `TextSecondary` | `Brush` | 副标题、耗时、摘要 |
| `TextTertiary` | `Brush` | 用途行、待检测、占位提示、折叠箭头 |
| `Brand` | `Brush` | 进度条、旋转细环、主按钮（开始/重新检测）、悬停高亮 |
| `Success` | `Brush` | 通过状态点/文字、全绿时的结论 |
| `Warning` | `Brush` | 警告状态点/文字、复制提示、结论 |
| `Danger` | `Brush` | 失败状态点/文字、结论 |
| `Unknown` | `Brush` | 默认/未支持状态点 |
| `FontUi` | `FontFamily` | 窗口与所有 TextBlock（本窗口用更近的隐式样式覆盖了 App.xaml 里的 Segoe UI） |
| `FontMono` | `FontFamily` | 单项耗时、证据值、报告正文 |
| `RadiusMd` | `CornerRadius` | 按钮与面板圆角（**必须是 CornerRadius，不能是 `double`**） |

- 主题字典还没合并时，窗口会在构造函数里对**查不到的键**注入系统色/系统字体兜底，
  保证窗口可读；一旦主题字典提供了同名键，`DynamicResource` 会自动切回主题值。
  这不是第二套主题，只是缺失时的降级，新增令牌时不需要改这里。
- 状态点 10px；Running 时换成 14px 的开口细环，由 `Storyboard` 驱动旋转，并且只在
  `SystemParameters.ClientAreaAnimation` 为真时启动（窗口会把系统偏好同步给视图模型）。

---

## 5. 单元测试

`desktop/tests/ProxyDoctor.Diagnosis.Tests/`，四个用例：

1. `Progress_only_advances_when_an_item_completes`
   执行器用闸门卡住第一项：`CompletedCount == 0`、进度 `0`；放行后第二项正在跑时进度是 `1/10 = 10%`；
   全部完成才到 `100%`。
2. `Cancel_keeps_completed_items_and_marks_unstarted_as_skipped`
   取消后第一项保留 `Pass`，正在执行与未开始的 9 项是 `Skipped`；进度停在 `10%`，不会跳到 `100%`。
3. `Failed_item_is_counted_in_the_summary`
   `dns-doh` 失败：`9 通过 / 0 警告 / 1 失败 / 0 未支持`，结论是失败，后续操作里有“重跑失败项”。
4. `Redacted_report_masks_public_ips_but_keeps_loopback_and_clock_times`
   `/Redact` 打开时 `203.0.113.7 → 203.0.x.x`，`127.0.0.1` 与时钟时间保持原样。

运行：

```powershell
dotnet test desktop/tests/ProxyDoctor.Diagnosis.Tests/ProxyDoctor.Diagnosis.Tests.csproj -c Release
```

### 为什么没有放进 `desktop/tests/ProxyDoctor.Core.Tests/`

`ProxyDoctor.Core.Tests` 只引用 `ProxyDoctor.Core`（纯 Core，不含 WPF）。视图模型在
`ProxyDoctor.Desktop`（WPF + `WinExe`）里，要在这里测它，必须修改 `ProxyDoctor.Core.Tests.csproj`
加 `ProjectReference` 或 `Compile Include`——而本次任务要求**不改任何已有文件**；把 WPF 依赖塞进
原本纯 Core 的测试也不合适。

所以测试放进一个新的独立项目，用 `Compile Include` 直接编译三个**纯视图模型源文件**（不引用
`ProxyDoctor.Desktop`，因此不需要 WPF/STA）。代价与建议：

- 它不在 `ProxyDoctor.sln` 里，也不在 `.github/workflows/cab-windows.yml` 里（同样因为不能改已有文件），
  所以默认构建/CI 不会跑它；
- 合并后建议主代理把它加进 solution 和 CI 的 `core-tests` job，一行即可；
- 这个项目只多引用了仓库里已有的包（`CommunityToolkit.Mvvm 8.3.2`、`xunit 2.9.2`、
  `Microsoft.NET.Test.Sdk 17.11.1`），没有新增第三方依赖。

---

## 6. 报告与脱敏

“导出报告”生成 Markdown：汇总、每项状态/耗时/摘要表、每项证据字段表。报告只包含检查组与证据，
不包含机器名、用户名或进程命令行。“脱敏 IP（-Redact）”开关对应 `BuildReport(redact: true)`：

- IPv4 保留前两段（`203.0.113.7 → 203.0.x.x`）；
- `127.0.0.1`、`0.0.0.0` 与时钟时间（`14:03:22`）保持原样；
- 其余 IPv6 地址整体替换为 `<ipv6>`。

复制按钮走宿主 `CopyText`：报告复制到剪贴板，或单项证据单独复制。

---

## 7. 已验证 / 未完成

已验证：

- Release 构建：`ProxyDoctor.Desktop.csproj` 与测试项目均 **0 warning / 0 error**；
- 四个单元测试全部通过（4/4）；
- 在仓库外用临时宿主实际打开窗口并截图检查：初始清单、运行中（旋转细环、进度随完成项 1/10→4/10）、
  完成态（6 通过 / 2 警告 / 1 失败 / 1 未支持、三个后续操作按钮）、展开证据、报告面板、
  以及主题字典缺失时的系统色兜底。

未完成 / 需要主代理接线：

- **没有把窗口接到 `MainWindow` / `App`**（按任务要求不改已有文件），需要一个入口调用与宿主实现；
- **没有任何真实探测实现**：`IDiagnosisRunner` 由集成方实现，当前只有全 `Unsupported` 的预览构造；
- 主题字典（`Themes/*.xaml`）还没有这些令牌，由 ui-system 代理负责；本窗口在缺失时降级为系统色；
- 测试项目尚未加入 `.sln` 与 CI（原因与建议见第 5 节）。
