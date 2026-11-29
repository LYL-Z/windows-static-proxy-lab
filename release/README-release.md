<div align="center">

# CAB · Claude Anti-Ban

**Windows x64 便携发布包 · 发布等级 Preview**

`cab-1.3.0-preview.1-win-x64` · Windows 10/11 x64 · .NET 8 / WPF · PowerShell 5.1+

</div>

> [!IMPORTANT]
> 本包并非 Claude 官方产品，也未获得 Anthropic 的账户风控模型。**网络诊断不能证明账户不会被封禁。** 本项目提供的是可验证的网络可靠性、隐私与故障恢复诊断能力，不是防封保证。**Preview 等级：未签名，未做真实生产写入，未完成全部供应商接口。**

## 1. 包含内容

| 路径 | 说明 |
| --- | --- |
| `app\` | CAB Desktop（WPF，自包含 win-x64），入口 `app\ProxyDoctor.exe` |
| `cli\` | 命令行诊断工具（自包含 win-x64），入口 `cli\proxy-doctor.exe`，无需安装 .NET |
| `cli-framework-dependent\` | 同一 CLI 的框架依赖版（约 0.5 MB），需已安装 .NET 8 Desktop Runtime |
| `engine\` | 经过审查的恢复引擎：`engine-manifest.json` + 3 个哈希固定脚本 |
| `skill\windows-proxy-doctor\` | CAB Agent Skill（MIT），**作者最推荐的使用入口** |
| `cab-doctor.ps1` | 只读网络/代理诊断脚本（PowerShell 5.1+） |
| `diag-contract.ps1` | `cab-doctor.ps1` 共用的诊断契约，必须与它同目录 |
| `README.md` | 本文件 |
| `LICENSE` / `NOTICE` / `THIRD-PARTY-NOTICES.md` | Apache-2.0 与第三方声明 |
| `SHA256SUMS.txt` | 本包内每个文件的 SHA-256，一行一个 |

三种入口共用同一套故障语义：**Agent Skill（推荐）** → 自然语言分步排查；**Desktop** → 可视化查看与监测；**CLI** → 结构化证据与脚本调用。

## 2. 系统要求

- Windows 10 1809+ 或 Windows 11，x64。
- `app\` 与 `cli\`（自包含）无需预装 .NET。
- `cli-framework-dependent\` 需要 .NET 8 **Desktop** Runtime。
- PowerShell 5.1+ 用于 `cab-doctor.ps1`；建议保留系统自带的 `curl.exe`。
- 以普通用户身份运行；本包不需要管理员权限。

## 3. 解压与校验

1. 完整解压整个 ZIP（不要在压缩包内直接双击 EXE，`engine\` 必须与可执行文件同层）。
2. 校验完整性。PowerShell 逐文件校验：

   ```powershell
   Get-Content .\SHA256SUMS.txt | ForEach-Object {
       $hash, $path = $_ -split '  ', 2
       $actual = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
       if ($actual -ne $hash) { "MISMATCH: $path" }
   }
   ```

   全部一致时不会输出任何内容；出现 `MISMATCH` 说明文件被改动或不完整，请停止使用并重新下载。

> SHA-256 只能证明文件与发布清单一致，**不等于 Authenticode 代码签名**。本 Preview 包未签名，Windows SmartScreen 可能提示未知发布者。

## 4. 快速开始

### 4.1 桌面应用

双击 `app\ProxyDoctor.exe`。默认以普通用户身份运行，先做只读检查：网络概览、客户端进程与监听、故障分类与建议。**不会修改系统代理设置。**

### 4.2 命令行

```powershell
cd <解压目录>
.\cli\proxy-doctor.exe --engine-check   # 校验 engine\ 与清单，不启动任何脚本
.\cli\proxy-doctor.exe --demo           # 演示数据诊断，不读取本机状态、不联网
.\cli\proxy-doctor.exe                  # 本机实时只读诊断（JSON）
```

`--engine-check` 输出 `ok`、`engineRoot`、`scriptPath`、`requiredEngineVersion`、`allowRepositorySearch` 以及每个引擎文件的实际 SHA-256。发布版 `allowRepositorySearch` 恒为 `false`：只认可执行文件旁边的 `engine\`，不会向上级目录猜测源码目录。

`--demo` 使用内置演示数据，不接触本机网络，适合首次确认程序能正常运行。

### 4.3 Agent Skill（推荐）

把 `skill\windows-proxy-doctor` 整个文件夹复制到 Agent 项目的 `.agents/skills\`（或其他兼容 Agent 目录），确认该目录直接包含 `SKILL.md` 与 `scripts\`，重新加载会话后直接用自然语言说明问题，例如：

> 用 Windows Proxy Doctor 检查我的网络，先只读检查，告诉我故障在哪里以及下一步该怎么做。

Skill 会先发现环境、再确认、最后操作；不默认提权，不在对话中索取代理密码或付款资料。

### 4.4 只读诊断脚本

```powershell
.\cab-doctor.ps1                 # 默认不访问外网，只读本机代理设置与本地监听
.\cab-doctor.ps1 -AllowExternal  # 显式授权后才访问默认外部目标
.\cab-doctor.ps1 -Json           # 结构化输出
```

退出码：`0` 全部实测通过，`2` 部分未验证，`3` 不可用。默认模式下外部探测显示为 `SKIPPED_NO_CONSENT`，不会静默发出请求。

## 5. 恢复引擎与篡改拒绝

`engine\` 是可审计的固定白名单，包内共三份（包根 `engine\` 为规范副本，`app\engine\`、`cli\engine\`、`cli-framework-dependent\engine\` 为程序实际加载的逐字节副本）：

```
engine\engine-manifest.json                 schemaVersion / engineVersion / 文件哈希
engine\proxy_v4\rollback-v4.ps1             回滚脚本
engine\proxy_v4\lib\V4.ps1                  事务库
engine\scripts\Invoke-IsolatedRecovery.ps1  隔离恢复包装层
```

信任需要**两处独立校验同时通过**：清单中记录的 SHA-256，以及编译进程序的已审查哈希。缺文件、哈希不符、引擎版本不兼容都是**拒绝**，不会静默降级：

```powershell
Remove-Item .\cli\engine\proxy_v4\lib\V4.ps1     # 删除一个引擎文件
.\cli\proxy-doctor.exe --engine-check; $LASTEXITCODE   # -> 拒绝，退出码 2
```

隔离恢复（不写生产系统代理）：

```powershell
.\cli\proxy-doctor.exe --isolated-recovery
```

该命令在临时根下运行固定 `V4_TEST_MODE` 夹具，只在 `CompleteSuccess` 为真时退出 `0`，否则退出 `2`。它**不会**修改你正在使用的系统代理。

## 6. 已知限制（Preview）

- **真实生产写入未实现**：`--isolated-recovery` 只在临时根下运行测试夹具；面向真实系统代理的自动修复尚未实现、未验收。
- **未签名**：无 Authenticode 签名、无 MSI 安装包，SmartScreen 可能告警。
- **供应商接口缺失**：StarSky 与 Clash Verge Rev 没有可用于自动重连的公开接口，相关恢复仍需人工步骤。
- **未覆盖**：整机断网开关、浏览器 Flash/Cookie 清理、WebRTC 真实应用路径、DNS/IPv6 全路径验证均未取得生产验收。
- **证据范围有限**：仅覆盖已测路径，不能证明真实 IP 在所有协议与异常场景下不被暴露，也不能证明账户不会被封禁。
- 覆盖率留痕与证据矩阵以仓库文档为准，见本包 `NOTICE` 中的项目地址。

## 7. 许可证

- CAB 原创软件与文档：**Apache License 2.0**（见 `LICENSE`）。
- CAB Agent Skill（`skill\windows-proxy-doctor\`）：**MIT**（见该目录下的 `LICENSE`）。
- 第三方组件：见 `THIRD-PARTY-NOTICES.md`（Desktop 使用 CommunityToolkit.Mvvm 8.3.2，MIT）。
- 商标、截图与外部资料不因根许可证自动获得重新授权。

CAB 与 Claude、Anthropic 或其他厂商没有官方隶属或背书关系。Claude 服务状态与账户问题请以[官方服务状态](https://status.claude.com/)和[官方支持](https://support.claude.com/)为准。
