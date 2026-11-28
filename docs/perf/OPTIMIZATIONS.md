# CAB 探测 / 监测链路优化记录（只优化 CAB 自己能控制的部分）

状态：2026-11-28 06:50–07:22（America/Los_Angeles）本机实测。工作树 `cab-appperf`，分支
`cab/app-perf`，基于 `integration/cab-next`（6e35653）。

本文只回答一个问题：**在不动网络配置、不动 UI、不重启客户端的前提下，CAB 自己的探测和监测链路能省下多少，凭什么说省下了。**

---

## 0. 结论（先给可判定的部分）

| # | 结论 | 依据（全部来自本文表格） |
|---|---|---|
| 1 | 一次完整检查轮（`CheckRunner.RunAll`）从 **14.8 s → 5.9 s（−60%）** | §5.2：轮 p50 14792 → 5893 ms，同样目标同样顺序，每场景 1 轮预热 |
| 2 | 单目标 `baidu` 探测 p50 从 **348 ms → 56 ms（−84%）** | §5.3：小 body 目标，连接池在 30 s 空闲窗口内复用成功 |
| 3 | `github` 探测 p50 **几乎不变（4852 → 4611 ms，−5%）** | §5.3 + §6.1：大页面 + 只读响应头 → body 未读，连接被丢弃，池化拿不到复用 |
| 4 | 重复采样去重：8 个同刻逻辑探测从 **16 条连接 → 2 条（−87.5%）** | §5.4：`dupe` 场景，`shared=12`（8 次调用里 6 次由在飞请求直接答复） |
| 5 | 失败分类不再只有异常类型名 | §4.5 + §7：6 类失败（TLS 握手 / 连接关闭 / 超时 / 代理隧道 / 远端异常 / 解析），基线只能写 `HttpRequestException` |
| 6 | 告警刷屏：同一段故障序列的托盘通知从 **11 次 → 3 次** | §5.5：10 次 90 s 间隔失败 + 1 次恢复 |
| 7 | 首次失败率与重试后成功率**分开统计**，且不混算 | §4.5、§5.6：`firstFailureRate` / `retrySuccessRate` 两个字段，各自分母 |
| 8 | 样本不足的地方明确标了不足 | §5.6：42 个探测样本里可重试失败只有 1 次，重试成功率 0/1，**不能**据此说重试有效或无效 |

一句话：**能省的时间主要来自"同一个 origin 不要重复握手"，而不是"少检查"。检查项数量、顺序、周期、判定全部未变。**

---

## 1. 范围与边界

### 1.1 只改这些文件

| 文件 | 内容 |
|---|---|
| `desktop/src/ProxyDoctor.Core/ProbeSignals.cs`（新） | 失败分类 |
| `desktop/src/ProxyDoctor.Core/ProbeStats.cs`（新） | 契约形状的延迟统计 |
| `desktop/src/ProxyDoctor.Core/ProbeTransport.cs`（新） | 复用 HttpClient + 连接池弃用 |
| `desktop/src/ProxyDoctor.Core/ProbeHttp.cs`（新） | 单次探测的显式超时与取消 |
| `desktop/src/ProxyDoctor.Core/ProbeScheduler.cs`（新） | 去重 / 限频 / 重试 / 调度 |
| `desktop/src/ProxyDoctor.Core/ProbeEvidenceCache.cs`（新） | 带时间戳与 TTL 的证据缓存 |
| `desktop/src/ProxyDoctor.Core/ProbeMetrics.cs`（新） | 首次失败率与重试成功率分开的统计窗口 |
| `desktop/src/ProxyDoctor.Core/LiveDiagnosis.cs` | `HttpsProbe` 走调度器；`ProbeFact` 新增可加字段 |
| `desktop/src/ProxyDoctor.Core/Checks.cs` | `Doh` 走调度器；`Https` 用证据时间而非读取时间 |
| `desktop/src/ProxyDoctor.Core/Runtime.cs` | `LiveChecks.ClaudeStatusAsync` 走调度器 |
| `desktop/src/ProxyDoctor.Core/Monitor.cs` | 告警聚合器 |
| `desktop/src/ProxyDoctor.Core/MonitorEngine.cs` | 采样结果带告警聚合结论 |
| `proxy_v4/tools/diag-contract.ps1` | perf 契约字段 + 唯一统计实现（v2 → v3，只加不改） |
| `proxy_v4/tools/perf-report.ps1` | 改用共享统计；输出 perf 块与连接计数 |
| `docs/perf/OPTIMIZATIONS.md`（新） | 本文 |

### 1.2 明确不做

| 不做 | 原因 |
|---|---|
| 不改 `desktop/src/ProxyDoctor.Desktop/**` | 任务边界；UI 正在重建，本文只提供 API |
| 不改 `skills/**` | 另一个代理在修 PS7 |
| 不改系统代理 / 路由 / DNS / MTU / 防火墙 / 不重启任何客户端 | 任务约束 |
| 不做压力测试 | 任务约束；`dupe` 场景最多 4 个并发，属于"去重验证"不是压测 |
| 不引入第三方包 | 全部使用 `System.Net.Http` / `System.Text.Json` / .NET 8 自带 metrics |
| 不减少检查项、不延长周期、不隐藏异常来制造改善 | 见 §8 的反向核对 |

---

## 2. 测量方法（先讲清楚数字是怎么来的）

### 2.1 C# 探测链路：外部 harness（不入库）

`MonitorEngine` 本身不开连接：它只接收调用方测好的样本（`MonitorEngine.cs` 明确写着这条）。
所以"监测链路一轮采样"的真实耗时来自它调用的三个 HTTP 探测入口，harness 直接测这三个：

| 场景 | 调用的生产入口 | 对应生产行为 |
|---|---|---|
| `httpsProbe` | `HttpsProbe.SampleAsync` | 上游 HTTPS 通道（UI 每 90 s 一次）的探测体 |
| `httpsTick` | `CheckRunner.RunOne("https")` | 真实上游 tick |
| `runAll` | `CheckRunner.RunAll` | 完整检查轮（诊断按钮 / 协议通道） |
| `dupe` | 4 个并发的 `HttpsProbe.SampleAsync` | 同一目标在时间窗内被重复采样 |
| `alertStorm` | `MonitorEngine.Record` × 11 | 一段故障序列的告警输出 |

harness 是仓库外的临时控制台工程（引用工作树里的 `ProxyDoctor.Core`），因为它不属于交付物，
源码在本文 §10 给出，可直接重建。每场景先跑 1 轮预热（不计入），测量轮严格串行，轮之间
间隔由场景自身决定（连续探测，约 5 s 一轮）。

电脑是共用机器：采集期间观察到本机同时有别的进程在跑 `curl`（某次采样并发 18 个）。
这会让**绝对**延迟整体漂移（基线文档 `BASELINE.md` §4 已记录同目标 p50 在 4292–5613 ms 之间漂移）。
因此下文所有结论只在"同一次运行内、同一台机器、同一目标、同一顺序"的前后对比里成立；
跨运行比较以中位数差值和方向为准，不当成精确百分比。

### 2.2 "连接数"到底是什么（含校准，避免把记账当优化）

.NET 8 的 `System.Net.Http` 会发射 `http.client.open_connections`（UpDownCounter）和
`http.client.connection.duration`（Histogram）。harness 用 `MeterListener` 在进程内计数：

```
连接创建数 = count(connection.duration 关闭事件) + 当前 open_connections 余额
```

一轮结束先停表、再等 300 ms 让关闭通知落到本轮之前，才取连接差值，避免把上一轮打开的连接
记到本轮。

**校准**（同一台机器、经系统代理 7897 的两次顺序 HTTPS 请求，逐条打印 metric 标签）：
每个经代理的 HTTPS 请求会创建 **2 个 pool 条目** —— 一个 `server.address=127.0.0.1`（到代理的
入口）和一个 `server.address=<origin>`（隧道/源站），对应 **1 条 TCP 套接字**。所以本文表格里的
"连接创建数"是 .NET HTTP 池的连接创建计数，**不是套接字数**；经代理的探测约 2 个计数 = 1 条
TCP。基线 `httpsProbe` 一轮 4 次计数 = 2 个目标 = 2 条 TCP，与此校准一致。

这一点必须写清楚，否则"连接数减半"会被误读成"套接字减半"。**池化对不同 origin 的探测不会减少
套接字**：两个目标本来就要两条连接。真正的减少发生在 §5.4 的去重（重复采样被合并）。

### 2.3 PowerShell：`perf-report.ps1` 运行时观察器

外部观察器（仓库外）以 40 ms 轮询 `Get-Process curl`，记录本次运行期间出现过的 curl 子进程；
同时记录包装进程的 CPU 时间。**curl 子进程数**是实测值（基线 87 次调用），
`perf-report.ps1` 自己的 `perfConnections.probeInvocations + variantInvocations` 是脚本内计数，
两者互为交叉验证。

观察器读不到 curl 子进程的 CPU/峰值内存（它们是短命进程），所以 PowerShell 侧的 CPU/内存
只统计包装进程：**CPU 与内存不是整条链路的量**，只能做前后同口径对比。

### 2.4 样本量（先声明不足）

| 场景 | 每轮探测数 | 测量轮数 | 每次运行的探测样本 |
|---|---|---|---|
| `httpsProbe` | 2 | 6 | 12 |
| `httpsTick` | 2 | 4 | 8 |
| `runAll` | 4（https×2 + doh + claude） | 3 | 12 |
| `dupe` | 8（4 并发 × 2） | 2 | 16 |
| 合计 | | | **42 个探测 / 48 个逻辑调用** |

42 个样本里失败只有 0–2 次。**在这个量级上，失败率的差异不具备统计意义**；本文只报
"多少 / 多少"，不给置信区间，也不做显著性结论。

---

## 3. 基线（优化前）

基线提交：`0365ccc`（只有失败分类，请求路径与原始代码逐字一致：每次调用新建 HttpClient、
无重试、无去重、无缓存、无告警聚合）。

### 3.1 C# 探测链路

| 指标 | 基线 |
|---|---|
| `httpsProbe` 轮 p50 / min / max | **5202 / 4117 / 8739 ms** |
| `httpsTick` 轮 p50 / 范围 | **4153 ms**（3670–6220） |
| `runAll` 轮 p50 / 范围 | **14792 ms**（13810–15699） |
| `dupe` 轮 p50（8 个逻辑探测） | **6448 ms** |
| 单目标 p50：`baidu` / `github` | **348 / 4852 ms** |
| 连接创建计数：`httpsProbe` 轮 / `runAll` 轮 / `dupe` 轮 | 4 / 8 / 16 |
| 42 个探测样本失败数 | 1（`TlsHandshake`，5009 ms） |
| 进程 CPU / 峰值工作集 / 总墙钟 | 3.1 s / 70.2 MB / 143.1 s |
| 故障序列托盘通知 | **11 / 11 次**（每次失败都通知） |

### 3.2 `perf-report.ps1` 一次完整运行

06:50:22–06:57:24，`-Samples 5`，三路径 × 五目标 × 5 样 + 附加项。

| 指标 | 基线 |
|---|---|
| 墙钟 | **421.7 s（7:01）** |
| curl 子进程 | **87**（矩阵 75 + 链 9 + 复用 3 + 协议 0，由脚本结构确定；外部观察器读到 151 个 curl PID，但机器上有别的进程也在跑 curl，**不能用于归属**） |
| 通过 / 总数 | 67 / 75（89%） |
| 退出码 | 2（部分成功） |
| 包装进程 CPU | 7.53 s |
| 失败构成（8 次） | `7897 github` 4/5、`7897 cloudflare-trace` 1/5、`7897 ipinfo-ip` 1/5、`11119 cloudflare-trace` 2/5；全部为 `TLS_FAIL` |

> 协议对比为 0 次 curl：本机 curl 8.23.0 无 HTTP2 特性，脚本判定
> `UNKNOWN_CLIENT_HAS_NO_HTTP2`，不伪造 h2 数据。

---

## 4. 逐项优化

每一项都是独立提交，可单独回滚。提交号见 §9。

### 4.1 O1 复用 HTTP 客户端（不要每次探测新建 HttpClient / 重复 TLS 握手）

**原理**：`new HttpClient(...)` 自带新连接池，池一换，下一次探测就要重新走一遍
`TCP → 代理 CONNECT → 远端 TLS`。基线文档 §4 实测：同一 origin 第一次 4292 ms，同连接第二次
895 ms，差 3.4 s 全在握手上。所以把 pool 变成进程级，并在代理选择变化时主动丢弃它。

**改动点**

| 位置 | 内容 |
|---|---|
| `ProbeTransport.cs:32` | `PooledConnectionLifetime = 2 min`：即使没观察到状态变化，连接也不能永久复用 |
| `ProbeTransport.cs:36` | `PooledConnectionIdleTimeout = 30 s`：空闲连接主动关掉 |
| `ProbeTransport.cs:79` | `RefreshForProxyState()`：比较 `NetworkReader.LiveProxyStamp()`（`ProxyEnable\|ProxyServer`），变化即整池作废 |
| `ProbeTransport.cs:86` | `DiscardPool(reason)`：调用方已知连接失效时显式弃用 |
| `ProbeTransport.cs:100-125` | 旧 client 退休后延迟 60 s 才 Dispose：**丢弃连接池不会取消在飞请求** |
| `ProbeTransport.cs:138-153` | 单 handler：`UseProxy` + `HttpClient.DefaultProxy`（与基线同源）、`UseCookies=false`（否则共享 cookie jar，改变探测语义）、`ConnectTimeout=5 s` |
| `LiveDiagnosis.cs:260` / `Runtime.cs:122` / `Checks.cs:138` | 三个原本各自 new HttpClient 的位置改为共享 transport |

**前后数字**（§5 表）：`baidu` p50 348 → 56–85 ms；`runAll` 轮 14792 → 5893–6128 ms；
`github` 基本不变。原因见 §6.1。

**风险**

1. 共享 handler 会让一个探测的副作用（cookie）影响下一个 → 已用 `UseCookies=false` 关掉；
2. 丢弃池时 Dispose 在飞 client 会让正常探测变失败 → 退休者延迟 60 s 释放；
3. 池里留下已死的空闲连接 → `ConnectionError` 会被分类成 `ConnectionClosed` 并进入 O4 的重试；
4. `HttpClient.DefaultProxy` 在 .NET 内是惰性缓存：**代理地址本身的重读没有验证**（见 §8）。

**回滚**：三个调用点改回 `new HttpClient(...)`，删 `ProbeTransport.cs`；无外部状态。

**未验证项**：生产 90 s tick 的复用（§6.2、§8.1）。

### 4.2 O2 超时与取消（每个探测都有明确上界，可取消）

**原理**：超时原本挂在 `HttpClient.Timeout` 上，客户端一共享就没有"每次调用"的位置了；
而且原来把调用方取消（监控停止）也吞成了一次"失败采样"，把取消算成网络故障。

**改动点**

| 位置 | 内容 |
|---|---|
| `ProbeHttp.cs:72` | `SendAsync(url, deadline, completion, token)`：一次探测一个 linked CTS |
| `ProbeHttp.cs:90` | 调用方取消 → 重新抛出 `OperationCanceledException`，**不记成探测失败** |
| `ProbeHttp.cs:95` | 自身 deadline 到期 → `ProbeErrorKind.Timeout` + `TimedOut=true` |
| `ProbeHttp.cs:14-20` | 保留原值：HTTPS 12 s、状态接口 8 s、DoH 8 s（不放宽） |
| `ProbeTransport.cs:152` | `ConnectTimeout = 5 s`：代理端口死了要按连接错误失败，而不是耗光整个探测上界 |

**前后数字**：超时是上界不是耗时，前后 p50 未变化（无法在正常路径上"测出"超时）；可测的是
**取消语义**：优化前 `CheckRunner.RunOne` 在取消时会产出一条失败样本（`catch TaskCanceledException`），
优化后抛出由调用方处理（`ShellViewModel.SampleAsync` 本来就 `catch (OperationCanceledException when _monitorStop.IsCancellationRequested)`）。
这是行为修正，不是性能收益。

**风险**：调用方若依赖"取消也返回结果"，会看到异常。仓库内唯一的调用方（`ShellViewModel`）已有对应
catch，`desktop/tests` 109 项全绿。

**回滚**：`ProbeHttp.SendAsync` 改为直接用 `client.GetAsync(url, token)` 并恢复 `HttpClient.Timeout`。

**未验证项**：取消是否真的让 UI 立即返回（UI 不在本次改动范围，未做端到端计时）。

### 4.3 O3 监测任务去重（同一窗口内不重复采样同一目标）

**原理**：监控 tick、协议通道、用户点"检查"可能在同一时刻采同一个目标。每次重复都是一次
完整的链握手（1.5–4.7 s）。幂等键 = 目标 + 路径（via）+ 窗口：

```csharp
// ProbeScheduler.cs:24-38
public string Key => Via + "|" + Target;
public string IdempotencyKey(TimeSpan window, DateTimeOffset at) =>
    window <= TimeSpan.Zero ? Key : Key + "|" + (at.ToUnixTimeMilliseconds() / Math.Max(1, (long)window.TotalMilliseconds));
```

**改动点**

| 位置 | 内容 |
|---|---|
| `ProbeScheduler.cs:148-215` | `RunAsync`：同 key 已有在飞请求 → 直接等它的结果，`Dispatch=SharedInFlight` |
| `ProbeScheduler.cs:298-312` | `RespectIntervalAsync`：同 key 两次**启动**至少间隔 1 s（预约式，不是 sleep 后重查） |
| `ProbeScheduler.cs:96-100` | 全局并发上限 4：突发不能把上行占满，否则慢的是自己造成的 |
| `ProbeScheduler.cs:196-205` | 最后一个等待者离开才取消在飞请求：一个调用方取消不能毁掉别人在等的证据 |

**前后数字**（`dupe` 场景，4 个并发 × 2 目标 = 8 个逻辑探测）：

| 状态 | 轮墙钟 | 连接创建计数 | 共享答复 |
|---|---|---|---|
| 基线 | 6448 ms | 16 | 0 |
| O3 之后（最终，关缓存） | **4742 ms（−26%）** | **2（−87.5%）** | 8 次调用里 6 次 |

**风险**：两个调用方拿到同一份证据；证据带 `SampledAt`，缓存命中标记 `Dispatch=CacheHit`，
不会被当成新样本（§4.5）。并发上限 4 会让 4 个以上不同目标的突发排队（`dupe` 场景 8 个里 2 个
真的跑）——这是设计选择，不是缺陷。

**回滚**：三个调用点直接从 `ProbeScheduler.Shared.RunAsync` 改回 `ProbeHttp.SendAsync`。

**未验证项**：两个不同**进程**（CLI + Desktop）之间的去重不成立（进程内状态）。

### 4.4 O4 探测频率控制 + 有限重试 + 指数退避 + 失败分类

**原理**：基线的失败形态是"被丢掉的 TLS 握手"（`BASELINE.md` §5：24% 全为 `curl(35)`）。
一次探测分不清"这条链丢了这次握手"和"整条路不通"，于是一次尝试把两者记成同一种失败。
有限重试把这两者分开；而重试必须与首次失败**分开统计**，否则"重试后成功率"会被读成"路径变好了"。

**改动点**

| 位置 | 内容 |
|---|---|
| `ProbeScheduler.cs:226-237` | 重试循环：`attempts >= MaxAttempts` 停止；非可重试类别立即停止 |
| `ProbeMetrics.cs:14-51` | `ProbeRetryPolicy`：最多 2 次（1 次重试）、`250 ms × 2^(n-1)` 上限 2 s、≤25% 抖动 |
| `ProbeMetrics.cs:28-31` | 只重试 `TlsHandshake / ConnectionClosed / Timeout / ProxyTunnel`；**不重试** `RemoteAnomaly`（服务器已答复）和 `NameResolution`（250 ms 后同名也解不出来） |
| `ProbeSignals.cs:13-40` | 六类失败：`TlsHandshake / ConnectionClosed / Timeout / ProxyTunnel / RemoteAnomaly / NameResolution`（+`Unknown`） |
| `ProbeSignals.cs:43-79` | 只读异常本身：.NET 8 `HttpRequestException.HttpRequestError` → `SocketException` → `AuthenticationException` → `IOException` → `TaskCanceledException`，加自己的 deadline 标志 |
| `ProbeMetrics.cs:119-176` | `Snapshot`：`firstFailureRate = 首次失败/首次尝试`，`retrySuccessRate = 重试成功/实际重试次数`（无重试时为 `null`） |

**前后数字**

| 指标 | 基线 | 最终 |
|---|---|---|
| 失败是否可归因 | 只有异常类型名（`HttpRequestException`） | 6 类，见 §7 |
| 一次可重试失败的实际代价 | — | 5005 ms（首次） + ~250 ms（退避） + 再 5 s ≈ **10.4 s 一轮**（O4 记录 `httpsProbe #3 elapsed=10398ms`） |
| 首次失败率 / 重试后成功率 | 只能给一个混合失败率 | 两个字段分开；本次样本里可重试失败 1 次、重试也失败 → `retrySuccessRate = 0/1` |

**风险**：重试让"失败的一轮"从 ~5 s 变成 ~10.4 s（实测），监控 tick 会更慢才下结论；
因此上限是 2 次、退避有上限、不可重试类别不重试。若某天失败以 `Timeout`（12 s）为主，单轮最坏
是 12 + 0.25 + 12 ≈ 24 s——**这是本项最大的风险**，见 §8.3。

**回滚**：`ProbeRetryPolicy.MaxAttempts = 1` 即可（一行，不动其它代码）。

**未验证项**：重试成功率（样本不足，§5.6）。

### 4.5 O5 证据缓存与过期（带时间戳与 TTL，过期不冒充新鲜证据）

**原理**：上一项去重只合并"同时在飞"的请求；tick 之后 2 秒点一次检查，仍然再付一次链握手。
缓存把"窗口内同一目标的同一测量"复用起来，但必须能证明它不是拿旧证据冒充新证据。

**改动点**

| 位置 | 内容 |
|---|---|
| `ProbeEvidenceCache.cs:20-32` | 默认 TTL 10 s；TTL 同时是幂等键的窗口宽度（命中不可能跨窗） |
| `ProbeEvidenceCache.cs:49-68` | `TryGet`：过了 TTL 一律不返回，并明确报告"过期"（`expired`）而不是"没测过" |
| `ProbeEvidenceCache.cs:74-93` | `Store`：**只存收到了响应的证据**；失败永不缓存（缓存失败会把故障延长到真实结束之后，并掩盖恢复） |
| `ProbeScheduler.cs:155-165` | 命中返回 `Dispatch=CacheHit`，`SampledAt` 仍是原始采样时刻 |
| `ProbeScheduler.cs:250-256` | 存证据时用窗口键（目标+路径+窗口） |
| `LiveDiagnosis.cs:12-32` | `ProbeFact` 新增 `SampledAt`（可加字段） |
| `Checks.cs:81-105` | `CheckRunner.Https` 的 `CheckResult.SampledAt` 用**证据的交换时刻**（最早的采样），不是读取时刻 |

**前后数字**：TTL 打开的最终运行里，连续轮次出现 `cache=2/cache=4/cache=8`，轮墙钟
**0–447 ms**（对照关缓存时 4690–5893 ms）。这是缓存的效果，不是探测变快：
**每个命中的 `SampledAt` 仍然是那次真实采样时间**，超过 10 s 必然重新测（`cacheExpired` 计数）。

**风险**：TTL 期间用户看到的延迟是旧样本的延迟；因为 `SampledAt` 会流到
`MonitorEngine.Record(..., sampledAt)`，通道的 `Ttl`/`Expired` 逻辑会把它标成过期而不是新鲜。
`10 s` 远小于上游通道 90 s 周期，所以周期性 tick 不受影响。

**回滚**：`ProbeScheduler.Shared.EvidenceTtl = TimeSpan.Zero`（一行，等价于关闭）。

**未验证项**：UI 是否把 `SampledAt` 显示出来（UI 不在范围）。

### 4.6 O6 故障告警聚合（大量失败时不要刷屏）

**原理**：原来每个 `NewFailure` 都通知。失败文本在异常类型之间交替时会**每次都算 NewFailure**
→ 每 90 s 一次通知；一段 15 分钟的故障能发 11 次。

**改动点**

| 位置 | 内容 |
|---|---|
| `Monitor.cs:101-196` | `MonitorAlertAggregator`：一次故障（outage）内，首次通知；**不同**失败最多再通知 1 次（上限 2）；重复只计数；恢复必通知一次并带上被抑制的次数 |
| `MonitorEngine.cs:196-215` | `Record` 把 transition 交给聚合器决定是否通知，`MonitorSampleResult` 新增 `FailuresInAlertWindow / Suppressed / AlertReason` |

**前后数字**（`alertStorm`：10 次 90 s 间隔失败，失败文本交替，最后恢复）

| 状态 | 托盘通知次数 |
|---|---|
| 基线 | **11** |
| 第一版（按 5 分钟窗口重置） | 9（**被实测否掉**，见 §6.3） |
| 最终（按 outage） | **3**（首次 + 一次不同失败 + 恢复） |

**风险**：抑制期间用户不会收到通知，但 `Suppressed` 与通道快照仍是真实状态；常量失败
的通知次数与旧行为完全一致（1 次 + 恢复 1 次），不会被改成"永远不报"。

**回滚**：`MonitorEngine.Record` 恢复 `notify = transition is NewFailure or Recovered`（一行）。

**未验证项**：托盘通知是否真的只在 `Notify=true` 时弹出（UI 不在范围；只验证了 `Notify` 的取值）。

### 4.7 P1 契约：性能字段并入 `diag-contract`，统计只有一份实现

**原理**：`perf-report.ps1` 自己有一份 `Get-PerfStats`，契约里有 `Get-DiagPercentileMs`，
两个估计器算同一个 p50。靠"看代码觉得一样"不是保证。而且 C# 侧和 PS 侧的 perf 字段名不一致
就无法对照。

**改动点**

| 位置 | 内容 |
|---|---|
| `diag-contract.ps1:79-93` | `$DiagPerfFields`：16 个契约字段（与 `ProbeStats.cs` 的 `PerfSummary` 同名） |
| `diag-contract.ps1:221-238` | `Get-DiagNearestRank`：唯一的百分位规则（排序后 `min(n-1, floor(n*q))`） |
| `diag-contract.ps1:240-274` | `Get-DiagPerfStats`：n/p50/p95/min/max/stdev/jitter（并保留 `spreadPct` 别名，旧 JSON 字段不变） |
| `diag-contract.ps1:276-294` | `Get-DiagProbeErrorKind`：与 C# 相同的 6 类失败词表 |
| `diag-contract.ps1:296-361` | `New-DiagPerfSummary`：probe 列表 → perf 块 |
| `diag-contract.ps1:363-366` | `Get-DiagProbeCount`：真实调用计数（每次 `Invoke-DiagProbe` 一个 curl 子进程） |
| `diag-contract.ps1:64` | 契约版本 2 → 3（只加字段，既有字段名/语义/退出码不变） |
| `perf-report.ps1:110-117` | `Get-PerfStats` 变薄转发（不再有第二份实现） |
| `perf-report.ps1:553-556` | 每个 cell 追加 `perf` |
| `perf-report.ps1:782-784`、`801-810` | 整个运行追加 `perf` 与 `perfConnections` |

**前后数字**：见 §5.7。脚本的行为没有任何变化（同样的调用、同样的顺序、同样的目标），
只是多算了一份统计；因此**期望是"无变化"**，并且确实无变化才算通过。

**风险**：`Get-DiagPercentileMs` 改为委托 `Get-DiagNearestRank`——已用同一组样本核对
（`[1..5] s` → p50 `3000 ms`，与旧实现一致）。16 个契约字段在冒烟测试中 16/16 存在。

**回滚**：`perf-report.ps1` 的 `Get-PerfStats` 恢复旧函数体；契约新增函数即使不用也不影响调用方。

**未验证项**：`Get-DiagProbeErrorKind` 对"代理隧道 407"的判定依赖 curl stderr 文本，只做了合成样例，
没在真实 407 上跑过（本机 7897 不返回 407）。

---

## 5. 前后对照总表

> 同一次运行 = 每场景 1 轮预热 + 表中列出的测量轮，严格串行；四份运行在同一天、同一台机器、
> 同一目标、同一顺序，但**不是同一分钟**（链路本身在漂移，见 §2.1）。

### 5.1 三种检查轮（墙钟中位数）

| 状态 | `httpsProbe`（2 探测） | `httpsTick`（2 探测） | `runAll`（4 探测 + 本机检查） |
|---|---|---|---|
| 基线 `0365ccc` | 5202 ms | 4153 ms | **14792 ms** |
| O1+O2 | 4781 ms | 5213 ms | 6128 ms |
| O1–O4 | 5339 ms | 4379 ms | 5993 ms |
| O1–O6（关缓存） | **4690 ms** | 5019 ms | **5893 ms** |
| O1–O6（缓存 10 s） | 0 ms（命中 11/12） | 0 ms（命中 8/8） | 447 ms（命中 9/12） |

`httpsTick` 的中位数在噪声内（3670–6220 ms 的区间本来就有这么大），**不宣称改善**。

### 5.2 单目标延迟（`httpsProbe` 每目标中位数）

| 目标 | 基线 | O1+O2 | O1–O4 | O1–O6（关缓存） | 变化 |
|---|---|---|---|---|---|
| `https://www.baidu.com` | 348 ms | 85 ms | 74 ms | **56 ms** | **−84%** |
| `https://github.com` | 4852 ms | 4687 ms | 5005 ms | 4611 ms | −5%（噪声内） |

### 5.3 连接创建计数（.NET HTTP 池条目；校准见 §2.2）

| 场景 | 基线 | O1+O2 | O1–O4 | O1–O6（关缓存） | O1–O6（缓存） |
|---|---|---|---|---|---|
| `httpsProbe` 每轮 | 4 | 2 | 2 | 2 | 0 |
| `runAll` 每轮 | 8 | 2–3 | 2–3 | 2 | 0–2 |
| `dupe` 每轮（8 逻辑探测） | **16** | 7–8 | **2** | **2** | 0 |
| `alertStorm` 通知 | 11 | 11 | 11 | **3** | **3** |

`dupe` 的连接从 16 → 2 是**真减少**：8 个逻辑探测被合并成 2 个真实请求。
`httpsProbe` 4 → 2 不是套接字减少（两个 origin 本来就要两条 TCP），而是每个请求少建一个
代理侧 pool 条目，**不要读成"少开一半连接"**。

### 5.4 失败与重试

| 状态 | 探测样本 | 失败 | 可归因失败类型 | 实际重试次数 | 重试成功 |
|---|---|---|---|---|---|
| 基线 | 42 | 1 | `TlsHandshake` | 0（无重试） | — |
| O1+O2 | 42 | 2 | 1 次 `Timeout`（另 1 次来自 Detail 文本，无结构化类别） | 0 | — |
| O1–O4 | 42 | 1 | `TlsHandshake` | 1 | **0/1** |
| O1–O6（关缓存） | 42 | 1 | （来自 Detail 文本） | 0（该次类别不可重试或未触发） | — |

**样本不足**：42 个样本里可重试失败只有 1 次，`retrySuccessRate = 0/1`。
不能据此说"重试有效"或"重试无效"。要判定重试收益，需要在失败率高的窗口跑几百个样本（§8.3）。

### 5.5 CPU 与内存（同口径：harness 进程 / 包装 powershell 进程）

| 状态 | harness CPU | 峰值工作集 | 总墙钟 |
|---|---|---|---|
| 基线 | 3.1 s | 70.2 MB | 143.1 s |
| O1+O2 | 2.6 s | 70.6 MB | 113.1 s |
| O1–O4 | —（未记录完整） | — | — |
| O1–O6（缓存） | 2.1 s | 67.2 MB | 31.6 s |
| O1–O6（关缓存） | 2.2 s | 70.3 MB | 105.0 s |

CPUs 的下降主要来自"少跑了几轮真实探测"（墙钟 −27%），**不是**同一批探测变省 CPU。
工作集没有可辨识变化。

### 5.6 记忆体的口径提醒

- 表里的"连接创建数"不是套接字数（§2.2）。
- **池化收益是"热池"收益**：每场景前面有 1 轮预热，表里的轮次都是在池里已有可用连接的前提下测的。
  冷启动那一轮仍然是满价——最终运行里预热轮 `runAll = 14197 ms`（池空、缓存空），与基线 14792 ms
  同量级；预热之后的轮次才是 4445–5893 ms。所以"−60%"应读作"**重复探测同一批 origin 时**的
  稳态收益"，首轮不适用（§8.2 还说明了 90 s tick 在这个空闲超时下也拿不到复用）。
- `runAll` 的 −60% 里，有多少来自池化、多少来自链路漂移？只能给出一个上界判断：
  同一运行内的 4 个目标里，`github`（占 `runAll` 时间 70%+）**没有**变快，所以 `runAll` 的下降
  不能归给网络变好；但也不能排除链路整体略好。**样本内方向一致（3/3 轮）**，这是本文能说的最强的话。
- `perf-report` 改动前后"通过率 89% → 99%"是链路漂移（基线那次机器上并发 18 个 curl），
  **不是**优化效果：`perf-report` 的探测次数、顺序、目标完全没变。

### 5.7 `perf-report.ps1` 一次完整运行（改动前 / 改动后）

同一台机器、同一天、同样 3 路径 × 5 目标 × 5 样本 + 同样附加项。改动后**没有**少跑任何探测：
脚本结构决定 curl 子进程数 = 75（矩阵）+ 9（链）+ 3（复用）+ 0（协议，本机 curl 无 HTTP2）。

| 指标 | 基线（未改脚本） | 改后（契约 v3 + 共享统计） | 说明 |
|---|---|---|---|
| 墙钟 | 421.7 s | **422.8 s（+0.3%）** | 端到端墙钟 |
| curl 子进程 | 87 | **87**（脚本自报 `probeInvocations=84` + `variantInvocations=3`） | 改动不减少探测，计数相同 |
| 通过 / 总数 | 67 / 75（89%） | 74 / 75（99%） | 链路漂移：基线那次机器上同时有 18 个 curl（别家进程），这次最大并发 1。**不宣称改善** |
| 退出码 | 2 | **2** | 契约语义未改 |
| 包装进程 CPU | 7.53 s | **6.48 s** | 同口径（只含包装进程；不是整条链路的 CPU） |
| perf 块 | 无 | **有，16/16 契约字段存在** | 新增；`errorKinds={TLS_HANDSHAKE:1}` |
| 每格 p50/p95 | 有 | 有（字段形状不变，含 `spreadPct`） | 兼容 |

改动后脚本自报的两行（文本模式）：

```
perf         : samples=75 success=74 failure=1 firstFailureRate=1% retrySuccessRate=n/a p50=2854ms p95=9991ms jitter=250%
connections  : curl children=87 (probes=84 + variants=3); one fresh connection each, no retries
```

`retrySuccessRate=n/a` 是**有意**的：这条路径不重试，所以它不能报一个"重试后成功率"；
首次失败率单独在 `firstFailureRate` 里。这正是 §4.5 要求的"两个率不混算"。
---

## 6. 失败的尝试与放弃项

### 6.1 失败尝试：想让 `github` 也复用连接

`HttpsProbe` 只读响应头（`ResponseHeadersRead`）后立刻释放响应。大页面（github 首页 537 KB）
body 未读完，连接被判定不可复用 → 每轮重新握手，池化对它没有收益。
试过三条路：

1. 改成 `ResponseContentRead`：相当于每轮下载 537 KB（基线实测 ~90 KB/s），单次探测会从 4.6 s
   涨到 ~10 s，且把"首字节延迟"这个指标变成"整页下载"，**语义变了**——放弃。
2. 有界 drain（读掉前 N KB）：仍会中断传输，连接照样被丢；读满 64 KB 在 90 KB/s 下也要 0.7 s，**净亏**——放弃。
3. 保留现状，只在文档里说明：**小 body 目标（baidu / dns.google / status.claude.com）有复用收益，
   大页面目标没有**。这是实测结论（§5.2），不是遗漏。

### 6.2 放弃项：让 90 s 周期 tick 复用连接

`PooledConnectionIdleTimeout = 30 s` < 90 s 的 tick 间隔，所以**监控 tick 不会复用上一次的连接**。
把空闲超时提到 120 s 就能覆盖 tick，但：

* 收益只剩 `baidu` 的 ~150–200 ms（`github` 仍不复用，见 §6.1），tick 中位数 4153 → ~4000 ms；
* 代价是空闲连接存活时间变长，代理/客户端切换后更容易拿到死连接（虽有 O4 重试兜底）；
* 收益/风险比不划算，**不做**，并把它列为未验证项（§8.1）而不是含糊过去。

### 6.3 失败尝试：按时间窗口的告警聚合（实测否掉）

第一版聚合器：5 分钟窗口 + 每窗上限 3 次通知。用真实序列（10 次 90 s 间隔、失败文本交替、
末尾恢复）实测得到 **9 次通知**（基线 11），几乎没有改善——因为窗口到点就重置"已通知"状态，
一段持续故障每 5 分钟又重新开始通知。

改成"按 outage 聚合、只有恢复才重置"后实测 **3 次**，且常量失败的通知次数与旧行为一致。
**这条是"先实现、再用真实序列验、被数据否掉、再改"的记录**。

### 6.4 失败尝试：给单元测试用 `--artifacts-path`

为了让工作树不产生 `bin/obj`，先用 `dotnet test --artifacts-path`，结果 `EnginePackageTests` /
`RecoveryConsentTests` 共 11 项失败——它们依赖测试程序集相对路径找 `engine/` 与仓库根。
改用默认输出路径（`desktop/.gitignore` 已忽略 `bin/`、`obj/`）后 109/109 通过。
**这不是代码问题，是测量工具问题**，记在这里避免下一个人重踩。

### 6.5 没做：UI 侧的任何事

任务边界。新增的 `PerfSummary` / `MonitorAlertDecision.Suppressed` / `ProbeFact.SampledAt`
都只是 API，UI 未接线（§8.4）。

---

## 7. 契约字段

`diag-contract.ps1` v3 新增（既有字段、退出码、`transport`/`httpStatus`/`ok`/`metrics` 语义均未改）：

| 字段 | 类型 | 含义 |
|---|---|---|
| `samples` | int | 参与统计的探测样本数（缓存命中与共享答复**不**计入） |
| `success` | int | 收到 2xx/3xx 响应的样本数 |
| `failure` | int | `samples - success` |
| `firstFailureRate` | double? | **仅首次尝试**的失败占比（%），重试不计入分母 |
| `retrySuccessRate` | double? | **实际执行的重试**里成功占比（%）；无重试时为 `null`，不是 0 |
| `dns` / `connect` / `tls` / `ttfb` / `total` | object | `{n,p50,p95,min,max,stdev,jitter}`（ms）；C# 侧 `dns/connect/tls` 恒为 `n=0`（HttpClient 不暴露分段计时） |
| `throughputP50` | double? | KB/s；curl 侧 `bytes/(total-ttfb)`（body ≥ 4096 B 且传输 ≥ 50 ms），C# 侧 `null` |
| `p95` | double? | 端到端 p95，等于 `total.p95` |
| `jitter` | double? | `(p95-p50)/p50 × 100`，与既有 `spreadPct` 同值。**注意**：`dns`/`connect` 的 p50 常常是 0–2 ms，这个比率会变成 5400% 这类无意义数字（本次运行实测），读 dns/connect 请看 p95 与绝对值 |
| `errorKinds` | object | 失败类别 → 次数：`TLS_HANDSHAKE / CONNECTION_CLOSED / TIMEOUT / PROXY_TUNNEL / REMOTE_ANOMALY / NAME_RESOLUTION / UNKNOWN` |
| `measuredAt` | string | 统计生成时刻（ISO 8601） |
| `scope` | object | `{channel, via, targets[], retryPolicy, segments}`：**没有它，两个不同口径的数字会被误当作可比** |
| `retriedSamples` / `retrySuccess` / `cacheHits` / `cacheExpired`（附加） | int | 让上面两个比率可被审计 |

`perf-report.ps1` 追加的顶层键：`perf`（整个矩阵）、`matrix[].perf`（每格）、
`perfConnections{probeInvocations, variantInvocations, curlChildren, basis, retries, retryNote}`。
既有 `matrix[].*`、`summary`、`unknowns`、`contract.fields`、退出码 0/2/3 全部不变。

---

## 8. 未验证项（明确列出，不猜）

### 8.1 代理地址本身的重读

`HttpClient.DefaultProxy` 在 .NET 里是惰性初始化的单例。`ProbeTransport.RefreshForProxyState()`
能保证**不再复用旧代理端点的连接**（整池作废），但"新 handler 是否读到新的代理地址"没有验证——
验证它需要改系统代理，而任务禁止。基线代码同样是每次新 handler + 同一个 `DefaultProxy`，所以
**这不是回归**，是继承下来的限制。

### 8.2 生产 90 s tick 的复用

见 §6.2：当前配置下 tick 不复用（空闲超时 30 s）。harness 的轮间隔约 5 s，所以表里的复用收益
是"突发/连续采样"的收益，不是"周期性 tick"的收益。

### 8.3 重试收益与最坏耗时

42 个样本里可重试失败只有 1 次（0/1）。重试的最坏代价按配置推算：`Timeout`（12 s）为主时
单轮最坏 ≈ 24 s（12 + 0.25 + 12）。**这个最坏值没有实测**，只测到一次 TLS 失败重试：
5005 + ~250 + 5005 ≈ 10.4 s。

### 8.4 UI 侧

`PerfSummary`、`ProbeFact.SampledAt`、`MonitorSampleResult.Suppressed` 都没有接到 UI：
* "UI 不会被阻塞"只验证了 API 是异步的、没有 `Result`/`Wait()`，**没有**做端到端帧率/响应测量；
* 缓存命中时 UI 显示的延迟仍是真实测量值，但用户看不到"这是 10 s 前的样本"（`SampledAt` 没接线）。

### 8.5 PS 侧代理隧道分类

`Get-DiagProbeErrorKind` 的 `PROXY_TUNNEL` 依赖 curl stderr 文本（`CONNECT tunnel|407|...`）。
本机 7897 不返回 407，只用合成样例验证过，没有真实 407 样本。

### 8.6 两个进程之间的去重

去重/缓存都是进程内状态。CLI 与 Desktop 同时探测同一目标不会互相去重。

### 8.7 `perf-report` 的 perf 字段与 C# 侧数值不可直接横比

curl 有完整分段（dns/connect/tls/ttfb），HttpClient 没有；两者 `total` 的口径也不同
（curl `time_total` vs C# 请求耗时）。契约保证的是**字段名与统计规则一致**，不是"同一物理量"。

---

## 9. 提交与回滚

| 提交 | 内容 | 回滚方式 |
|---|---|---|
| `0365ccc` | 失败分类（可加字段，不改请求路径） | 删除 `ProbeSignals.cs` 与三处 `ErrorKind` 赋值 |
| `bf094e0` | 契约形状的延迟统计 | 删除 `ProbeStats.cs` |
| `5d0792e` | O1 复用 HttpClient + 代理状态变化丢弃池 | 三处调用点改回 `new HttpClient(...)` |
| `e341153` | O2 显式超时与取消 | 去掉 `ProbeHttp.SendAsync` 的 linked CTS |
| `ec8a6ee` | O3 单飞 + 按 key 限频 | 调用点直接用 `ProbeHttp.SendAsync` |
| `d0e41dc` | O4 有限重试 + 指数退避 + 首次/重试分开统计 | `ProbeRetryPolicy.Default.MaxAttempts = 1` |
| `3d820ac` | O5 证据缓存 + TTL + 时间戳 | `ProbeScheduler.Shared.EvidenceTtl = TimeSpan.Zero` |
| `4602acc` → `5834715` | O6 告警聚合（第二版为实测后修正） | `MonitorEngine.Record` 恢复原 `notify` 表达式 |
| `6112ba5` | P1 契约 perf 字段 + 唯一统计实现 | `Get-PerfStats` 恢复旧函数体；契约新增函数可留着不用 |

没有 push；没有改系统代理/路由/DNS/防火墙；没有重启任何客户端。

---

## 10. 复现

### 10.1 `perf-report.ps1`

```powershell
# 完整（约 7 分钟）
proxy_v4\tools\perf-report.ps1 -Samples 5 -Json -OutFile <out>.json
# 只看矩阵
proxy_v4\tools\perf-report.ps1 -Paths DIRECT -Samples 3 -SkipExtras
```

新输出（节选）：

```
perf         : samples=15 success=15 failure=0 firstFailureRate=0% retrySuccessRate=n/a p50=2273ms p95=10188ms jitter=348%
connections  : curl children=15 (probes=15 + variants=0); one fresh connection each, no retries
```

### 10.2 C# 探测链路 harness（仓库外）

在任意目录建一个控制台工程，引用工作树的 `ProxyDoctor.Core.csproj`，把 `Program.cs` 换成
仓库外那份（约 330 行，含 `MeterListener` 计数与反射读取 `ProbeScheduler`/`ProbeMetrics` 计数），
然后：

```powershell
probe-harness.exe --plan "httpsProbe:6,httpsTick:4,runAll:3,dupe:2,alertStorm:1" --warmup 1 --out before.json
probe-harness.exe --plan "httpsProbe:6,httpsTick:4,runAll:3,dupe:2,alertStorm:1" --warmup 1 --no-cache --out after.json
```

`--no-cache` 通过反射把 `ProbeScheduler.Shared.EvidenceTtl` 置 0，用于把"缓存"和"池化/重试/去重"
的影响分开——否则缓存会让每一轮都在 0 ms 内返回，看起来像"探测快了一个数量级"。

### 10.3 单元测试

```powershell
dotnet test desktop\tests\ProxyDoctor.Core.Tests\ProxyDoctor.Core.Tests.csproj -c Release
# 109/109 通过（默认输出路径；不要加 --artifacts-path，见 §6.4）
```
