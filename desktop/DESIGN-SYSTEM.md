# CAB 桌面端设计系统 · 方向 D「仪表级生命体」

> **状态：稳定地基 + 方向 D 已落地。**
> 令牌文件（`Themes/Primitives.xaml`、`Themes/Tokens.Light.xaml`、`Themes/Tokens.Dark.xaml`、
> `Themes/Controls.xaml` 及主题包 `Themes/Light.xaml` / `Themes/Dark.xaml`）是对外契约：
> 键名与类型不随意改动，只允许**成对新增**。首页与各页面的视觉都由这套令牌推导，
> 页面里不出现任何颜色、字号、字体族的字面量。

---

## 1. 文件与加载方式

| 文件 | 内容 | 谁依赖它 |
| --- | --- | --- |
| `Themes/Primitives.xaml` | 字体族、字号、行高、字重、间距、圆角、描边、动效（与主题无关） | 所有页面、控件 |
| `Themes/Tokens.Light.xaml` | 浅色**颜色**令牌（Brush / Color / 阴影），由 OKLCH 表生成 | 所有页面、控件 |
| `Themes/Tokens.Dark.xaml` | 深色颜色令牌，键名与浅色完全一致，只换 L 档 | 所有页面、控件 |
| `Themes/Controls.xaml` | 按钮/输入/徽章/表格/进度/滚动条/焦点/开关/仪表行等共享模板（颜色全部走 `DynamicResource`） | 所有页面 |
| `Themes/OkLab.cs` | sRGB ⇄ OKLab/OKLCH、感知插值、WCAG 对比度、单调逼近函数 | 令牌生成、仪表动画 |
| `Themes/Palette.cs` | **唯一色板真源**：每个角色一个 OKLCH 三元组 + 对比度说明 | `Tokens.*.xaml`（生成）、`Instruments/*`（绘制） |
| `Themes/Light.xaml` | 主题包 = Primitives + Tokens.Light + Controls | `App.xaml`、主题切换 |
| `Themes/Dark.xaml` | 主题包 = Primitives + Tokens.Dark + Controls | 主题切换 |
| `Instruments/InstrumentModel.cs` | 七个概念各自的字段与全部公式 | 仪表、文案 |
| `Instruments/InstrumentRunner.cs` | 十组检查的**真实只读**执行器 | 仪表 |
| `Instruments/InstrumentView.cs` | 边缘生命体、1px 缝、状态标记、动效泵、按钮弹簧 | 首页 |
| `Instruments/InstrumentText.cs` | 仪表允许说的每一句话（结论/边界/七个读数） | 仪表 |

`App.xaml` 只合并一个主题包；切换主题 = 换掉这一个字典（`MainWindow.ApplyTheme`）：

```csharp
merged.Clear();
merged.Add(new ResourceDictionary { Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative) });
```

页面、控件、`RecoveryConsentWindow`、`Diagnosis/DiagnosisWindow` 全部用 `DynamicResource` 取色取字体，
所以一次替换即可让所有打开中的窗口一起换肤。`--theme dark` 截图走同一条运行期路径。

---

## 2. 令牌

### 2.1 色板在 OKLab 里定义，不在这里手写

`Themes/Palette.cs` 的每个角色是一个 OKLCH 三元组 `(L, C, h)`；`Tokens.*.xaml` 里的 sRGB 十六进制
是**这份表的输出**，不是输入。生成与校验都是程序完成的：

```powershell
ProxyDoctor.exe --print-tokens tokens.txt     # 角色、浅/深 hex、okLCH、实测对比度
ProxyDoctor.exe --verify-tokens verify.txt    # 重新推导并与已加载的 XAML 画刷逐键比对
```

`--verify-tokens` 的验收输出：`tokens: OK — every brush equals its OKLCH derivation (0 drift)`，
并额外检查兼容别名：`App.Accent` 在浅色 = `#994F31`（h 42.1°）、深色 = `#D58966`（h 45.3°），
两者都等于各自的 `Brand`，且都在暖色带（h < 90°）内 —— 这条断言就是"再也不能把深色品牌换成青色"。

**色相锚点只有几个，且两套主题共用**（这是"切主题不等于换品牌"的结构性保证）：

| 角色族 | 色相 | 浅色 L | 深色 L |
| --- | --- | --- | --- |
| 中性/文字（暖纸、暖墨） | 62° | 0.212 – 0.990 | 0.140 – 0.958 |
| 品牌（陶土） | 42°（深色 45°） | 0.512 | 0.700 |
| 键光 / 警告（琥珀） | 68° | 0.520 | 0.826 |
| 成功（绿） | 155° | 0.512 | 0.760 |
| 危险（橙红，不用纯红） | 27° | 0.512 | 0.720 |
| 信息（唯一冷色） | 250° | 0.512 | 0.740 |
| 未支持（藕紫） | 300° | 0.520 | 0.740 |

旧问题：浅色品牌是 `#8C4A32`（h≈40），深色品牌是 `#4CC2FF`（h≈235），相差 165°，
切主题等于换了一个产品。现在 `App.Accent` 这类兼容别名也指向同一个 `Brand` 令牌，
深色只把 L 从 0.512 提到 0.700，色相差 3°。

### 2.2 WCAG AA：两处不达标已修

| 角色 | 旧值 | 旧对比度 | 新值（OKLab L） | 新对比度 |
| --- | --- | --- | --- | --- |
| 浅色 `Warning` | `#B4820F`（L≈0.610） | **3.77:1** ✗ | `#915B0E`（L=0.520） | **5.17:1** ✓ |
| 浅色 `TextTertiary`（InkFaint） | `#9A9287`（L≈0.560） | **4.25:1** ✗ | `#6F6761`（L=0.520） | **5.06:1** ✓ |

对照证据：同一套换算在 L=0.560 的中性档上量得的正是 **4.25:1**（与旧 InkFaint 的实测一致），
说明生成器与当初的人工测量是同一套判据。深色主题同档分别为 10.90:1 与 5.28:1。

全部正文色（`--print-tokens` 的 AA 段，针对页面底色 `Surface`）：

| 角色 | 浅色 | 深色 |
| --- | --- | --- |
| `TextPrimary` | 16.14:1 | 16.71:1 |
| `TextSecondary` | 8.16:1 | 9.35:1 |
| `TextTertiary` | 5.06:1 | 5.28:1 |
| `Brand` | 5.45:1 | 6.85:1 |
| `Success` / `Warning` / `Danger` | 5.03 / 5.17 / 5.54 | 9.12 / 10.90 / 7.29 |
| `Unsupported` | 5.14:1 | 8.08:1 |
| `OnBrand` on `Brand` | 5.70:1 | 6.71:1 |

`Unknown` 与 `Skipped` 的档位是按**自身浅底徽章**选的（徽章里文字压在 `*Soft` 上）：
浅色 L=0.520/0.512、深色 L=0.640，两者在 `*Soft` 上都 ≥4.7:1，不只是"在白底上够"。

### 2.3 语义色与品牌色分离

| 令牌 | 浅色 | 深色 | 用途 |
| --- | --- | --- | --- |
| `Surface` / `SurfaceRaised` / `SurfaceSunken` / `SurfaceHover` | `#F7F4F0` / `#FEFBF9` / `#F1ECE7` / `#F6F0EA` | `#14100C` / `#1F1A15` / `#0C0806` / `#2A231E` | 底色梯度 |
| `Border` / `BorderStrong` | `#E5DED9` / `#D2CBC4` | `#352F2A` / `#4C453F` | 1px 线与描边 |
| `Brand` / `BrandHover` / `BrandPressed` | `#994F31` / `#AC6346` / `#8A4428` | `#D58966` / `#E79D7B` / `#BF7858` | 品牌与主操作 |
| `Success` / `Warning` / `Danger` | `#417354` / `#915B0E` / `#A2453D` | `#82C298` / `#F5B977` / `#E1897F` | 通过 / 需关注 / 失败 |
| `Unsupported` | `#6F608C` | `#B0A3CC` | **这台机器测不了**（不是失败，也不是通过） |
| `Skipped` | `#7A736D` | `#7A736D` | **没有执行** |
| `Neutral` | `#8B8580` | `#625C58` | 孔径的"无证据"档：灰、不发光 |
| `FocusRing` | `#99994F31` | `#99D58966` | 焦点环 = `Brand` 60% alpha |

阴影只有两级（`Shadow.Low`、`Shadow.Popup`，`x:Shared="False"`，深色加深）；
`Color.Shadow` 是系统里唯一保留的纯黑字面量，它不表达主题语义。

### 2.4 字体与字号

| 键 | 值 | 说明 |
| --- | --- | --- |
| `FontUi` | `Segoe UI Variable Text, Segoe UI, Microsoft YaHei UI` | 英文 Segoe UI Variable，中文由 Microsoft YaHei UI 承接 |
| `FontMono` | `Cascadia Mono, Consolas, Microsoft YaHei UI` | 数字、时间戳、证据行：**等宽**，数字变化不推挤整行 |

字号 11/12/13/14/16/20/26/34（`Font.Size.*`），行高 1.4–1.6（`Line.*`），字重只有 400/600/700。
文字样式集中在 `Controls.xaml`：`Text.Hero`、`Text.Display`、`Text.Section`、`Text.Title`、
`Text.Body`、`Text.BodyStrong`、`Text.Secondary`、`Text.Caption`、`Text.Eyebrow`、`Text.TableHeader`、
`Text.Mono`、`Text.Code`，以及方向 D 新增的 `Text.Track`（等宽 eyebrow）、`Text.Numeric`（等宽数值）、
`Metric.Value` / `Metric.Label` / `Metric.Note`、`Text.StateLabel`。
页面**不允许**写 `FontSize="14"`，也不允许自己拼行高。

### 2.5 间距、形状、动效

| 组 | 键 | 值 |
| --- | --- | --- |
| 间距（`Thickness`） | `Space.Xs/Sm/Md/Lg/Xl/Xxl/Xxxl` | 4 / 8 / 12 / 16 / 24 / 32 / 48 |
| 圆角（`CornerRadius`） | `RadiusSm/Md/Lg/Xl` | 4 / 8 / 12 / 16 |
| 描边 | `Border.Thickness` | 1 |
| 动效（秒） | `Motion.MicroSeconds` / `Motion.PageSeconds` | 0.14 / 0.22 |
| 布局 | `Layout.SidebarWidth` / `Layout.ContentMaxWidth` | 196 / 1120 |

---

## 3. 方向 D 的三个视觉通道

| 通道 | 数据来源 | 公式 |
| --- | --- | --- |
| **弧长** | 已得结论数 | `arc = concluded / total`，`concluded ∈ {Pass, Warn, Fail, Unsupported}` |
| **孔径亮度** | 健康度（可为 `null`） | `aperture = clamp(1 − (Fail + 0.5·Warn) / (Pass+Warn+Fail), 0, 1)`；分母为 0 **或本次实测覆盖率 < 60%** 时为 `null`（拒绝给出健康档） |
| **弧色** | 最差结论 | 严重度 `Fail 5 > Warn 4 > Unsupported 2 > Pass 1`，Unsupported 排在 Warn 之下 |

绘制在 `Instruments/InstrumentView.cs`（`RimOrganismElement`）：暗盘 + 三段边缘光
（宽晕 / 中晕 / 亮核，高斯衰减 `exp(-k·f²)`，f = 距弧头的归一化距离）、对侧冷边、
1px 未点亮刻度、弧头四点闪。**不动画时进入点都不重绘**（见 §5）。

**分栏用 1px 缝 + 30px 渗出**（`SeamElement`）：竖缝在首页左右两栏之间，横缝在每页标题下方；
缝的颜色是当前状态的色（首页取仪表的 Tone），渗出用 30px 线性渐变代替面板描边。
这也是各页统一去掉"标题下面再加一条边框"的地方。

---

## 4. 七个概念彻底分离（含三处语义缺陷的修法）

`Instruments/InstrumentModel.cs` 里七个概念各自有字段、各自有文案，**从不合成一个分数**。

| # | 概念 | 字段 | 公式 / 判据 |
| --- | --- | --- | --- |
| 1 | 诊断执行进度 | `Progress` = `Concluded / Total` | `Concluded` 只含 `Pass/Warn/Fail/Unsupported`；`Skipped/Pending/Running` **不推进** |
| 2 | 实际检测覆盖率 | `Coverage` = `MeasuredCount / Total` | `Measured` 只含 `Pass/Warn/Fail`；`Unsupported` 没有测量，不算覆盖 |
| 3 | 有效检查通过率 | `PassRate` = `Pass / (Pass+Warn+Fail)` | 分母只有**能承载健康结论**的项；`Unsupported/Skipped/Pending/Running` 不在分子也不在分母 |
| 4 | 当前健康状态 | `Health` + `Aperture` | `Aperture = null` ⇒ `NoEvidence`（中性）；覆盖不足（实测 <60%）时也返回 `null`：**证据不够就拒绝给健康档**。否则 `Fail>0 ⇒ Faulted`、`Warn>0 ⇒ NeedsAttention`、否则 `WithinMeasuredScope` |
| 5 | 证据可信程度 | `Confidence` = `Σ qᵢ / Total` | `qᵢ = (0.4 + 0.6·min(1, samples/2)) · freshness`；`freshness = 1`（≤300s）否则 `exp(-(age-300)/600)`；无结论项 `qᵢ=0` |
| 6 | 失败请求数 | `FailedRequests` = `Σ Evidence.Failures` | **请求级**计数，来自执行器记录的每个探测请求 |
| 7 | 独立故障事件数 | `Incidents` = `|{ (areaId, causeKey) }|` | 按 outage 聚合：同一检查项 + 同一错误分类算**一起**；`causeKey = ErrorClass ?? "未分类失败"` |

### 4.1 缺陷一：`resolved = 0` 时 `Aperture = 1`（零证据显示满健康）

原型：`concludedRate = (fails+warns)/resolved`，`resolved = 0` 时 `concludedRate = 0`，
于是 `Aperture = 1 − 0 = 1` —— 一条证据都没有，孔径却全亮。

修法：健康度的分母改成**能承载健康结论的项**，并且**分母为 0 时返回 `null` 而不是 1**：

```csharp
n = Pass + Warn + Fail;
Aperture = n == 0 ? (double?)null
                  : Math.Clamp(1.0 - (Fail + 0.5 * Warn) / n, 0.0, 1.0);
```

`null` 在 `RimOrganismElement` 里是**中性态**：孔径只画一层 0.10 alpha 的灰环（`Neutral` + 内阴影环），
不随任何数值变亮；文案逐字写明"没有证据的时候，孔径显示为中性灰，不会亮"。

### 4.2 缺陷二：全部 Unsupported 时也能得最大亮度

原型把 `Unsupported` 算进 `resolved`（这是对的，它确实是"结论"），但同时让它进了健康度的分母，
于是"十项都测不了" → `fails=0, warns=0, resolved=10` → `Aperture = 1`。

修法：**`Unsupported` 不进健康度的分子，也不进分母**，只进"覆盖不足"：

```csharp
n = Pass + Warn + Fail;                 // Unsupported 不在其中
Aperture = n == 0 ? null : clamp(1 - (Fail + 0.5*Warn) / n);
Coverage = (Pass + Warn + Fail) / Total; // 覆盖不足在覆盖率与结论里表达
```

结果：十项全 Unsupported ⇒ `Aperture = null`（灰）、`Coverage = 0`、结论是"覆盖不足，无法下结论"，
弧色是 `Unsupported` 的藕紫而不是绿色/亮色。

### 4.3 缺陷三：`Incidents` 是 `Evidence.Failures` 求和，不等于故障事件数

原型：`incidents = Σ Evidence.Failures`，于是"3 个目标同时超时"被显示成 3 起独立故障，
而它其实是一条链路的一次中断。

修法：**失败请求数与独立故障事件数分开统计、分开展示**：

```csharp
FailedRequests = Σ area.Failures;                     // 请求级
outages = group areas by (area.Id, cause) where failures > 0;   // outage 级
Incidents = outages.Count;
```

界面：第 6 个读数写"失败请求数 = 5 / 各检查证据里 Failures 的求和，是请求级计数"，
第 7 个写"独立故障事件数 = 2 / 按 outage 聚合：同一检查项 + 同一错误分类算一起"，
展开后逐条列出 `检查项 · 错误分类 · 失败请求 · 样本`。两者永远不会互相冒充。

### 4.4 三种结局，三套文案与视觉

| 结局 | `RunOutcome` | 标题 | 徽章 Tone（结局）/ 仪表 Tone（健康） | 边界句（节选） |
| --- | --- | --- | --- | --- |
| 正常结束 | `Completed` | 已测项未见异常 / 已测项需要关注 / 已测项存在故障 | `Pass` / 健康态 | "「未见异常」只覆盖这次实测的 N 项；未实测的 M 项没有结论。这不等同于网络健康，也不等同于隐私已完整保护。" |
| 用户取消 | `Cancelled` | 检测已取消 | `Cancelled`（灰）/ 灰 | "你取消了这次检测：已完成 N 项的结论保留，其余没有证据。取消不等于通过。" |
| 覆盖不足 | `InsufficientCoverage` | 覆盖不足，无法下结论 | `Warn`（琥珀）/ 琥珀 · 孔径中性 | "只覆盖了 N / 10 项（X%），证据不足以判断任何一侧：既不能说是健康，也不能说是故障。" |

结局徽章用 `RunTone`，健康点/弧色用 `Tone`：**"正常结束" 不能被画成红色**（红徽章 + "正常结束"
是自相矛盾），所以"这次跑完了"与"测出了什么"分成两个颜色来源。

判据：`running ⇒ Running`；`cancelRequested ⇒ Cancelled`；
`measured/total < 0.6`（或没有任何结论）`⇒ InsufficientCoverage`；否则 `Completed`。

**即使全部任务结束，也推不出"网络健康"或"隐私已完整保护"**：边界句由同一个 `InstrumentReading`
生成，未实测项数直接来自 `Total − MeasuredCount`，不是手写的固定句子；
`InstrumentText` 里没有任何一句"当前加速功能正常"式的结论。

---

## 5. 动效：真动画、静止即停、可降级

### 5.1 一个时钟（`MotionPump`）

全部动画由一个 `CompositionTarget.Rendering` 泵驱动：

- 每个动画实现 `IMotionTick.TickFrame(dt)`，返回 `true` 表示还需要下一帧；
- 最后一个动画结束时**取消订阅** `CompositionTarget.Rendering`：`ActiveTickers = 0 && Pumping = false`；
- `--motion-audit` 打印这条不变量的实测值（见 §9）；
- 网络采样由 `ShellViewModel` 自己的计时器驱动，与动效时钟**无关**：最小化只停装饰动画，不停监测。

### 5.2 弧不抢先

`Oklab.Approach` 是**单调逼近**，不是弹簧：

```
上升: v' = v + (target − v)·(1 − e^(−dt/τ))      τ = 0.20 s
下降: v' = target + (v − target)·e^(−dt/τdrop)   τdrop = 0.10 s
```

两种形式对任意 `dt ≥ 0` 都有 `v' ∈ [min(v,target), max(v,target)]`，
所以画出来的弧**永远不会超过真实的已得结论数**（重跑时则只会快速回落到新的真值，不会残留旧的高值）。
孔径（`_health`）、点亮程度（`_lit`）用同一函数；颜色用 OKLab 感知插值，220 ms 到 95%。

### 5.3 逐项反馈与完成反馈

- 每行状态标记 `StateMarkElement` 在状态变化时缩放 0.6→1 + 淡入（180 ms），颜色 OKLab 插值（80 ms 时间常数）；
- `Running` 的标记是 250° 旋转细环，只在执行中旋转；
- 一跑结束触发一次 `Rim.Pulse()`：1.1 s 的环内闪光，闪完即回到静止；
- 按钮全部挂了 `PressPhysics`（弹簧 `k=420, c=26`，按下 0.972 倍，约 130 ms 到 95%），
  由同一个泵积分，松手后自动停止；
- 开关（深色模式）是 `Storyboard`：滑块 160 ms `CubicEase EaseOut` 平移 16px，轨道填充同步淡入；
- 展开/折叠是 `DataTrigger.EnterActions` 里的 `MaxHeight` 0↔180（200 ms / 160 ms），
  行内容 `ClipToBounds`；
- 导航切换：内容列 0.35→1 淡入 + 6px 上移（220 ms）。

### 5.4 降级与静止

| 条件 | 行为 |
| --- | --- |
| `SystemParameters.ClientAreaAnimation == false` | `MotionPump.Enabled == false`：所有控件直接跳到终值（`Settle()`），泵不订阅；系统参数变化时 `SettleAll()` |
| `WindowState == Minimized` | `MotionPump.Suspended = true`：呼吸/闪点/旋转停，值动画也结算；**后台采样继续**（`monitorTicksWhileMinimised` 证明） |
| 窗口不可见 / 控件 `IsVisible == false` | 控件自己返回 `false`，泵随之卸载 |
| 动画全部完成 | 最后一个 ticker 结束后立即卸载 `Rendering` 钩子，静止时零动画开销 |
| 截图/审计 | `MotionPump.SettleAll()` 后再渲染，保证 PNG 是终态而不是某一帧的中间值 |

---

## 6. 首页：仪表（`Section == "overview"`）

1. **左栏（440 DIP）**：等宽 eyebrow `NETWORK STATE` → 26px 结论标题 → 状态徽章 + 副行
   （已得结论 / 实测 / 独立故障）→ **292×292 边缘生命体** → 边界句 → 最近测量时间。
2. **1px 竖缝 + 30px 渗出**（缝色 = 仪表 Tone）。
3. **右栏**：十组检查的仪表列表。每行 = 12px 状态标记 / 组名 / 样本数 / 状态词 / 耗时 / 展开箭头；
   点整行展开证据（摘要 + `样本 · 失败请求 · 耗时 · 测量时间 · 错误分类` + 执行器备注）。
   列表底部是公式行与"独立故障事件数 N"，展开后逐条列出 outage。
4. **七个读数条**（`UniformGrid` 7 列，每列 1px 分隔）：诊断执行进度 / 实际检测覆盖率 /
   有效检查通过率 / 当前健康状态 / 证据可信程度 / 失败请求数 / 独立故障事件数。
   每个读数有自己的标签、数值、脚注与色调；**没有总分、没有综合评分**。
5. **当前路径卡片**（原有语义保留）：系统代理 → 本地核心 → 首跳 → TUN → 出口，
   未采集必须显式写 `Unknown`。
6. **三块辅助信息**：异常计数、最近告警、恢复入口。

数据来源（`ShellViewModel` 只做展示推导，不新增探测）：

- 十组检查：`InstrumentRunner`（`IDiagnosisRunner` 的真实实现）→ 已实现的 `DiagnosisViewModel` 状态机；
- 七个读数：`InstrumentReading.From(...)`，只读 `AreaReading` 的计数与时间；
- 当前路径：`_latestLocal.Observation`、`report.ProxySelection`、`report.Listeners`、`MonitorEngine.Read("upstream")`；
- 异常计数 / 最近告警：路径段与监测通道，`Unknown` 既不算正常也不算故障。

状态到语义色的映射（由 `Tag` / `Tone` 驱动，页面不写颜色）：

| 证据 | 徽章/状态点 | 首页文案示例 |
| --- | --- | --- |
| `Verified` | `Success` | "HTTPS 可达" |
| `Partial` | `Warning` | "本地路径一致"、"在监听" |
| `Fault` | `Danger` | "代理核心未就绪"、"不可达" |
| `Unknown` / 未采集 | `Unknown` | "Unknown"、"TUN 未采集" |
| `Idle`（用户关闭/未部署） | `TextSecondary` | "OFF"、"未部署" |
| `Unsupported` | `Unsupported` | "未支持"（本机无法测量） |
| `Skipped` | `Skipped` | "已跳过"（没有执行） |

---

## 7. 十组检查的真实数据来源（无一处编造）

| 检查组 | 只读来源 | 备注 |
| --- | --- | --- |
| 软件环境 | `EnginePackage.Resolve()` + 系统/运行时/程序集版本 | 白名单与哈希 |
| 系统代理与路由 | `CheckRunner.RunOne("selection")` | 读 HKCU，不写 |
| 客户端与监听 | `CheckRunner.RunOne("listeners")` + `NetworkReader.ReadObservation` | 进程 / 回环监听 / 首跳 |
| 国内外可达性 | `HttpsProbe.SampleAsync` + `LiveChecks.ClaudeStatusAsync` | 真实 GET，仅响应头 |
| IPv4 与 IPv6 | `CheckRunner.RunOne("ipv4"/"ipv6")` | 本进程回环交换 |
| DNS 与 DoH | `CheckRunner.RunOne("dns"/"doh")` | 系统解析器 + 公共 DoH |
| UDP 与 WebRTC | `CheckRunner.RunOne("udp"/"webrtc")` | WebRTC 未采集 ⇒ 不给结论 |
| 上传与下载 | 无执行器 | 固定 `Unsupported`，**不编造吞吐数字** |
| 网络性能 | 本次各探测的实测延迟样本 | 中位数与 >2500ms 计数 |
| 配置完整性与恢复器状态 | `EnginePackage` + `IntentStore.Read()` + `RecoveryConsent.ReadTarget()` | 全部只读 |

`EvidenceState` → `DiagnosisStatus` 的映射是单向且保守的：
`Verified⇒Pass`、`Partial⇒Warn`、`Fault⇒Fail`、`Unknown / NotVerified⇒Unsupported`。
**没有任何一条分支把"没测到"映射成 Pass。**

---

## 8. 控件层（`Themes/Controls.xaml`）

| 样式键 | 用途 | 关键行为 |
| --- | --- | --- |
| `Button.Primary` | 每视图唯一主按钮 | Brand 底 + `OnBrand` 字，38px 高，悬停 `BrandHover`，按下弹簧 |
| `Button.Secondary` / `.Small` | 默认按钮（也是隐式 Button） | `SurfaceRaised` 底 + `BorderStrong` 描边 |
| `Button.Ghost` / `.Small` | 低权重操作 | 透明底，悬停 `SurfaceHover` 且文字转 `TextPrimary` |
| `Switch`（`ToggleButton`） | 深色模式开关 | 36×20 轨道，滑块 160 ms 平移，轨道填充同步淡入 |
| `AreaRow.Toggle`（`ToggleButton`） | 仪表列表的整行命中区 | 悬停 120 ms 淡入，展开态用 `SurfaceSunken` 着色 |
| `Nav.Item`（`RadioButton`） | 侧栏导航 | 选中 = 4px `Brand` 竖条 + `BrandSoft` 底 + Brand 字 |
| `CheckBox.Base` / `Compact` | 复选 | 16px 方框，选中 Brand 底 + `OnBrand` 勾 |
| `Badge`（`ContentControl`） | 证据徽章 | 用 `Tag` 取语义色（含 `Unsupported` / `Skipped`） |
| `StatusDot` / `.Large` | 状态点 | `Tag` 决定 `Fill` |
| `Card` / `Card.Sunken` | 卡片 | `RadiusLg` + 1px `Border` |
| `Divider` / `Divider.Vertical` | 分隔线 | 1px |
| `ProgressBar` | 覆盖度 | 4px，`SurfaceSunken` 轨道 + Brand 指示条 |
| `ScrollBar`（隐式） | 滚动条 | 10px 细条 |
| `DataGrid` + `Table.*` | 表格 | 无网格线，表头 `TextTertiary` |
| `ToolTip` | 提示 | `Shadow.Popup` + `SurfaceRaised` |
| `Focus.Visual` | 焦点环 | 2px `FocusRing`（`Brand` 60%），所有可交互控件都有 |

页面里只写语义：

```xml
<TextBlock Text="N E T W O R K   S T A T E" Style="{StaticResource Text.Track}" />
<TextBlock Text="{Binding Instrument.Headline}" Style="{StaticResource Text.Instrument}" />
<inst:RimOrganismElement Progress="{Binding Instrument.Progress}"
                          Health="{Binding Instrument.Health}"
                          Tone="{Binding Instrument.ToneToken}"
                          Live="{Binding Instrument.IsRunning}"
                          IsDark="{Binding Dark}" />
<Button Content="立即诊断" Style="{StaticResource Button.Primary}" Command="{Binding DiagnoseCommand}" />
```

**隐式 `TextBlock` 不设置 `Foreground`**（否则会覆盖按钮内容前景色）。

---

## 9. 验证开关（仅开发/截图，发行版不传参）

| 参数 | 作用 |
| --- | --- |
| `--capture <png>` | 渲染客户区后退出 |
| `--capture-state idle\|running\|cancelled\|done` | 截图点：不跑 / 跑到一半 / 中途取消 / 跑完 |
| `--capture-set <dir>` | 跑一次真实诊断后，把 8 个页面（浅色）+ 4 个页面（深色）全部出图 |
| `--expand-row N` | 出图前展开第 N 个检查组（1 起），用于固定展示展开后的证据 |
| `--scroll-to Y` | 出图前把内容列滚到 Y（七个读数条在 1280×800 下位于折线以下） |
| `--theme light\|dark` | 启动主题（走运行期 `DynamicResource` 切换） |
| `--size 1280x800` / `--layout 1600x900` | 窗口尺寸 / 离屏宿主布局 |
| `--dpi 150` | 以 150% 光栅化截图 |
| `--demo` | 固定样例、不联网（仪表在这种情况下**不运行**，避免假结论） |
| `--audit <txt>` | 逐分区文字裁切/溢出审计 |
| `--motion` | 即使系统关闭动画也强制播（录制用） |
| `--motion-audit <txt>` | 证明"静止即停"与"最小化不停监测" |
| `--fault-target <url[,url…]>` | **仅验证用**：把可达性组指向故意不可达的真实目标（多个目标共用一个错误分类） |
| `--offline-areas` | **仅验证用**：四个网络组真的不发请求 ⇒ 保持未测量，用来看"覆盖不足"的结局 |
| `--record <dir> [--record-seconds 18] [--record-fps 6]` | 连续导出真实动画帧 |
| `--print-tokens <txt>` / `--verify-tokens <txt>` | 打印/校验 OKLCH 令牌表 |

```powershell
dotnet ProxyDoctor.dll --print-tokens tokens.txt
dotnet ProxyDoctor.dll --verify-tokens verify.txt
dotnet ProxyDoctor.dll --motion-audit motion.txt --motion
dotnet ProxyDoctor.dll --audit audit.txt --size 1280x800
```

`--fault-target` 不会凭空造一个红色状态：它把"国内外可达性"这一组换成一个真实 HTTP GET 的
**故意不可达目标**（`*.invalid`，DNS 必然解析失败），请求真的失败。给三个目标时
`Failures = 3, Samples = 3` 且三者共用同一个错误分类，于是"失败请求数 3 / 独立故障事件数 1"
正好演示了缺陷三的修法。证据表里会写明目标与"验证用目标（故意不可达）"。

`--offline-areas` 同样不是造假：四个网络组**真的不发请求**，它们的结论是 `Unsupported`
（原因写"这次运行没有发起网络请求"），实测覆盖率因此降到 5/10，运行结局是"覆盖不足"，
孔径回到中性。正常运行没有这两个开关。

## 10. 截图与视频

| 文件 | 内容 |
| --- | --- |
| `desktop/docs/screenshots/d-home-light.png` | 浅色首页（真实诊断完成后） |
| `desktop/docs/screenshots/d-home-dark.png` | 深色首页（同一次运行） |
| `desktop/docs/screenshots/d-home-idle-neutral-light.png` | 零证据：孔径中性灰、弧缺失 |
| `desktop/docs/screenshots/d-diagnosis-running-light.png` | 诊断进行中：弧 = 真实已得结论数 |
| `desktop/docs/screenshots/d-diagnosis-cancelled-light.png` | 用户取消：结论保留、孔径中性、灰色 Tone |
| `desktop/docs/screenshots/d-diagnosis-done-fail-unsupported-light.png` | 完成态：1 Fail + 1 Unsupported（`--fault-target`，3 次失败请求聚合成 1 起故障） |
| `desktop/docs/screenshots/d-diagnosis-insufficient-coverage-light.png` | 覆盖不足：5/10 实测，拒绝给健康档 |
| `desktop/docs/screenshots/d-home-seven-readouts-light.png` | 滚到七个独立读数：进度 / 覆盖率 / 通过率 / 健康 / 可信度 / 失败请求 1 / 独立故障 1 |
| `desktop/docs/screenshots/d-diagnosis-done-fail-metrics-light.png` | 同一屏对照：**失败请求 3 / 独立故障 1**（三次真实失败请求聚合成一起 outage） |
| `desktop/docs/screenshots/d-home-expanded-row-light.png` | 展开一个检查组：样本、失败请求、耗时、测量时间与逐目标证据 |
| `desktop/docs/screenshots/d-{checks,monitor,privacy,clients,recovery,events,guide}-light.png` | 其余页面（浅色） |
| `desktop/docs/screenshots/d-{checks,clients,recovery}-dark.png` | 深色下的其余页面 |
| `desktop/docs/demo.mp4` | 10–20 秒操作演示：**由真实动画帧合成**，不是屏幕录制 |

`desktop/docs/screenshots/home-*.png` 是方向 D 之前的首页截图，保留作对比，不再代表当前界面。
`desktop/docs/demo.md` 记录视频的生成方式（帧率、ffmpeg 命令、哪一段是哪一次运行）。

---

## 11. 禁止事项

1. 页面/控件里写死颜色（`#RRGGBB`、`Foreground="Black"`）。唯一例外是结构性 `Transparent`。
2. 页面/控件里写死 `FontFamily` 或 `FontSize`；禁止给中文用衬线字体。
3. 自建第二套调色板；不要在 `Tokens.*.xaml` 里手改一个值而不跑 `--verify-tokens`。
4. 改 `Diagnosis/`、`ProxyDoctor.Core`、恢复授权、Engine manifest / 打包白名单。
5. 删除或重命名 `Themes/*` 已有键；只允许成对新增。
6. 把 `App.*` 别名用在新代码里（只为 `RecoveryConsentWindow` 保留）。
7. 用动画"补"数据：弧长、孔径、计数都必须来自 `InstrumentReading`，不得先画后算。
8. 在状态文案里写"网络健康""隐私已完整保护"——这些结论本系统无法证明，`InstrumentText` 里也没有。

---

## 12. DPI 与尺寸审计

`--audit` 会用 `FormattedText`（同字体、同字号、同行高、同 `PixelsPerDip`）重新测量每个可见
`TextBlock` 所需宽高，与布局实际盒子比较；`textblocks=N issues=0` 表示该分区通过。

| 窗口尺寸 | 客户区 | 首页内容溢出 | 文字问题（8 个分区全部） |
| --- | --- | --- | --- |
| 900×600 | 887×565 | 1094 DIP（需纵向滚动，无裁切） | **issues=0**（139+76+31+27+38+32+26+32 个 TextBlock 全部通过） |
| 1280×800 | 1268×765 | 570 DIP（需纵向滚动，无裁切） | **issues=0** |

`--capture --dpi N` 的 PNG 尺寸必须等于 `ceil(客户区 × N%)`（100%–250% 六档）。

### 12.1 最近一次实测（2026-11-28，方向 D，Release）

`desktop/docs/audit-d.txt` 是完整输出，要点：

| 分区 | 900×600 TextBlock 数 | 1280×800 TextBlock 数 | issues |
| --- | --- | --- | --- |
| overview | 139 | 139 | 0 / 0 |
| checks | 76 | 76 | 0 / 0 |
| monitor | 31 | 31 | 0 / 0 |
| privacy | 27 | 27 | 0 / 0 |
| clients | 38 | 38 | 0 / 0 |
| recovery | 32 | 32 | 0 / 0 |
| events | 26 | 26 | 0 / 0 |
| guide | 32 | 32 | 0 / 0 |

审计同时记录 `motionTickers=0 motionPumpHooked=False`：静止时没有动画在跑。

窄窗口（900 DIP）下仪表右栏的列宽是 `Auto`（带 `MinWidth`）+ 组名 `*` + 省略号，
所以列表只会截断组名，不会横向溢出；七个读数条是 2×4 网格，窄窗口自动换成更高的两行。

### 12.2 已知限制（不在本任务文件范围）

`app.manifest` 没有声明 DPI 感知，进程是系统级 DPI 感知而不是 PerMonitorV2；单显示器下文字仍是原生
渲染，跨屏拖动会由系统位图拉伸。修复需要在 `app.manifest` 增加
`<dpiAware>true/pm</dpiAware>` 与 `<dpiAwareness>PerMonitorV2</dpiAwareness>`（该文件不属于方向 D）。

---

## 13. 合并注意

- 品牌行保留：窗口 `Title="CAB"`、侧栏品牌字 `CAB`、副标题 `Claude 防封 · Claude Anti-Ban`。
- `Themes/Light.xaml` / `Themes/Dark.xaml` 仍是主题包入口，旧的主题切换写法继续有效。
- `Themes/Tokens.*.xaml` 现在是**生成文件**：改色请改 `Themes/Palette.cs` 后重跑 `--print-tokens`
  并重新生成，或至少跑一次 `--verify-tokens` 证明没有漂移。
- 首页已换成方向 D 的仪表；替换时保持 `DynamicResource`、不改令牌键名即可。
