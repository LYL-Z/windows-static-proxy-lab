# CAB 桌面端设计系统

> **状态：稳定地基。**
> 主题字典（`Themes/Primitives.xaml`、`Themes/Tokens.Light.xaml`、`Themes/Tokens.Dark.xaml`、
> `Themes/Controls.xaml` 及两个主题包 `Themes/Light.xaml` / `Themes/Dark.xaml`）是对外契约，
> 键名与键的类型不再随意改动；**首页布局属于可替换的上层**，后续视觉方向若更换首页，
> 只改 `MainWindow.xaml`，不改令牌文件。换主题只改 `Tokens.*.xaml` 的颜色值。

---

## 1. 文件与加载方式

| 文件 | 内容 | 谁依赖它 |
| --- | --- | --- |
| `Themes/Primitives.xaml` | 字体族、字号、行高、字重、间距、圆角、描边、动效（与主题无关） | 所有页面、控件 |
| `Themes/Tokens.Light.xaml` | 浅色**颜色**令牌（Brush / Color / 阴影） | 所有页面、控件 |
| `Themes/Tokens.Dark.xaml` | 深色**颜色**令牌，键名与浅色完全一致 | 所有页面、控件 |
| `Themes/Controls.xaml` | 按钮/输入/标签/徽章/表格/进度/滚动条/焦点等共享模板（颜色全部走 `DynamicResource`） | 所有页面 |
| `Themes/Light.xaml` | 主题包 = Primitives + Tokens.Light + Controls | `App.xaml`、主题切换 |
| `Themes/Dark.xaml` | 主题包 = Primitives + Tokens.Dark + Controls | 主题切换 |

`App.xaml` 只合并一个主题包：

```xml
<ResourceDictionary.MergedDictionaries>
  <ResourceDictionary Source="Themes/Light.xaml" />
</ResourceDictionary.MergedDictionaries>
```

切换主题 = 换掉这一个字典（`MainWindow.ApplyTheme`，`ShellViewModel.Dark` 驱动）：

```csharp
merged.Clear();
merged.Add(new ResourceDictionary { Source = new Uri(dark ? "Themes/Dark.xaml" : "Themes/Light.xaml", UriKind.Relative) });
```

页面、控件、`RecoveryConsentWindow`、`Diagnosis/DiagnosisWindow` 全部用 `DynamicResource` 取色取字体，
所以一次替换即可让所有打开中的窗口一起换肤。`--theme dark` 截图走的是同一条运行期切换路径。

---

## 2. 令牌

### 2.1 颜色（浅色 / 深色）

| 键 | 浅色 | 深色 | 用途 |
| --- | --- | --- | --- |
| `Surface` | `#FBF9F6` | `#17161A` | 窗口与内容区底色 |
| `SurfaceRaised` | `#FFFFFF` | `#1F1E23` | 卡片、输入框、弹层 |
| `SurfaceSunken` | `#F3F0EC` | `#121114` | 侧栏、进度条底、表头 |
| `SurfaceHover` | `#F4F1EC` | `#26252B` | 悬停叠层（由动效控制透明度） |
| `Border` | `#E4DED6` | `#2C2A31` | 1px 分隔线、卡片描边 |
| `BorderStrong` | `#CFC7BC` | `#3A3740` | 输入框、次按钮描边 |
| `TextPrimary` | `#1F1D1A` | `#F2EFEA` | 标题与正文 |
| `TextSecondary` | `#6B6459` | `#A8A2B3` | 说明、标签 |
| `TextTertiary` | `#9A9287` | `#6E6878` | 表头、时间戳、弱提示 |
| `Brand` | `#B4553A` | `#D97757` | 品牌陶土色；同一色相，深浅两档 |
| `BrandHover` | `#C2654A` | `#E5886A` | 品牌色悬停 |
| `BrandPressed` | `#9C4831` | `#C5664A` | 品牌色按下 |
| `OnBrand` | `#FFFCF9` | `#1B1512` | 品牌色上的文字（深色主题反转） |
| `BrandSoft` | `#F8E9E2` | `#2A201C` | 选中底色、品牌浅底 |
| `Success` / `SuccessSoft` | `#2F7D5B` / `#E7F1EC` | `#4FB286` / `#1E2B25` | 已确认通过 |
| `Warning` / `WarningSoft` | `#B4820F` / `#F7EFDC` | `#E0A33A` / `#2E2820` | 部分证据 / 需人工确认 |
| `Danger` / `DangerSoft` | `#B33A3A` / `#F8E7E7` | `#E0645F` / `#2F2122` | 已确认故障 |
| `Info` / `InfoSoft` | `#3B6EA5` / `#E7EEF6` | `#6FA8DC` / `#1E2833` | 中性信息（并非成功） |
| `Unknown` / `UnknownSoft` | `#8A8478` / `#EEECE8` | `#7A7486` / `#242329` | **未采集 / 无法判断** |
| `FocusRing` | `#99B4553A` | `#99D97757` | 焦点环，= Brand 60% alpha |
| `ScrollThumb` / `ScrollThumbHover` | `#D9D2C8` / `#C2B9AC` | `#3B3842` / `#4A4653` | 细滚动条 |

语义色与品牌色**分离**：品牌色只表达"品牌/主操作"，`Success/Warning/Danger` 只表达证据，
`Unknown` 专门表示"没有采集到"，绝不用绿色表示"未知"。

阴影仅两级（`Shadow.Low`、`Shadow.Popup`，深色主题加深，`x:Shared="False"`）：

| 键 | 浅色 | 深色 |
| --- | --- | --- |
| `Shadow.Low` | Blur 10 / Depth 1 / 10% | Blur 12 / Depth 1 / 34% |
| `Shadow.Popup` | Blur 26 / Depth 5 / 16% | Blur 30 / Depth 6 / 46% |

### 2.2 字体

| 键 | 值 | 说明 |
| --- | --- | --- |
| `FontUi` | `Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI` | 英文 Segoe，中文由 Microsoft YaHei UI 承接 |
| `FontMono` | `Cascadia Mono, Consolas` | 数字、时间戳、证据行 |

**禁止**给中文使用 Georgia 或其它衬线字体；**禁止**任何页面/控件自己写 `FontFamily`。
字重只有 `Weight.Regular`(400)、`Weight.SemiBold`(600)、`Weight.Bold`(700，仅大标题)。

### 2.3 字号与行高

| 键 | 字号 | 行高 | 键 |
| --- | --- | --- | --- |
| `Font.Size.Caption` | 11 | 16 | `Line.Caption` |
| `Font.Size.Small` | 12 | 18 | `Line.Small` |
| `Font.Size.Label` | 13 | 20 | `Line.Label` |
| `Font.Size.Body` | 14 | 21 | `Line.Body` |
| `Font.Size.Title` | 16 | 23 | `Line.Title` |
| `Font.Size.Section` | 20 | 28 | `Line.Section` |
| `Font.Size.Display` | 26 | 36 | `Line.Display` |
| `Font.Size.Hero` | 34 | 48 | `Line.Hero` |

行高按 1.4–1.6 倍推导（11×1.45、14×1.5、34×1.41 等）。文字样式在 `Controls.xaml` 中固定：
`Text.Hero`、`Text.Display`、`Text.Section`、`Text.Title`、`Text.Body`、`Text.BodyStrong`、
`Text.Secondary`、`Text.Caption`、`Text.Eyebrow`、`Text.TableHeader`、`Text.Mono`、`Text.Code`。
页面**不允许**直接写 `FontSize="14"`，也不允许自己拼行高。

### 2.4 间距、形状、动效

| 组 | 键 | 值 |
| --- | --- | --- |
| 间距（`Thickness`） | `Space.Xs/Sm/Md/Lg/Xl/Xxl/Xxxl` | 4 / 8 / 12 / 16 / 24 / 32 / 48 |
| 圆角（`CornerRadius`） | `RadiusSm/RadiusMd/RadiusLg/RadiusXl` | 4 / 8 / 12 / 16 |
| 描边 | `Border.Thickness` | 1 |
| 动效（秒，`double`） | `Motion.MicroSeconds` / `Motion.PageSeconds` | 0.14 / 0.22 |
| 布局 | `Layout.SidebarWidth` / `Layout.ContentMaxWidth` | 196 / 1120 |

动效统一用 `CubicEase EasingMode=EaseOut`。悬停由 `Motion` 行为把按钮模板里的 `PART_Hover`
透明度在 140ms 内过渡；页面/分区切换是 220ms 淡入 + 6px 上移。当
`SystemParameters.ClientAreaAnimation == false` 时两者都变成瞬时（`Motion.Enabled` 在窗口里同步系统偏好）。

---

## 3. 契约：其他窗口依赖的键（不可改名、不可改类型）

`Diagnosis/README.md` 第 4 节定义了 `DiagnosisWindow` 与本主题字典之间的契约，本实现逐项满足：

| 键 | 必须是 |
| --- | --- |
| `Surface`、`SurfaceRaised`、`Border`、`TextPrimary`、`TextSecondary`、`TextTertiary`、`Brand`、`Success`、`Warning`、`Danger`、`Unknown` | `Brush` |
| `FontUi`、`FontMono` | `FontFamily` |
| `RadiusMd` | **`CornerRadius`**（不能是 `double`） |

`DynamicResource` 不做类型转换，所以类型错了不会报错，只会静默失效——改动这些键前先跑一次
`DiagnosisWindow` 的预览构造。新增令牌只能"加"：`Themes/Tokens.Light.xaml` 与
`Themes/Tokens.Dark.xaml` 必须成对出现同名同类型的键。

兼容别名：`App.Background/Sidebar/Card/Ink/Muted/Line/Accent/OnAccent/AccentSoft/Ok/Warn/Bad`
仍指向新令牌，只服务尚未改写的 `RecoveryConsentWindow.xaml`；新代码不得使用 `App.*`。

---

## 4. 控件层（`Themes/Controls.xaml`）

| 样式键 | 用途 | 关键行为 |
| --- | --- | --- |
| `Button.Primary` | 每个视图唯一的主按钮 | Brand 底 + `OnBrand` 字，38px 高，悬停 `BrandHover` |
| `Button.Secondary` / `Button.Secondary.Small` | 默认按钮（也是隐式 Button） | `SurfaceRaised` 底 + `BorderStrong` 描边 |
| `Button.Ghost` / `Button.Ghost.Small` | 低权重操作 | 透明底，悬停 `SurfaceHover` 且文字转 `TextPrimary` |
| `Nav.Item`（`RadioButton`） | 侧栏导航 | 选中 = 4px `Brand` 竖条 + `BrandSoft` 底 + Brand 字 |
| `CheckBox.Base` / `CheckBox.Compact` | 开关/复选 | 16px 方框，选中 Brand 底 + `OnBrand` 勾 |
| `Radio.Base` | 单选 | 圆圈 + Brand 圆点 |
| `TextBox.Base`、`PasswordBox` | 输入 | `SurfaceRaised` 底，聚焦时 Brand 描边 + 2px 焦点环 |
| `Badge`（`ContentControl`） | 证据徽章 | 用 `Tag` 取语义色：Verified/Partial/Fault/Unknown/NotVerified/Idle |
| `StatusDot` / `StatusDot.Large`（`Ellipse`） | 状态点 | 同上，`Tag` 决定 `Fill` |
| `Card` / `Card.Sunken` | 卡片 | `RadiusLg` + 1px `Border` |
| `Divider` / `Divider.Vertical` | 分隔线 | 1px `Border` |
| `ProgressBar` | 进度/覆盖度 | 4px 高，`SurfaceSunken` 轨道 + Brand 指示条 |
| `ScrollBar`（隐式） | 滚动条 | 10px 细条，`ScrollThumb` 悬停加深 |
| `DataGrid` + `Table.*` | 表格 | 无网格线、表头 `TextTertiary`、行分隔 1px |
| `ToolTip` | 提示 | `Shadow.Popup` + `SurfaceRaised` |
| `Focus.Visual` | 焦点环 | 2px `FocusRing`，所有可交互控件通过 `FocusVisualStyle` 或内嵌环获得 |

用法示例（页面里只写语义，不写颜色）：

```xml
<TextBlock Text="当前路径" Style="{StaticResource Text.Title}" />
<ContentControl Style="{StaticResource Badge}" Tag="{Binding HomeTone}" Content="{Binding HomeBadge}" />
<Button Content="立即诊断" Style="{StaticResource Button.Primary}" Command="{Binding DiagnoseCommand}" />
<Border Style="{StaticResource Card}" Padding="{DynamicResource Space.Lg}"> … </Border>
```

**隐式 `TextBlock` 不设置 `Foreground`**（否则会覆盖按钮内容的前景色，旧版 D6 就是这个坑）。
文字颜色来自 `Window.Foreground` 继承或显式 `Text.*` 样式。

---

## 5. 首页：网络控制中心

结构（`MainWindow.xaml`，`Section == "overview"`），刻意避开"大卡片网格"：

1. **健康结论**：34px/700 大字 + 12px 状态点 + 证据徽章 + `最近检测 hh:mm:ss · N 秒前 · 只读`。
2. **当前路径表**（唯一的大卡片，5 行）：系统代理 → 本地核心 → 首跳 → TUN → 出口。
   每行 = 路径段 / 状态徽章 / 一行证据；**未采集的段必须显式写 `Unknown`**（TUN 这一版不读取）。
3. **证据覆盖**：4px 进度条 + `n/5 条路径有证据`（`Unknown` 不计入"有证据"）。
4. **三块辅助信息**（`WrapPanel`，窄窗口自动换行）：异常计数、最近告警一条、恢复入口。

状态到语义色的映射（全部由 `Tag` 驱动，页面不写颜色）：

| 证据 | 徽章/状态点 | 首页文案示例 |
| --- | --- | --- |
| `Verified` | `Success` | "HTTPS 可达" |
| `Partial` | `Warning` | "本地路径一致"、"在监听" |
| `Fault` | `Danger` | "代理核心未就绪"、"不可达" |
| `Unknown` / 未采集 | `Unknown` | "Unknown"、"TUN 未采集" |
| `Idle`（用户关闭/未部署） | `TextSecondary` | "OFF"、"未部署" |

数据来源（`ShellViewModel` 只做展示推导，不新增探测）：

- 健康结论：`Status`（`FaultClass`）+ `Advice` + `Sampled` + `Busy` + `Demo`；
- 路径：`_latestLocal.Observation`、`report.ProxySelection`、`report.Listeners`、`MonitorEngine.Read("upstream")`；
- 异常计数 = 状态为 `Fault` 的路径段 + 未过期且 `DisplayState == Fault` 的监测通道；
- 最近告警 = `MonitorEngine.Events` 的最后一条；
- 恢复入口 = 现有 `PreviewRecoveryCommand`（预览），不触发任何写入。

---

## 6. 禁止事项

1. 页面/控件里写死颜色（`#RRGGBB`、`Foreground="Black"` 等）。唯一例外是结构性 `Transparent`
   （透明命中区），它不携带主题语义。
2. 页面/控件里写死 `FontFamily` 或 `FontSize`；禁止给中文用 Georgia / 宋体 / 衬线字体。
3. 自建第二套调色板或第二套圆角/阴影；不要绕过 `Tokens.*.xaml` 加"临时颜色"。
4. 改 `Diagnosis/`、`ProxyDoctor.Core`、恢复授权、Engine manifest / 打包白名单。
5. 删除或重命名 `Themes/*` 中已有的键；只允许成对新增。
6. 在代码里 `FindResource` 取颜色做 UI（除离线布局宿主的底色外，本项目没有这种用法）。
7. 把 `App.*` 别名用在新代码里（它只为 `RecoveryConsentWindow` 保留）。
8. 改系统代理、改 DPI 设置或显示缩放设置来"测试高 DPI"。

---

## 7. DPI 与窗口尺寸检查

### 7.1 检查方式

WPF 以 DIP 布局，几何与 DPI 无关；真正的风险是**文字被固定高度裁掉**和**换算后像素被切掉**。
因此检查分三层，全部由程序自动完成（`MainWindow.xaml.cs` 的 `--audit` 模式）：

1. **文字裁切审计**：遍历当前可见分区的每个 `TextBlock`，用 `FormattedText`（同字体、同字号、
   同 `LineHeight`、同 `PixelsPerDip`）重新测量所需宽高，与布局实际给出的盒子比较。
   - 只有确实被宽度约束（`naturalWidth > 可用宽度`）时才判断换行高度，避免把水平 `StackPanel`
     里的无限宽度误判为裁切；
   - `TextTrimming != None` 视为有意省略，不算缺陷；
   - 另外检查元素右边界是否越过客户区（无水平滚动，越界即被切）。
2. **内容溢出**：记录 `ScrollViewer.ViewportHeight` 与内容高度之差。首页在 1280×800 目标为 0；
   允许纵向滚动的长列表（检查页）只要求"不裁切"，不要求一屏放下。
3. **像素截断**：`--capture --dpi N` 用 `RenderTargetBitmap` 以 N% 光栅化，
   校验 PNG 尺寸 == `ceil(客户区 DIP × N%)`，任何缺口都说明有元素在换算时被切。

**1600×900 的特殊处理**：本机是 3840×2400 物理 / 250% 缩放（= 1536×960 DIP），
带边框窗口被 Windows 限制在约 1551 DIP，物理上放不下 1600 宽的窗口。`--layout 1600x900`
把整棵视觉树放进**同尺寸的离屏宿主**重新布局（样式、模板、绑定全部照常执行），
审计与截图都对这棵真实的树进行，而不是靠缩放图片。

### 7.2 结果（2026-11-28，Windows 11 26300，本机缩放 250%）

`textblocks=N issues=0` 表示该分区所有可见文字都通过上面的测量。

| 窗口尺寸 | 客户区 | 首页内容溢出 | 文字问题 | 其余分区 |
| --- | --- | --- | --- | --- |
| 900×600 | 887×565 | 423 DIP（需纵向滚动，无裁切） | **0** | 检查/监测/客户端为长列表，纵向滚动；其余 0 溢出、0 问题 |
| 1280×800 | 1267×765 | **0** | **0** | 检查 967、监测 76（纵向滚动）；其余 0 溢出、0 问题 |
| 1600×900 | 1600×900（离屏） | **0** | **0** | 检查 832（纵向滚动）；内容列封顶 1120 并居中；其余 0 问题 |

DPI 光栅化（同一布局，`--dpi` 分别 100/125/150/175/200/250）：

| 缩放 | PNG 尺寸（1280×800 窗口） | 期望 = ceil(客户区×缩放) | 文字审计 |
| --- | --- | --- | --- |
| 100% | 1268×765 | 1268×765 | 0 issues |
| 125% | 1584×956 | 1584×956 | 0 issues |
| 150% | 1901×1148 | 1901×1148 | 0 issues |
| 175% | 2218×1339 | 2218×1339 | 0 issues |
| 200% | 2535×1530 | 2535×1530 | 0 issues |
| 250% | 3168×1912 | 3168×1912 | 0 issues |

本机原生就是 250%（`pixelsPerDip = 2.5`），审计中的 `FormattedText` 用的也是 2.5，
所以行高/裁切测量是在真实高 DPI 下做的，不是 96 DPI 的推算。

### 7.3 已知限制（不在本次可改文件范围）

审计记录 `dpiAwareness=system-aware`：进程是**系统级 DPI 感知**，不是 PerMonitorV2。
单显示器下文字仍是原生 250% 渲染（不糊）；把窗口拖到另一块不同缩放的显示器时会由系统位图拉伸，
并出现"移动后模糊/尺寸跳动"。原因是 `app.manifest` 没有声明 DPI 感知，`csproj` 里的
`ApplicationHighDpiMode` 是 WinForms 专用属性、对 WPF 启动无效。
`app.manifest` 与 `csproj` 不在本任务的文件范围内，需要别的代理补一次（一行 XML，加在 `app.manifest`）：

```xml
<application xmlns="urn:schemas-microsoft-com:asm.v3">
  <windowsSettings>
    <dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true/pm</dpiAware>
    <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
  </windowsSettings>
</application>
```

改完后重新跑一次 §7.2 的矩阵即可（布局是 DIP，预期数值不变）。

### 7.4 DPI 检查清单（每次改布局后跑一遍）

- [ ] 文字容器没有写死高度；需要限制时同时设置 `TextTrimming`，并在审计里不被记为缺陷。
- [ ] 每个 `TextBlock` 都用了 `Text.*` 样式或显式 `LineHeight`（来自 `Line.*` 令牌）。
- [ ] 长中文段落 `TextWrapping="Wrap"`，表格列有 `*` 宽度而不是固定像素。
- [ ] 窗口 `MinWidth`/`MinHeight` 不小于设计下限（900×600）。
- [ ] 900×600、1280×800、1600×900 三个尺寸 `--audit` 全部 `issues=0`。
- [ ] 100%–250% 六档 `--capture` 的 PNG 尺寸等于 `ceil(客户区×缩放)`。
- [ ] 焦点环在键盘 Tab 下可见（2px Brand 60%），没有被裁在圆角外。
- [ ] 深色与浅色各看一遍首页与检查页，徽章/状态点在两套令牌下都可读。
- [ ] 若改动了 `app.manifest`：`dpiAwareness=per-monitor-aware`，并做一次跨屏拖动检查。

---

## 8. 验证开关（仅开发/截图用，发行版不传参）

| 参数 | 作用 |
| --- | --- |
| `--capture <png>` | 渲染客户区后退出；配合下面参数出图 |
| `--theme light\|dark` | 启动主题；走的是运行期 `DynamicResource` 切换路径 |
| `--size 1280x800` | 窗口客户区目标尺寸（受显示器最大尺寸限制） |
| `--layout 1600x900` | 离屏宿主按此尺寸布局，用于超过物理屏幕的尺寸检查 |
| `--dpi 150` | 以 150% 光栅化截图（不改系统设置） |
| `--demo` | 固定样例、不联网，用于可重复的布局审计 |
| `--audit <txt>` | 依次审计 8 个分区并写出文本报告后退出 |

示例：

```powershell
dotnet ProxyDoctor.dll --audit audit.txt --size 1280x800
dotnet ProxyDoctor.dll --capture home-dark.png --theme dark --size 1280x800
dotnet ProxyDoctor.dll --capture home-1600.png --layout 1600x900
```

---

## 9. 截图

| 文件 | 内容 |
| --- | --- |
| `desktop/docs/screenshots/home-light.png` | 浅色首页，1280×800 窗口（客户区 1268×765） |
| `desktop/docs/screenshots/home-dark.png` | 深色首页，同一尺寸 |
| `desktop/docs/screenshots/home-900x600.png` | 最小尺寸，纵向滚动，无裁切 |
| `desktop/docs/screenshots/home-1600x900.png` | 1600×900 离屏布局，内容列 1120 居中 |

图片由程序自身 `--capture` 生成，只含客户区，不含窗口边框。根 `Grid` 带 `Surface` 底色，
所以 PNG 没有透明区域（透明区域在深色主题下会被看图器合成成白色，曾导致一次误判）。

---

## 10. 合并注意

- 品牌行保留：窗口 `Title="CAB"`、侧栏品牌字 `CAB`、副标题 `Claude 防封 · Claude Anti-Ban`。
- `Themes/Light.xaml` / `Themes/Dark.xaml` 这两个**旧文件名仍是入口**（主题包），
  旧的主题切换写法（`merged.Clear(); merged.Add(Themes/Dark.xaml)`）继续有效。
- `App.xaml` 现在只合并一个主题包，隐式样式全部搬进 `Themes/Controls.xaml`；
  若合并时保留旧 `App.xaml`，按钮会退回旧的全品牌色样式，首页观感会变，必须用本分支的 `App.xaml`。
- `MainWindow.xaml.cs` 里的 `Motion` / `Nav` / 审计参数是首页所需的最小代码；`ApplyTheme` 只换主题包。
- 首页布局可能被后续视觉方向整体替换：替换时保持 `DynamicResource`、不改令牌键名即可。
