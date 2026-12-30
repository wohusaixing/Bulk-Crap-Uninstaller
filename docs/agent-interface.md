# BCU-agent 预览接口合同

版本：0.2（只读/预览）  
日期：2026-12-30（Asia/Shanghai）

本文件是**当前实际可用**的接口合同，不是路线图承诺。用户最终希望 AI 能安装、卸载和清理软件；当前可交付切片只做**盘点、来源检验、预览计划**。执行器原型已被独立评审否决并从可执行入口删除，详见 `.git/testagent/review.md`。

## 1. 当前能力

| 能力 | CLI / MCP 工具 | 是否修改系统软件 |
| --- | --- | --- |
| 快照盘点、查询、详情 | `inventory`, `app` / `software_inventory`, `software_details` | 否；只写本地快照/审计 |
| Winget 搜索 | `winget-search` / `search_winget` | 否；只读网络查询 |
| 安装包检验 | `inspect-installer` / `inspect_installer` | 否；仅写隔离区，不执行，不接受风险 |
| 安装预览计划 | `plan winget`, `plan file` / `plan_winget_install`, `plan_file_install` | 否；不调用安装器/winget install，不提交 UAC |
| 卸载预览计划 | `plan uninstall` / `plan_uninstall` | 否；不调用卸载器，不删除 |
| 读取计划、审计 | `get-plan`, `audit` / `get_plan`, `audit_tail` | 否 |
| stdio MCP | `mcp` | 否；只监听 stdin/stdout，无网络监听 |

**本构建不存在 `apply`、`__execute`、`plan cleanup`、`get_result`、`apply_plan` 或任何提权/变更入口。** 不要尝试通过生成计划来执行真实变更。

## 2. 事实来源与上游

- 本仓库是 `wohusaixing/Bulk-Crap-Uninstaller`，fork 自 `BCUninstaller/Bulk-Crap-Uninstaller`（Apache-2.0）；本地基线 `30da6093`。
- 上游已有 `BCU-console`（`list/export/uninstall`、`/N` dry-run、`/J` cleanup），但其 uninstall 以 `.bcul` 过滤、成功码不可靠地区分个别失败、清理 `/J` 无注册表备份且依赖管理员清单；详见 `docs/research-and-design.md`。
- 本接口不在 BCU 核心硬塞安装器；复用 `UninstallTools` 的盘点/只读元数据；安装候选来自 `winget` 搜索/详情或经检查的安装包。

## 3. 数据结构与本地状态

运行时根：`%LOCALAPPDATA%\BCU-Agent`（`--data-dir` 或 `BCU_AGENT_DATA_DIR` 可覆盖测试/便携用途）。

```text
cache/inventory.json       盘点快照：schemaVersion, capturedAtUtc, isElevated, count, apps[]
plans/<planId>.json        预览计划：id, kind, timestamps, status, summary, previewLines, payload
artifacts/inst-<sha16>/... 隔离安装包文件（只 .exe/.msi）
artifacts/<artifactId>.json 来源、哈希、签名证据、trustDecision、trustReasons
logs/...                   为未来只读工具日志保留的目录；当前只读路径不写日志文件
audit/events.jsonl         追加式审计；单行损坏不影响其他行
```

`planId` 严格为 `plan-yyyyMMddTHHmmss-<8 hex>`；`artifactId` 为 `inst-<sha256 前16位>`，`LoadArtifact` 校验 ID/SHA 派生、哈希格式、expected-hash 一致性及信任字段自洽；`plan file` 重算实际哈希并重新检查签名状态。计划以 30 分钟为建议的有效期；`PlanStore.RequireCurrent` 拒绝非 `planned` 或过期的未来执行输入（当前只在测试使用）。只读 `get-plan` 使用 `Load`，按 id 可读历史/过期预览，不把它当执行许可。

`AppRecord` 是 `ApplicationUninstallerEntry` 的 JSON 投影，含 `id, displayName, displayVersion, displayPath, uninstallString, registryPath,...`。`AppIdentity` 对注册表来源用 `RegistryPath/RegistryKeyName/BundleProviderKey`，对检测来源用 `UninstallerKind/InstallPath/UninstallString/DisplayName/version` 的 SHA256 前缀；仅用于本地去重与计划指纹，不声称跨版本永久稳定。

## 4. CLI

所有正常命令 stdout 一个 JSON envelope：`{ ok, command, data?, error? }`；错误时 `error.code, message, details?`。MCP 模式例外，只走 JSON-RPC。

| 命令 | 关键参数 | 说明 |
| --- | --- | --- |
| `inventory` | `[--refresh] [--query] [--limit 1..500] [--offset]` | 无缓存/refresh 时扫描（本机非管理员约数十秒）；之后查询快照 |
| `app` | `--id APP_ID` | 返回完整 AppRecord |
| `winget-search` | `--query` | 返回 Winget 原始只读证据；不要把它当结构化包真值 |
| `inspect-installer` | `--url HTTPS --source-kind github\|vendor` 或 `--file PATH`；可选 `--expected-sha256` | 隔离检验，无 allow-unsigned；不执行 |
| `plan winget` | `--id ID [--source] [--version] [--scope user\|machine] [--quiet]` | 要求包未安装；只保存预览；不调用 install |
| `plan file` | `--artifact ID [--args "..."] [--allow-unsigned]` | 只保存预览；`allowUnsigned` 只在计划 payload/文本表示风险已接受，不回写 artifact |
| `plan uninstall` | `--app ID [--app ...] [--quiet]` | 只列目标；拒绝未知/受保护/无卸载器；不调用卸载 |
| `get-plan` | `--id PLAN_ID` | 读取预览计划；无结果/执行状态 |
| `audit` | `[--limit]` | 最近审计事件 |
| `version` | 无 | 接口/框架版本 |

建议使用 `--data-dir` 指向独立运行目录做实验。示例见根 `README.md`。

## 5. MCP 工具（9 个）

`bcu-agent mcp` 为本地 stdio MCP，兼容 DSH 当前客户端握手（实际已验证）；无网络监听。工具名称：

`software_inventory`、`software_details`、`search_winget`、`inspect_installer`、`plan_winget_install`、`plan_file_install`、`plan_uninstall`、`get_plan`、`audit_tail`。

所有工具都有 `inputSchema`，有必填字段的工具声明 `required`（无必填字段的不输出该键）。`tools/call` 的 `params`/`arguments` 形状不合法返回 JSON-RPC -32602；工具内参数缺失/类型错误返回工具级 `isError:true` 与 `MISSING_ARGUMENT`/`INVALID_ARGUMENT`；未预期异常只返回通用 `TOOL_ERROR`。`plan_*` 声明为非幂等；无 `apply_plan`。已自动化覆盖 `software_details.app_id` 错类型、`arguments:[]`、`params:null`。

## 6. 校验合同

### Winget 预览计划

- `winget list --id <id> --exact --source <source>` 输出中存在与 package id 相等的空白分隔 token 时视为已安装（启发式，不是稳定机器格式）→ `ALREADY_INSTALLED`（exit 5）；不隐式升级。自定义 source 只校验名字语法，`SourceIsStandard=false` 的预览明确提示仓库身份未验证。
- 所有 winget 命令通过 `TrustedWingetLocator`：用绝对、受保护的 Windows PowerShell 查询 App Installer 包目录，只接受位于 `Program Files\WindowsApps` 且带有效 Microsoft Authenticode 签名的 `winget.exe`；不搜索 PATH/cwd。显式 `BCU_AGENT_WINGET_PATH` 仍必须指向有效 Microsoft 签名的 `winget.exe`。
- 再跑 `winget show --id ... --exact --source ... --disable-interactivity` 取证；失败是 `WINGET_PACKAGE_NOT_FOUND`（exit 3）并附只读输出片段。
- 只汇总 `winget show` 的 Publisher/Publisher URL/Installer URL/Installer SHA256/Version 证据、请求的 `version/scope/quiet`；**当前不会执行**。执行参数构造器已删除。

### 安装包检验（只写隔离区）

- 仅接受绝对 HTTPS URL、无 userinfo；`github` 来源每一跳（初始与所有重定向）必须为 `*.github.com`/`*.githubusercontent.com`；最大 8 次重定向；任何离开 HTTPS 的跳转拒绝。`vendor` 仅记录来源域名由 AI/用户判断，当前不执行。
- 仅 `.exe`/`.msi`；最大 2 GiB；下载/读写 15 分钟上限；无 shell 参数输入；临时随机文件完成后重命名到 `artifacts/inst-<sha16>/<filename>`，文件名清洗且必须无路径成分。
- 计算 SHA256；`ISignatureVerifier` 可注入；真实 `AuthenticodeVerifier` 结合嵌入签名/目录信任的 `WinVerifyTrust`（未请求吊销检查）。明确无效签名 → `INVALID_SIGNATURE`。`invalid` 永不保存为可用 artifact；`SHA256_MISMATCH` 拒绝。重定向逐跳校验：仅 HTTPS、每个 GitHub 跳转都在 GitHub 域、相对 Location 按当前 URI 解析、最多 8 次、缺失 Location/404 → `DOWNLOAD_FAILED`、声明超 2 GiB → `INSTALLER_TOO_LARGE`；这些由可控 HTTP handler 测试，不依赖真实外网。
- 信任标签：`accepted-valid-signature`、`accepted-integrity-pin`（独立 SHA256 匹配）、`needs-explicit-approval`（无签名且无哈希）。**inspect 没有 allowUnsigned 参数**，不能在此阶段签发未签名风险；只有 `plan file --allow-unsigned` 在预览 payload 中标记 `AllowUnsigned=true`，artifact 保持 `needs-explicit-approval`，不能成为持久执行许可。
- 计划创建重算隔离文件哈希并重新检查签名状态；缺失/哈希变化/签名证据变化 → `ARTIFACT_FILE_MISSING`/`ARTIFACT_CHANGED`。元数据 ID/SHA 不自洽 → `CORRUPT_ARTIFACT`。`plan file` 仍不执行。
- 当前真实外网下载分支未实测成功：运行中代理对 GitHub/厂商 HTTPS 的 TLS 握手失败；HttpClient 和 curl 同样失败。已映射为 `DOWNLOAD_FAILED`（exit 6）；本地可控 HTTP handler 只验证协议/重定向/大小分支，不代表真实外网已通。

### 卸载预览计划

- 目标必须是在当前快照中唯一存在的 app id；目标数 1–50（重复输入去重）。
- `IsProtected`/`SystemComponent` → `PROTECTED_APPLICATION`；`UninstallPossible=false` → `NOT_UNINSTALLABLE`。计划保存目标 `AppRecord` 指纹、quiet 意图、摘录与 `PREVIEW ONLY`。没有执行入口；`UninstallPossible` 仅表示上游有命令，不代表本接口会运行它。

## 7. 安全边界/为什么没有执行

独立评审（`.git/testagent/review.md`）对 2026-12-30 早期原型的结论：

1. **B-01 提权输入可篡改/TOCTOU**：worker 信任用户可写 plan/result/artifact，哈希与启动间存在窗口；同用户普通进程可借一次 UAC 同意替换执行内容。
2. **B-02 可执行文件解析可劫持**：elevated worker 用未限定路径启动 winget/msiexec/regedit，用户可写 cwd/目录可植入同名程序。
3. **B-03 清理丢失其他应用保护**：用卸载目标重建的条目作唯一“all installed”上下文，上游防共享目录误删保护失效；`ToScanTarget` 丢失的派生字段还会漏报启动项等。

此外评审发现空跑完成误判、清理重装后误删、MCP 协议被弹窗污染、未签名风险提前签发、重定向只查终点、备份路径丢失等。**修复这些不是小补丁。** 我们选择删除执行器/清理扫描/提权入口，阻断不安全的实际变更，将当前可交付物收缩为只读+预览。用户最终目标仍是安装/卸载/清理；未来执行器必须另行设计：受保护执行边界（不信任同用户可写内容）、绝对已验签系统工具、完整已安装上下文、无 UI 副作用扫描、成功前后重扫证据、原子幂等/并发控制、备份可恢复性验证，并独立复审和人工 UAC 端到端演练。

## 8. 退出码与错误

目前没有执行器后的实际退出码：

| 码 | 含义 |
| --- | --- |
| 0 | 只读/预览请求成功 |
| 2 | 参数/用法错误 |
| 3 | 未找到或有歧义（app、包、artifact） |
| 5 | 预览被拒绝（包已装、受保护、无卸载器、未签名未确认、artifact 变更等） |
| 6 | 只读/下载/IO 失败（如 `DOWNLOAD_FAILED`, `DOWNLOAD_TIMEOUT`） |
| 7 | 验证/来源拒绝（`INVALID_SIGNATURE`, `SHA256_MISMATCH`, `UNTRUSTED_*` 等） |
| 13 | 未预期内部错误（已知网络错误已映射到 6） |

常见错误码：`INVALID_ARGUMENT, UNKNOWN_OPTION, APP_NOT_FOUND, APP_ID_AMBIGUOUS, PROTECTED_APPLICATION, NOT_UNINSTALLABLE, ALREADY_INSTALLED, WINGET_PACKAGE_NOT_FOUND, WINGET_UNAVAILABLE, INVALID_SIGNATURE, SHA256_MISMATCH, UNSIGNED_NOT_ALLOWED, ARTIFACT_NOT_FOUND, ARTIFACT_CHANGED, CORRUPT_ARTIFACT, DOWNLOAD_FAILED, DOWNLOAD_TIMEOUT, UNTRUSTED_URL, UNTRUSTED_GITHUB_HOST, UNTRUSTED_DOWNLOAD_REDIRECT, PLAN_EXPIRED, PLAN_NOT_FOUND, PLAN_NOT_CURRENT, INVALID_PLAN_ID`。

## 9. 已验证与未验证（截至 2026-12-30）

已动态验证：

- 完整 Visual Studio MSBuild 构建 `BCU-console` 与 `BCU-agent`；新接口项目与小测试项目编译成功。
- **16 项 MSTest 全部通过**（`Failed: 0, Passed: 16, Skipped: 0`，752 ms）：身份/指纹、计划状态/过期/安全 id、卸载预览筛选、Winget evidence/已装拒绝/解析、未签名检验不顺带接受、风险只在预览计划、artifact 不被改写、签名重验/元数据自洽/哈希拒绝、无效签名元数据即使自洽也被硬拒、计划阶段签名证据变化被拒、可信 Winget 路径与 Microsoft 签名检查、空库存缓存复用、GitHub 允许重定向/降级/外部主机/循环/缺失 Location/404/声明超限、代理字符串解析、CLI 参数、真实 MCP 子进程 initialize/tools-list（9 个、无 apply/cleanup/get_result）/audit/软件详情参数错类型/arguments 非对象/params:null 的 JSON 错误。
- 真实 Windows 非管理员盘点成功（本机 count 402），生成/缓存快照；缓存查询即时。上游 `BCU-console` 成功构建。
- 真实 `winget search/show/list` 通过可信 `TrustedWingetLocator` 成功；生成只读 Winget 预览，未调用 install。
- 对 `gh.exe`、`git.exe` 的真实嵌入签名 `WinVerifyTrust` 得到 valid；对未获受信任签名的文件保守标为 unsigned/needs-explicit-approval。
- DSH desktop profile 已安装 `@local/bcu-agent-mcp`。最终重建/重测后已重新启用并实际调用 `mcp__bcu_agent__software_inventory`、`mcp__bcu_agent__plan_winget_install`、`audit_tail`：inventory 返回 402 条，Winget 预览生成 `PREVIEW ONLY` 计划，审计记录 `plan_created`；工具仍为 9 个只读/预览项，无 apply/cleanup/get_result。

未验证/明确不在当前交付：

- 任何真实安装、卸载、删除残留、UAC 或提权运行；当前无入口。
- 真实外部下载成功路径（代理 TLS 失败阻断；错误已归类）；伪注入的签名测试只证明分支，不证明 Windows 对任意安装器签名链的结论。
- 下载协议的相对 `Location` 解析、流式累计超限（只测了声明 Content-Length 超限）与 15 分钟超时没有单独的自动化测试。
- 真实卸载器兼容性、安装器退出码、回收站/reg 恢复等原本依赖执行器的行为不再宣称可用。

## 10. 下一步（需要用户选择）

1. 若接受“先做安全只读规划”的里程碑，下一步做一份**受保护执行边界设计**（含威胁模型、服务/受限 broker、绝对可信工具路径、完整清理上下文、隔离/并发/幂等、测试矩阵）；实现前先让独立评审读设计。
2. 另一条更小的路：第一版只保留只读规划，实际安装/卸载由用户手工使用 Winget/BCU 图形界面；AI 只提供证据与建议。
3. 升级策略留待后续。
