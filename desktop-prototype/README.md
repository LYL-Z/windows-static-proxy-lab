# desktop-prototype — CAB 视觉方向原型

独立 WPF 项目，用来比较四套视觉方向，并给"仪表级生命体"方向做出可运行画面。
**不引用仓库里任何现有项目**（无 `ProjectReference`、无 NuGet 包），所以与 `ProxyDoctor.sln` 无冲突。

完整研究、规则与推荐见 [`../docs/DESIGN-DIRECTION.md`](../docs/DESIGN-DIRECTION.md)。
四方向的渲染图见 [`../docs/directions/`](../docs/directions/)。

## 跑

```powershell
dotnet build -c Release                                 # 0 warning / 0 error
dotnet run -c Release -- --render screenshots           # 10 张离屏 PNG（确定性，可进 CI）
dotnet run -c Release -- --dir D --theme dark --state running   # 真的开窗口
dotnet run -c Release -- --print-tokens                 # OKLCH 令牌表 + hex
```

窗口内：`T` 切主题 / `S` 切首页↔进行中 / `F1`–`F4` 换方向 / `Esc` 退出。
`--topmost` 仅用于自动截图，避免被其它窗口遮挡。

## 目录

| 文件 | 作用 |
|---|---|
| `Design/OkLab.cs` | sRGB ⇄ OKLab/OKLCH；出域时逐步降彩度 |
| `Design/Tokens.cs` | 15 个语义角色 × 浅/深两套 OKLCH 定义 |
| `Design/Palette.cs` | 按方向重设中性族色相（A 暖 / B 无彩 / C·D 墨靛） |
| `Design/Primitives.cs` | `RimOrganism` / `StateMark` / `Seam` / `SoftDisc` / `PointLattice`，全部 `OnRender` 手绘 |
| `Design/Screens.cs` | 四个方向的合成 + 共用页头页脚 |
| `Model/Model.cs` | 与 `IDiagnosisRunner` 对齐的 7 状态 + `HealthModel.FromItems()` 归约 |
| `Model/PrototypeData.cs` | **PROTO 夹具**，不是测量结果；界面每屏都标 `PROTO` |

## 边界（别把它当成能做诊断的东西）

- 没有任何真实探测：`PrototypeData` 是硬写夹具，未接 `IDiagnosisRunner`。
- 没有动画循环：§2.4 的弹簧参数是规格，画面是静态帧。
- 不使用任何图片；四个方向的画面 100% 由代码绘制。
