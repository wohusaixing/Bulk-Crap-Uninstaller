# BCU-agent 项目状态、决策与恢复指南

最后核实：2026-12-31（Asia/Shanghai）

这是恢复上下文时**先读**的短文档。它记录用户已经决定的产品语义、当前真实进度、代码边界与下一步，不把“计划/测试数量”当成已交付能力。更细的威胁模型见 `protected-execution-design.md`，清理上游调查见 `cleanup-design.md`，只读接口见 `agent-interface.md`，历史评审在 `.git/testagent/`。

## 1. 当前判断（不要忘记）

- 仓库是用户 `wohusaixing/Bulk-Crap-Uninstaller` 的 GitHub fork；本地完整克隆，`origin` 指向该 fork，本地 `master` 共 1711 个提交，HEAD `30da6093` 是上游基线。上游项目内容、历史与既有 WinForms/console 都在，不是空壳重建。
- 上游已有完整的人类 GUI 与清理界面（例如 `source/BulkCrapUninstaller/Forms/Windows/JunkRemoveWindow.cs`、`UninstallProgressWindow.cs`），但尚未接入本轮新增的受保护执行/候选模型。**下一步涉及清理 UI/语义时必须先读这些现有实现，再设计共享模型；不能假装上游不存在、闷头重造。**
- 已在 DSH 实际接入可用的有 **13 个只读 MCP 工具**：只读盘点/预览计划 9 个，加上 UniGetUI 只读发现 4 个（`unigetui_list_managers/search/updates/installed`，已从 DSH 实际调用并返回真实 Winget/管理器数据，不遗留 headless 进程）。AI 仍没有安装/升级/卸载/清理写入工具；真实软件变更只通过原版人类确认界面或受保护宿主。
- 实验宿主状态机、Windows 适配与隔离原语已存在并可编译，且生产宿主卸载入口已接入**同会话清理垂直切片**：卸载 Verified 后，用宿主预先捕获的输入副本+最新完整已安装列表扫描候选，由宿主清理审阅窗展示默认勾选/需复核/不支持，对用户选中且已支持的普通文件、受限同卷普通目录、受支持类型的注册表键/值执行隔离备份删除。**但宿主未安装、未生产签名、未做真实 UAC/ACL/VM 或端到端破坏性验收；注册表只经 HKCU 随机测试键验证，未对真实 HKLM/软件项执行；目录并发保护/完整 NTFS 属性备用数据流仍有明确限制；清理窗仅编译未真人验收。** 单测不是这些验收的替代品。
- 用户已明确授权的真实机器目标只有当时点名的那些；核验目标是否可恢复后，通过软件自己的卸载程序做了手工卸载，Claude 官方卸载留下的孤立目录/断链快捷方式经用户再次确认后送入回收站。这些是**手工操作记录，不是自动宿主已可用证据**；具体机器软件清单/路径不写进 tracked 产品文档。
- 当前交付已在用户持续批准下提交并推送个人 fork；未经用户明确要求不 commit/push。
- 方案 A 自签名开发版一体安装包已构建到忽略目录 `artifacts/installer/BCU-Agent-Dev.zip`（144.1 MB，SHA256 `a2d8edf48391149c6373fff332e3e1635717512aeb154fce77e13b1001b226e1`），打包原版最新构建、自包含 x64 宿主、UniGetUI v2027.1.0、Octokit 与受保护卸载脚本；尚未在管理员上下文真实安装/卸载，也未做 UAC/ACL/签名信任/宿主启动的真机验收。正式分发仍需受信任证书。**当前机器没有部署宿主、没有安装此开发包、没有导入测试证书。**
- GitHub Actions 云端自动编译/测试/发布已落地：新增 `.github/workflows/bcu-agent-ci.yml`（master push / PR / 手工触发；tag `v*-agent-dev*`）。`windows-2022` runner 使用固定 SHA 的 checkout/setup-msbuild/upload-artifact，完整 MSBuild 构建原版 BCU、测试、CLI（GUI→Tests→CLI），强制桌面分辨率 1920×1080 后跑全套 **310 通过**，发布自包含 x64 宿主，再由固定官方归档重建干净 UniGetUI 生成安装包；构建 job 仅 `contents: read`，测试 TRX 与安装包 artifact 保留 14 天。tag 触发的独立发布 job 权限仅 `contents: write + actions: read`，下载并通过 sidecar 校验云端 zip 后创建 GitHub **预发布** 并直接附加 `BCU-Agent-Dev.zip`、`.sha256`、`DEV_INSTALLER.md`。最新 tag `v6.3.0-agent-dev.2`（commit `e4a3372e`，run `52921599359`）成功：[Releases](https://github.com/wohusaixing/Bulk-Crap-Uninstaller/releases/tag/v6.3.0-agent-dev.2)；云端 `BCU-Agent-Dev.zip` 151,088,801 bytes，SHA256 `a6cac731cae346acc436e94bfb779f22d16410550ea5c0aed9087e4d887d3737`，与 CI 日志/下载 sidecar/GitHub 资产 digest 一致。首次云端运行因 runner 默认 1024×768 导致 1 项 WinForms 最小宽度断言失败，已用 `Set-DisplayResolution` 升 1920×1080 后保持原断言通过（不降级测试）；发布 job 首次因 artifact 保留相对路径失败，已用 `find` 修正。本地忽略目录构建 hash `a2d8edf4…` 与云端 `a6cac731…` 因构建/打包时间戳不同，源码一致，正式下载以 GitHub Release 为准。仍是**未签名开发预发布**，仅一次性 VM/授权测试机使用。
- 单包升级替代批量：原版 UniGetUI 页已改为选择单个可升级项、展示 `当前→目标`、二次确认后调用固定 `package update --manager <id> --id <pkg> --wait true`，再双回读（已安装版本==目标新版本且该项不再可升级）才 Verified；超时/不明确标 Unverified 不重试。旧批量 UI 入口及 handler 已删除（`UpdateManagerAsync` 仅标 LEGACY 保留服务测试，不被 UI 调用）。真实低风险验收（父代理直接调用 Shared 服务 + 内置 headless，不经过原版按钮）：全新便携 `jq 1.8.1` 由 `InstallAsync` 安装并 Verified；刷新得到 `1.8.1→1.8.2`；`UpdatePackageAsync` 仅升级该包到 `1.8.2` 并 Verified，其余 26 个可升级项未动、其他 Winget 包版本零变化；官方 `winget uninstall` 后官方与全新 UniGetUI 会话恢复 199 已安装/26 可更新且无 jq，测试期间的 `%TEMP%\WinGet` 等临时缓存/测试日志已清理。原版 UI 写路径仍是 fake runner 覆盖 + 真实只读检查 26 项；未在 UI 真实点击执行写操作，未测试需 UAC 的管理器升级。
- 安装包经独立安全审查发现预植 marker/旧 DACL/32 位 PowerShell/PATH signtool/不完整回滚等问题后全部修复：读取 marker 前校验已有目录 owner/DACL/reparse 并拒绝普通用户可预植目录；.NET 重建每对象全新受保护 DACL 并读回；证书按实际 My 私钥/主体/代码签名 EKU 身份校验后才复用/清理；升级前备份旧 app/host/卸载脚本/注册表/marker 并回滚；卸载脚本固定在受保护 Program Files，ARP `UninstallString` 经 `-Verb RunAs` 自提权；64 位进程强制；signtool 仅从受保护 Program Files 且 Microsoft 有效签名路径解析。最终包 758 文件（754 payload），清单全量匹配；UniGetUI 始终从固定官方归档重建为 87 文件干净便携包，不含本机 `Settings`/缓存/会话日志；PS5.1/7 AST 0 错误，非管理员运行安装/卸载 exit 1。真实管理员安装/UAC/ACL 写入/签名信任/卸载自删仍未动态验证。

- 上游 issue triage 已记录到 [upstream-issues-triage.md](upstream-issues-triage.md)（2026-12-31 快照：上游 BCUninstaller/Bulk-Crap-Uninstaller HEAD 30da6093，170 open issues/39 open PRs）。仅只读筛选与建议优先级，**尚未按 issue 开修、未评论/关闭上游 issue、未提交上游 PR**；先选安全清理/自动化可靠性/隐私运行时相关候选项。
## 2. 用户已确认的产品语义

1. **最终范围（用户最新扩展）**：安装、卸载、残留清理、**升级**。安装/升级来源包括 winget（任意注册源）、Scoop、厂商官网、GitHub Release；具体来源与风险必须展示确认。卸载/安装要逐步覆盖上游主要软件类型，不能长期只支持极少数；这是产品范围，不代表已经实现。**显式升级**是独立流程，普通安装仍不能偷偷升级已装包。
2. **人机共用，且以原版 BCU 为主界面（2026-12-31 用户纠正方向）**：既给 AI，也给人类完整 GUI。人类需要盘点/筛选、证据详情、安装/卸载/清理/恢复、进度结果、审计。**人类界面必须是原版 BulkCrapUninstaller 的增强，不是另起一个工作台当独立产品**：保留原版主窗口、列表、筛选、主题和交互，把 AI 安全执行、安装/升级、清理、结果与恢复逐步接入原版。此前独立 `BCU-agent.Gui` 仅作为过渡原型冻结，不再作为最终交付外壳。原版现有直接卸载/清理入口须逐步迁到或接入受保护宿主，不能长期保留两套真实变更路径。
3. **一个共享核心、两个入口、一个唯一变更者**：AI CLI/MCP 与普通权限 GUI 使用同一套盘点、证据、候选、默认选择与结果合同。任何真实变更只交给独立的 UAC 受保护宿主；GUI 不在进程内引用宿主，也不能另写删除逻辑。两个入口不是两套业务。
3a. **当前优先路线（2026-12-31 转向）**：以原版 BCU 为主产品做集成。第一步保留原版主界面并接入“受保护卸载所选软件”等安全入口；接下来把安装/升级/清理/审计/恢复做成原版内的入口或对话框，逐步替换原版直接执行入口。已有共享核心、受保护宿主命令与测试继续复用；独立 `BCU-agent.Gui` 停止继续扩展新功能。延迟清理下一阶段；打包部署已按用户确认转入方案 A（自签开发包，先验证）。
4. **清理不是全自动删除一切**：像 BCU 一样展示候选、证据/置信度。证据充分且满足全部保护门的候选可默认勾选；有问题、低置信度、未知或不支持的类型默认不勾选并说明原因。用户可全不选，只执行最终选中的项；不能声称能枚举所有残留。
5. **只先做本次卸载后的清理**：同一宿主会话内、卸载逐目标确认成功后立即重新扫描并单独请求清理确认；重启/关闭后的延迟清理**以后再说**，不纳入本次实现，也不保存自动清理授权。
6. **接受的风险**：用户确认后第三方安装器/卸载器以管理员运行就是进入管理员信任域，可改写宿主/备份/审计，防护不抗该管理员代码。普通宿主窗口不保证防同用户桌面伪造/自动化点击；真机 UAC 必须用户亲自响应，不能假设 agent 能点。
7. **验证**：允许先在一次性 VM 安装宿主、测试 UAC/ACL/签名；本机当前检查 Windows Sandbox 未启用且无该 exe，尚无可用一次性 VM 证据。未另行授权前不在本机安装特权宿主/再卸载其他真实软件。

## 3. 代码结构与这次重构

上一阶段的问题：只读业务原本在 CLI 可执行项目中，GUI/宿主反过来引用它；宿主又叠了策略/适配/测试，代码增长但端到端未通。正确边界是共享核心与受保护权限域分开，避免补丁堆叠。

当前项目：

| 项目 | 责任 | 现状 |
| --- | --- | --- |
| `BCU-agent.Shared` | 共享只读/领域核心：`AgentRuntime`、盘点、`AppRecord`/身份、Winget/Scoop/GitHub、安装包检查/下载策略、计划模型/生成、审计/基础设施、`CleanupCandidatePolicy` | 已抽出；依赖 `UninstallTools` 与 Octokit.NET 14；新增 `UniGetUiService`/`UniGetUiSessionManager`（固定参数调用官方 headless CLI、写入回读核验）与 `GitHubOctokit`（生产最新/exact-tag Release 与仓库搜索全部走 Octokit，已无手写 GitHub HTTP；exact-tag 因 Octokit 14 不暴露 publisher digest 而 DigestSha256=null，Host 仍依赖实际 SHA256/大小/有效签名；UniGetUI updates 官方数组解析已修复），不引用 WinForms 入口或 CLI/MCP |
| `BCU-agent` | 薄入口：CLI + stdio MCP（`Program`、`CliFrontend`、`McpServer`、参数解析） | 只依赖 Shared；DSH 13 个只读工具（9 盘点/预览 + 4 UniGetUI 发现），无写入工具 |
| `BulkCrapUninstaller`（原版） | **目标人类主界面**；保留原版主窗口/列表/筛选/主题/交互 | 已降权 `asInvoker` 并可普通权限启动扫描；强制安全模式锁旧写入，普通/静默/右键/双击/MSI 普通卸载改接受保护宿主。安全工具下原生中文对话框：**检查所选应用更新（只读）**（GitHub/Scoop 只读 + 受限 GitHub 显式升级）、**安装与升级**（默认页 **UniGetUI 多管理器聚合**：搜索/可更新检查/单包选择/二次确认/精确升级/回读核验，无批量升级入口，官方后端自处理权限；保留已验证安装包与自定义 Winget 两页）、**结果、审计与恢复**、**GitHub 仓库搜索（Octokit，只读）**（真实搜索 10 条结果并选中显示完整详情，规范 URL 仅打开/复制）。200% DPI 截图通过；全套 310 项通过；UniGetUI 单包精确升级已实现，服务层真实安装/升级用便携 `jq` 验收通过，原版写路径仍为 fake 测试 + 真实只读检查；可更新列表按官方 `updates` 字段解析已修复。宿主未部署，受保护动作未真实 UAC；Scoop 通过 UniGetUI 支持情况取决于是否安装启用，独立清理未加原版菜单 |
| `BCU-agent.Gui` | 过渡原型（冻结，不再作为最终外壳/不继续扩展） | 四个主中文页签的普通权限工作台，保留历史验证；其 `HostLaunchPolicy` 已移入 Shared 供原版复用。方向已改为融入原版 BCU |
| `BCU-agent.Host` | 唯一受保护变更者，独立 UAC 进程 | 实验生产入口已接线：MSI/Inno/NSIS/InstallShield/Unknown 直接 EXE、SdbInst、受限 WindowsFeature、受限 StoreApp/MSIX、Winget 安装/卸载/显式升级、签名文件安装、GitHub 显式升级；确认窗体、审计/锁、同会话残留候选审阅与文件/受限目录/注册表隔离恢复；清理硬保护/ADS 拒绝；HostRuntimeGuard 写权限判定已修复为仅原子写位（不再把合法 Users RX/Synchronize 误判）并加回归。未真实部署/UAC 验收，未接入 MCP |
| `BCU-agent.Tests` | MSTest | 最新 310 通过；覆盖真实只读 MCP 子进程（13 工具）、UniGetUI 只读 AI CLI/MCP、UniGetUI 单包升级固定参数/双回读/超时 Unverified/原版单包选择与无批量入口、Octokit 离线 transport/exact-tag、宿主 ACL 写位误判回归、盘点、Winget/清理/隔离/恢复、扩展卸载机制、GitHub/Scoop 检查与显式升级、Octokit 网关/搜索缓存、UniGetUI CLI 白名单/回读核验/会话生命周期/对话框闭环、原型 GUI、原版受保护卸载/强制安全模式/降权/卸载改接/旧入口门控、原版更新/结果/恢复/安装/Winget/GitHub 搜索对话框门控与 200% DPI 布局；执行路径除只读 MCP/Octokit/UniGetUI 冒烟与 GitHub 搜索界面为真实外，写入全 fake，不是 UAC/VM 验收或真实安装/升级 |

明确已消除的依赖：`BCU-agent.Host.csproj` 与 `BCU-agent.Gui.csproj` 现在只引用 `BCU-agent.Shared`，不再引用 `BCU-agent` 可执行项目。`BCU-agent` 只剩入口适配。`AgentRuntime.cs` 位于 Shared，是共享只读服务组合根。

验证命令：用完整 Visual Studio MSBuild（UninstallTools COM 引用），见 README。重建前需经 `plugin_manager set_bundle` 临时停用 `@local/bcu-agent-mcp`，否则 MCP 子进程锁 `bcu-agent.exe`；构建/测试后再启用并实际调用。**已知构建坑**：多个可执行项目沿用上游共享 OutputPath，后构建 GUI/Host 会移走先前生成的 `bcu-agent.exe`/`bcu-agent.runtimeconfig.json`，使 DSH MCP 连接失败；这不是只读业务失效。当前可靠顺序是最后显式重建 `BCU-agent.csproj`，确认 `bcu-agent.exe version` 可运行，再停用→启用 bundle，并实际调用 MCP 工具。本轮按此恢复并实际盘点成功（398 条）。长期应修正输出/发布目录隔离，不能靠记住顺序掩盖。

## 4. 清理必须回答的问题（下一工作重点）

### 4.1 先对照上游，不另起语义

- 已读 `JunkRemoveWindow.cs`：构造时 `SelectUpTo(ConfidenceLevel.Good)`，默认勾选 `Good` 和 `VeryGood`，低置信度/未知不默认勾选；列表按来源类别分组、显示安全/置信度列，详情展示正负证据分项。允许用户选择更低置信度但会额外警告；`Good/VeryGood` 也不是删除正确性的保证。非文件清洁项会触发备份选择（文件项进回收站，默认用户可选是否备份注册表等）；备份失败会逐项报告并可选择继续/中止。初始共享策略已对齐为 `supportedCleanupType && (Good || VeryGood)`；当前仅普通单文件能力过门，所以目录/注册表虽显示仍未默认勾选。完整默认阈值/低置信度警告/备份失败 UI 语义仍需后续按上游补齐。
- 只有候选同时满足：完整新鲜的已安装上下文、无共享/仍使用/运行占用等保护信号、已实现的受支持清理类型、稳定身份、不是受保护位置/重解析点/硬链接等特殊对象，才可默认勾选。上游置信度只是输入之一。
- `UpstreamResidualScanner` 已能用完整当前列表和错误回调调用上游 `JunkManager.FindJunk`；尚未与原始不可变输入闭包、宿主确认 UI 或清理执行接通。

### 4.2 目录清理

- 用户明确要求支持目录清理。设计首选同卷普通目录整体移动到管理员隔离区并保留清单/可回移；但这比单文件复杂：子树完整身份、并发新增/修改子项、挂载点/重解析点、其他已安装应用共享父/子目录、硬链接等都需要处理。
- 目录默认勾选也必须过共享使用/完整上下文门；不能因为上游给 `Good/VeryGood` 就删共享目录。目前 `FileQuarantineEngine` 明确拒绝目录，不可以宣传支持。

### 4.3 注册表清理

- 用户明确要求支持。上游把注册表键/值作为不同 junk 类型；删除前备份与恢复必须保留类型/数据/结构等可恢复语义，不能只存显示名。
- 需要分析上游 `RegistryKeyJunk` / `RegistryValueJunk` / `JunkRemoveWindow` 的实际备份方式及缺陷，再定可信 API 的备份/恢复合同；目前完全未实现。不能由普通用户可写备份/计划决定删除。

### 4.4 残留扫描的输入闭包

上游 `ApplicationUninstallerEntry` 的 `SortedExecutables`、`AdditionalJunk` 是 internal；scanner 还消费 `StartupEntries`、原始 `RatingId`、派生闭包。`ToScanTarget()` 公共字段重建会漏报（M-08）。必须在启动第三方管理员卸载器之前固定宿主自己的只读输入闭包，且不能宣称抗已批准管理员代码；测试须比较原始实时扫描与冻结输入扫描的候选。未完成。

## 5. 下一步：一条垂直路径，不再零散打补丁

1. 已读上游清理窗口/结果模型/备份实现，更新共享候选语义与默认选择状态；宿主清理窗体已存在但尚未经真人 UI 验收，人类普通权限 GUI 尚未接入完整候选审阅。
2. 同一宿主会话的代码级垂直路径已实现并单测：新鲜盘点 → 宿主确认卸载 → 重新盘点逐目标核验 → 宿主输入副本 + 最新完整已安装列表重扫 → 候选清单与默认选择 → 用户单独确认选中项 → 单文件隔离 → 结果/审计。仍缺真实 UAC/VM 验收；闭包为宿主进程内副本而非深度不可变，不抗管理员内存篡改。
3. 同一共享核心服务供 GUI/AI 展示；GUI 只提交意图并展示，不启动安装器/不删除。真实变更仍由宿主自己的窗口作最终确认。
4. 目录隔离已接入实验流程并有临时目录树测试；注册表键/值隔离也已接入，53 项通过，随机 HKCU 测试键覆盖 SZ/EXPAND_SZ/DWORD/QWORD/BINARY/MULTI_SZ 备份删除恢复、整键树恢复、原位置重装/值变化拒绝覆盖、测试前缀外拒绝；REG_NONE/REG_DWORD_BIG_ENDIAN 未单独往返测试，LINK/RESOURCE_LIST/未知类型不支持拒绝；备份不含/恢复 ACL、owner、security descriptor。仍未过真实 UAC/VM 验收；目录限制见 `docs/cleanup-design.md` 与实现：重复捕获+移动前比对非整树持锁，拒绝 reparse/硬链接/加密/稀疏等，未检测隐藏 ADS，不保留全部 NTFS 元数据。
5. Winget 执行路径已写入 `WingetInstallHost` 并接入宿主生产命令 `install-winget --id <exact-id> --version <exact-version> [--source <registered-source>]`。按用户最新澄清：任意已注册源（自定义/第三方）、多安装器、缺 SHA256 的包都可展示证据/风险并经用户确认，不再因非官方/多安装器/缺哈希硬拒；坏格式哈希/非法源名/非 HTTPS 仍拒绝。执行仍固定 exact id/version/source、不升级已装包、不传任意 installer-index/force/silent 等参数；来源元数据或 manifest 在确认后变化返回 PLAN_STALE。归因不匹配只 Unverified。GUI Winget 页执行入口目前固定 `--id --version` 只走默认 winget 源，自定义源仅宿主 CLI 可选；需接入 GUI 源选择。本机另以官方 Winget CLI 做了真实安装→卸载验收（选择 portable 包，无需 UAC；只读/安装结果/卸载后状态均核对），这是手工工具验收不是宿主生产入口验收；宿主仍未部署/UAC 实测，测试为 fake gateway。

6. 安装/升级不再逐个重写管理器：`UniGetUiService`/`UniGetUiSessionManager` 调用随包内置的官方 UniGetUI v2027.1.0 headless CLI，原版默认页已真实连接并显示管理器；GitHub 默认发布查询与仓库搜索使用官方 Octokit.NET 14，原版 GitHub 搜索菜单已真实联网只读验证。UniGetUI 服务层真实安装/单包升级已用全新便携 `jq` 验收通过（未升级其他软件；安装/升级由 UniGetUI/官方包管理器自行处理权限，不经过 BCU 宿主）；原版 UI 真实点击写操作及需 UAC 的管理器升级仍待验证；手写 GitHub raw HTTP 已完全删除，最新与 exact-tag 均走官方 Octokit.NET；exact-tag 因 SDK 不暴露 digest 而为 null，并在 Host 确认页如实警示。UniGetUI 的官方 `updates` 数组解析修复后，AI CLI 与 DSH MCP 真实调用 `unigetui-updates`/`unigetui-installed` 成功且无残留进程。方案 A 自签名开发包与脚本已构建、静态校验与包体全量 SHA256 读回通过；管理员真机安装/UAC/ACL/签名/卸载路径未验证，不在当前机器执行。

不要重复的坏模式：只因为评审/用户指出一个点就再加一个策略、项目或测试，却不接通端到端；不要将默认勾选规则当作删除授权；不要只报告测试数量来暗示完成；不要在未读上游已有功能时重造命名相似但语义更弱的界面。

最近的真实机器手工验收：用户授权后，用 Downloads 中某个有效签名、asInvoker 的官方安装器对其已装版本先以官方卸载器静默卸载，再以同版本官方安装器重装；卸载退出 0、安装目录/卸载注册项消失，重装退出 0、目录/注册项/进程和新盘点恢复。该过程是手工官方工具验收，不是新宿主/GUI 已自动完成；机器软件名/路径不写入 tracked 产品文档。
