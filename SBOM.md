# SBOM — CAB release `cab-1.3.0-preview.1-win-x64`

软件物料清单（Software Bill of Materials）。范围是**实际随发布包分发的文件**，不是整个仓库的开发依赖。

| 项目 | 值 |
| --- | --- |
| 发布物 | `dist\cab-1.3.0-preview.1-win-x64.zip` |
| 字节数 | 103,680,124 字节 |
| SHA-256 | `CAF451C077FA6E6FE8A5C8C25D04A48281FFF632915FC61938A4D45EF71ACA14` |
| 包内文件数 | 735（含 `SHA256SUMS.txt`） |
| 生成日期 | 2026-11-28 |
| 构建主机 | Windows 10.0.26300 · .NET SDK 8.0.422 |
| 许可（CAB 原创） | Apache-2.0；Skill 目录为 MIT |

> ZIP 的 SHA-256 在字节级重建时会随压缩时间戳变化。**以 `dist\SHA256SUMS.txt` 与 `SHA256SUMS.txt` 的内容为准**，本文件记录本次实际交付的那一份。

## 1. 直接依赖（随包分发）

| 组件 | 版本 | 许可 | 用途 | 随包位置 |
| --- | --- | --- | --- | --- |
| .NET Runtime — `Microsoft.NETCore.App` | 8.0.28（self-contained） | MIT 为主，运行时包含其自带的第三方声明 | Desktop 与 CLI 运行时 | `app\`、`cli\` 内的 runtime 文件 |
| .NET Desktop Runtime — `Microsoft.WindowsDesktop.App` | 8.0.28（self-contained） | MIT 为主，含其自带的第三方声明 | WPF / Windows Forms | `app\` |
| CommunityToolkit.Mvvm | 8.3.2 | MIT | Desktop 的 MVVM 基类与生成器 | `app\CommunityToolkit.Mvvm.dll` |
| Windows PowerShell | 5.1（宿主提供，不随包分发） | MIT | 脚本宿主 | — |
| `curl.exe` | Windows 内置（宿主提供） | 微软随系统发布 | `cab-doctor.ps1` 的探测传输层 | — |

`ProxyDoctor.Core`（诊断核心）与 `ProxyDoctor.Cli`（命令行）**没有任何 NuGet 依赖**，已用 `dotnet list package --include-transitive` 核实：

```
ProxyDoctor.Core      (none)
ProxyDoctor.Cli       (none)
ProxyDoctor.Desktop   CommunityToolkit.Mvvm 8.3.2
```

CLI 的两种形态分别声明：

| 形态 | runtimeconfig |
| --- | --- |
| `cli\`（self-contained） | `includedFrameworks: Microsoft.NETCore.App 8.0.28` |
| `cli-framework-dependent\` | `framework: Microsoft.NETCore.App 8.0.0`（需宿主已安装 .NET 8 Runtime） |
| `app\`（Desktop） | `includedFrameworks: Microsoft.NETCore.App 8.0.28 + Microsoft.WindowsDesktop.App 8.0.28` |

## 2. 未随包分发的开发依赖

仅供构建与测试，**不进入发布包**：

| 组件 | 版本 | 许可 | 用途 |
| --- | --- | --- | --- |
| Microsoft.NET.Test.Sdk | 17.11.1 | MIT | 单元测试宿主 |
| xunit | 2.9.2 | Apache-2.0 | 单元测试框架 |
| xunit.runner.visualstudio | 2.8.2 | Apache-2.0 | 测试适配器 |
| .NET SDK | 8.0.422 | MIT | 编译与打包 |

## 3. 其他包管理器

| 生态 | 结果 |
| --- | --- |
| NuGet | 仅上表；`ProxyDoctor.Core` 与 `ProxyDoctor.Cli` 为 0 |
| npm | **无**：发布包与仓库均无 `package.json`、无 Node 依赖 |
| pip | **无**：发布包与仓库均无 `requirements.txt`、`pyproject.toml`；Skill 只有 `.ps1` / `.md` / `.json` |
| 其他（cargo / gem / go） | **无** |

## 4. 不随包分发的独立第三方软件

以下软件是**用户环境或外部服务**，CAB 不打包、不重新分发，其许可不受 CAB 的 Apache-2.0 影响：

| 软件 | 许可 | 说明 |
| --- | --- | --- |
| Clash Verge Rev | GPL-3.0 | 独立客户端，未编入 CAB |
| Mihomo（原 Clash Meta） | 见上游仓库 | 独立代理核心，未编入 CAB |
| StarSky | 商业服务 | 供应商软件与订阅，CAB 不授予任何权利 |
| NexIP（静态住宅代理） | 商业服务 | 供应商服务，CAB 不授予任何权利 |

## 5. 许可文件随包情况

| 文件 | 内容 |
| --- | --- |
| `LICENSE` | CAB 原创代码与文档的 Apache-2.0 全文 |
| `NOTICE` | 版权与归属声明 |
| `THIRD-PARTY-NOTICES.md` | 第三方组件、外部软件与商标边界 |
| `skill\windows-proxy-doctor\LICENSE` | Skill 的 MIT 全文 |
| 各 runtime 文件 | .NET 运行时本身的许可与第三方声明由微软发布物携带 |

## 6. 已知缺口（如实记录）

1. **没有生成标准格式 SBOM**：本文件是人工整理的依赖清单，不是 CycloneDX / SPDX 产物，也没有逐文件哈希级的组件图。
2. **传递依赖的权属审计未完成**：self-contained 运行时按微软发布物整体携带，其内部第三方组件的完整许可清单（runtime pack 的 `THIRD-PARTY-NOTICES`）尚未逐条并入本包。
3. **未做供应商/镜像层面的验证**：没有用 `dotnet nuget verify`、签名或锁定文件校验 NuGet 包来源，仅在本地全局包缓存中恢复。
4. **未做 Authenticode 签名**：发布物未签名，SBOM 也不构成签名或信任证明。

## 7. 复现方式

```powershell
cd desktop
dotnet list .\src\ProxyDoctor.Desktop\ProxyDoctor.Desktop.csproj package --include-transitive
dotnet list .\src\ProxyDoctor.Cli\ProxyDoctor.Cli.csproj package --include-transitive
dotnet list .\src\ProxyDoctor.Core\ProxyDoctor.Core.csproj package --include-transitive
Get-Content 'C:\cab-release-build\desktop\ProxyDoctor.deps.json' | Select-String -Pattern 'runtimepack|CommunityToolkit'
pwsh -File .\release\Build-Release.ps1       # 重建发布包
pwsh -File .\release\Test-Release.ps1 -PackageDir <解压目录>   # 复验
```
