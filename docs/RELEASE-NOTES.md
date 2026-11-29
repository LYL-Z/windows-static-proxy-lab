# CAB 发行说明 — `cab-1.3.0-preview.1-win-x64`

| 项目 | 值 |
| --- | --- |
| 版本 | `1.3.0-preview.1` |
| 发布日期 | 2026-11-28 |
| **发布等级** | **Preview** |
| 平台 | Windows 10 1809+ / Windows 11，x64 |
| 交付形态 | 便携 ZIP（无需 MSI、无需管理员权限） |
| 构建 | .NET SDK 8.0.422 · Windows 10.0.26300 · Release |
| 包内文件 | 735（含 `SHA256SUMS.txt`） |
| ZIP 字节数 | 103,680,124（98.88 MB） |
| ZIP SHA-256 | `CAF451C077FA6E6FE8A5C8C25D04A48281FFF632915FC61938A4D45EF71ACA14` |

这是 CAB 第一个「下载 → 解压 → 双击可用」的构建。上一阶段只做到「CI 绿 + 源码可构建」，本次补齐了可下载的发行物、发行物安全审查、独立目录安装验收与篡改拒绝复验。

## 1. 包内容

| 路径 | 字节数 | 内容 |
| --- | --- | --- |
| `app\` | 167,933,282（160.15 MB） | Desktop（WPF）自包含 win-x64，入口 `app\ProxyDoctor.exe` |
| `cli\` | 74,178,352（70.74 MB） | CLI 自包含 win-x64，入口 `cli\proxy-doctor.exe`，无需 .NET |
| `cli-framework-dependent\` | 447,378（0.43 MB） | 同一 CLI 的框架依赖版，需已安装 .NET 8 Desktop Runtime |
| `engine\` | 122,060（0.12 MB） | `engine-manifest.json` + 3 个哈希固定脚本（规范副本） |
| `skill\windows-proxy-doctor\` | 244,016（0.23 MB） | Agent Skill（MIT），推荐入口 |
| `cab-doctor.ps1` / `diag-contract.ps1` | 24,941 / 14,517 | 只读诊断脚本与共用契约（必须同目录） |
| `README.md` / `LICENSE` / `NOTICE` / `THIRD-PARTY-NOTICES.md` | 7,289 / 10,353 / 809 / 3,848 | 用户说明与许可 |
| `SHA256SUMS.txt` | 77,181 | 包内每个文件的 SHA-256 |

精确字节数在生成时以 `release\Build-Release.ps1` 的输出与 `dist\SHA256SUMS.txt` 为准。

### 1.1 CLI 两种形态的取舍（如实记录）

两种都构建成功，都随包提供：

| 形态 | 构建命令 | 体积 | 结论 |
| --- | --- | --- | --- |
| framework-dependent | `dotnet publish -c Release -r win-x64 --self-contained false` | **0.43 MB** | 体积小，但要求宿主已装 .NET 8 Desktop Runtime；已实测 `--engine-check`、`--demo` 均正常 |
| self-contained | `dotnet publish -c Release -r win-x64 --self-contained true` | **70.74 MB** | 未安装 .NET 的机器直接可用；作为 `cli\` 默认交付形态 |

选择 self-contained 作为默认 CLI：用户拿到 ZIP 就该能跑，而不该先判断自己装没装运行时。代价是 70.74 MB 的重复运行时。框架依赖版体积只有 0.43 MB，因此保留在 `cli-framework-dependent\` 供已装运行时的用户使用，两者互不影响。

Desktop 只提供 self-contained：WPF 依赖 `Microsoft.WindowsDesktop.App`，框架依赖形态会让绝大多数用户卡在「缺运行时」这一步。

打包期间发现并修正的一个问题：`tar -a -f x.zip` 只打包不压缩，会把 231.80 MB 的载荷原样写成 232 MB 的下载包；已改为显式 `--options zip:compression=deflate`，压缩后 98.88 MB。

## 2. 独立安装验收（真实执行）

验收目录在**仓库外**，与源码树无关：

```powershell
tar -x -f D:\claude防封\cab-release\dist\cab-1.3.0-preview.1-win-x64.zip -C D:\cab-release-test
pwsh -File D:\claude防封\cab-release\release\Test-Release.ps1 `
    -PackageDir D:\cab-release-test\cab-1.3.0-preview.1-win-x64
```

结果：**24/24 项检查通过，退出码 0。** 关键输出（原文摘录）：

```text
1. package SHA256SUMS.txt verification
  [PASS] all packaged files match SHA256SUMS.txt -> 734 files checked, 0 mismatched

3. cli\proxy-doctor.exe --engine-check
  "ok": true,
  "detail": "Engine v4.0 validated from D:\cab-release-test\cab-1.3.0-preview.1-win-x64\cli\engine with 3 manifest-verified files.",
  "engineRoot": "D:\cab-release-test\cab-1.3.0-preview.1-win-x64\cli\engine",
  "allowRepositorySearch": false,
  [PASS] engineRoot points inside the unpacked folder
  [PASS] allowRepositorySearch is false

4. cli\proxy-doctor.exe --demo
  fault=Aligned demo=True
  [PASS] --demo exits 0 -> exit=0

5. cli\proxy-doctor.exe --isolated-recovery
  CompleteSuccess=True ScriptStarted=True ProcessExit=0 LiveUnchanged=True
  [PASS] --isolated-recovery did not change the live proxy

summary: 24/24 checks passed
```

`engineRoot` 指向解压目录而不是任何源码树，且 `allowRepositorySearch=false`：发布版的 `AllowRepositorySearch` 是编译期常量，Release 构建只认 `AppContext.BaseDirectory\engine\`，向上级目录猜源码目录的路径在发布二进制里不存在。

## 3. 发行物安全审查（真实执行）

对**解压后的 735 个文件**递归扫描：

| 规则 | 范围 | 命中 |
| --- | --- | --- |
| 文件/目录名：`settings.json`、`owner.json`、`backup\`、`logs\`、`evidence\`、`.git`、`*.log` | 735 个文件 + 全部目录 | **0** |
| `scheme://user:pass@` 形式的明文 userinfo（`socks5`/`socks5h`/`socks4`/`socks4a`/`http`/`https`） | 81 个文本文件全文 | **0** |
| `password:` / `passwd:` / `pwd:` 后跟**字面量**的值 | 81 个文本文件全文 | **0** |

说明与边界：

- 654 个二进制文件（.NET 运行时、DLL）只做**名称**扫描，不做内容扫描——运行时与框架二进制里出现 `password` 字样是正常现象，逐字节匹配只会制造噪声；因此「明文凭据」结论只覆盖文本文件。
- 扫描器最初写成宽匹配，曾在 `bypass=`、`ALL_PASS:`、变量名 `$pass` 等位置产生 6 个误报；这些都不是明文凭据。规则已收紧为「`\bpassword\b` 后跟非 `$`、非 `<>`、非 `***` 的字面量」，并把 `scheme://user:pass@` 单独作为一条规则，避免用排除法掩盖真问题。
- 扫描只输出命中数与文件名，**从不打印命中的内容**。
- 扫描脚本：`release\Test-Release.ps1` 第 2 节，可随时复跑。

引擎白名单本身也是安全边界：`engine\` 只有 3 个脚本 + 1 个清单，`EnginePackage.Whitelist` 与 csproj 的 `Content` 逐文件列举，从不整目录复制，因此 `settings.json`、`owner.json`、`backup\`、`logs\`、`evidence\` 在打包阶段就没有进入发行物的路径。

## 4. 篡改拒绝复验（真实执行）

在解压目录里直接破坏 `cli\engine\`（CLI 实际加载的那一份），两次都**拒绝并返回非 0**：

| 场景 | 操作 | `--engine-check` 结果 |
| --- | --- | --- |
| 删除一个引擎文件 | 删除 `cli\engine\proxy_v4\lib\V4.ps1` | 退出 **2**，`ok=false`，`detail=Missing engine file: …\lib\V4.ps1.`；同时 `--isolated-recovery` 拒绝且 `ScriptStarted=false`，退出 **2** |
| 改动一个字节 | 把 `cli\engine\proxy_v4\rollback-v4.ps1` 第 5462 字节异或 0x01（长度不变） | 退出 **2**，`ok=false`，`detail=SHA-256 mismatch for 'proxy_v4\rollback-v4.ps1': manifest says 04EDBA1C…, file is 62524157…` |
| 还原后复验 | 用发布字节覆盖回两份文件 | 两处 SHA-256 恢复为发布值，`--engine-check` 重新退出 **0** |

信任要求两个独立校验同时通过：清单里的 SHA-256，以及编译进二进制的已审查哈希。因此即使有人同时改写脚本**和** `engine-manifest.json`，仍会因与内置审查哈希不符而被拒绝——这一点由 `EnginePackage.ReviewedHashProblem` 保证。

## 5. 已知限制

1. **真实生产写入未实现**：`--isolated-recovery` 在临时根下运行固定的 `V4_TEST_MODE` 夹具，`LiveUnchanged=true` 只比较开始与结束两次读取的 `ProxyEnable`/`ProxyServer`，不能证明两次读取之间没有写入。面向真实系统代理的自动修复未实现、未验收。
2. **未签名**：无 Authenticode，SmartScreen 可能告警；SHA-256 清单不等于代码签名。
3. **供应商接口缺失**：StarSky、Clash Verge Rev（Mihomo）没有可用的自动重连接口，恢复仍需人工步骤。
4. **WPF 窗口未做自动化启动验收**：本次交付没有启动 GUI（按任务划分属于独立工作项），只验证了发布物结构、引擎自检与命令行路径。
5. **`cab-doctor.ps1` 默认零外联**：默认模式只读本机代理设置并本地连接，外部探测显示 `SKIPPED_NO_CONSENT`，因此判定为 `LOCAL_ONLY_UNVERIFIED`、退出码 2；这是设计行为，不是故障。
6. **`dist\*.zip` 不入库**：98.88 MB 的二进制不入 Git，用 `release\Build-Release.ps1` 可重建。

本项目不提供、也不暗示任何「不会被封号」的保证。

## 6. 校验、升级与卸载

```powershell
# 校验（全部一致时无输出）
Get-Content .\SHA256SUMS.txt | ForEach-Object {
    $hash, $path = $_ -split '  ', 2
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hash) { "MISMATCH: $path" }
}
```

- **升级**：解压新版本到新目录，先核对 `SHA256SUMS.txt`，再切换；保留上一版目录以便回退。
- **卸载**：删除解压目录即可移除程序文件。本地意图与事件记录可能保留在 `%LOCALAPPDATA%\ProxyDoctor`，如不再需要可自行清理。
- **回退**：本项目不回退系统代理设置；恢复操作只在显式调用时执行，且隔离模式不写生产。

## 7. 相关文档

- 用户说明（包内 `README.md` 的源文件）：[`release/README-release.md`](../release/README-release.md)
- 依赖与许可清单：[`SBOM.md`](../SBOM.md)
- 引擎打包与拒绝语义：[`desktop/ENGINE-PACKAGING.md`](../desktop/ENGINE-PACKAGING.md)
- 构建脚本：[`release/Build-Release.ps1`](../release/Build-Release.ps1) · 验收脚本：[`release/Test-Release.ps1`](../release/Test-Release.ps1)
- 许可：CAB 原创部分 Apache-2.0（[`LICENSE`](../LICENSE)），Skill 为 MIT（[`skills/windows-proxy-doctor/LICENSE`](../skills/windows-proxy-doctor/LICENSE)）
