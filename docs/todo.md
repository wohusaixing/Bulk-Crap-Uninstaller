# BCU-agent 主线待办（恢复上下文/暂停期间的工作队列）

最后更新：2026-12-31（Asia/Shanghai）

用户已确认的路线，按优先级排序。恢复上下文先读 `project-state.md`，再用本清单推进。**每轮必须对照这里的主线交付物，不许只做细枝末节或堆无关测试。**

## 方向纠正（2026-12-31，最高优先级）：融入原版 BCU，而不是独立工作台

- 用户明确指出：期望在原来的 Bulk Crap Uninstaller 上改造，当前独立 `BCU-agent.Gui` 看起来像“自己重新造了个软件”。用户选择方向：**融入原版 BCU（推荐）**。
- 产品外壳改为原版 `source/BulkCrapUninstaller`：保留主窗口、列表、筛选、主题和原有交互；新安全能力以原版菜单/工具/对话框形式接入。原版仍是默认启动的主程序。
- `BCU-agent.Gui` 仅保留为过渡原型，不再扩展新功能；已有 `Shared`、`Host`、CLI/MCP 继续复用。
- 先做原版 UI 接入评估与首个垂直切片（受保护卸载所选软件：只提交宿主严格意图，不在原版进程内卸载），并列出原版直接卸载/清理入口的迁移清单；随后逐步把安装、升级、清理、结果/审计/恢复迁入原版。
- 安全合同不变：真实变更只走受保护宿主；原版原有直接卸载/清理入口在迁移完成前仍存在，必须如实标注，不能宣称原版已全部安全化。

> 进度（2026-12-31）：**Phase 1 已落地并构建**：共享 `HostLaunchPolicy`/`HostReadiness` 移到 `BCU-agent.Shared`；原版 `BulkCrapUninstaller` 主窗口顶部新增“安全工具→受保护卸载所选软件…”，列表右键新增“受保护卸载（安全模式）…”，宿主/选择状态只读展示。点击只从原版单选条目生成 `app-...` 身份并 runas 提交 `uninstall --app-id`，未就绪/多选/受保护/无效/UAC 取消均不启动、不回退旧卸载。独立复跑全套 **178 项通过**；原版 `BCUninstaller.exe` 已构建。**未验收**：原版清单仍 `requireAdministrator`，直接启动会请求 UAC，尚未看到实际主窗；旧卸载/清理/注册表写入入口仍在，原版还未安全化/降权。迁移评估见 `docs/original-bcu-integration.md`。

> 进度（2026-12-31，**安全模式 + 降权 + 卸载改接**）：已完成并独立验收：`OriginalBcuSafetyMode` 强制开启、不可由设置/命令行/环境关闭；原版自有 `app.manifest` 为 `asInvoker`、共享清单和受保护宿主仍 `requireAdministrator`；父代理在非提权状态独立启动 `BCUninstaller.exe`，无 UAC/`consent.exe`，原版中文界面/列表/扫描正常，状态栏显示“安全模式：已开启（旧版直接写入已禁用）”。普通/静默/右键/双击/MSI 普通卸载统一调用 `RequestProtectedUninstall()` 只提交宿主严格意图，不再调用 `AppUninstaller.RunUninstall`/`UninstallUsingMsi`；静默入口改为统一受保护卸载，不再承诺静默。旧直接清理、注册表删除/改名、禁自启、开机启动管理器（含 `/startupmanager`）、TargetWindow、从目录卸载、外部命令、Regedit、`run`、取得所有权、`.bat/.ps1` 卸载脚本导出、旧系统工具与自卸载均在 UI/handler/核心层 fail-closed；旧源码暂保留但不可达。全套 **187 项通过**；实际展开基本操作/高级操作/MSI 子菜单/文件/工具/帮助并用 UIA 核对启用状态。原版内安装、升级、清理确认、结果/审计/恢复入口尚未迁入；宿主仍未部署，受保护动作未真机执行。

> 进度（2026-12-31，**原版内原生对话框**）：已完成并独立构建/测试，全套 **208 项通过**。原版“安全工具”现新增三项：
> - **检查所选应用更新（只读）…**：`AppUpdateDialog`，对当前单选应用查 GitHub 发布与 Scoop 本地清单；资产下拉；仅满足版本/资产/仓库/宿主条件时经严格 `upgrade-github` 意图提交宿主。Scoop 仅只读检查，不提供实际升级按钮。无映射不联网、不猜。
> - **安装与升级…**：`InstallUpgradeDialog`，含“已验证安装包”（HTTPS/来源/可选 SHA256、只下载检验/预览/受保护安装）和“Winget 安装/卸载/显式升级”（任意已注册源、只读搜索、精确版本预览及多安装器/缺哈希风险、显式目标版本）。所有变更只提交严格宿主高阶意图；宿主未就绪禁用。
> - **结果、审计与恢复…**：`HostCenterDialog`，显示宿主状态/结果投影/历史、只读审计与备份显示副本，经严格宿主命令导出审计/列出备份/恢复所选可恢复备份；UAC 取消不重试，旧结果不当作新请求完成。
> 三个对话框均为原版主窗口 owned 原生对话框，中文、200% DPI 已按整行修复并**实际从原版菜单打开截图验收**（更新、安装/Winget 两页、宿主结果）。原版截图位于忽略目录 `artifacts/ui-review/original-final-*.png`。仍未完成/无真实验收：宿主未部署，受保护动作均禁用尚未真实 UAC/安装/卸载/升级/恢复；Scoop 实际升级未实现；原版没有独立残留清理菜单，清理仍只在受保护宿主自身同会话内单独确认，由宿主自有审阅窗处理，原版只展示结果；旧直接写源码仍保留在多层门控后待最终删除。

> 进度（2026-12-31，**UniGetUI 聚合后端 + Octokit**）：按用户确认方向接入官方开源项目，不再重写包管理器与 GitHub 网络层。
> - `BCU-agent.Shared` 新增 `UniGetUiService.cs` / `UniGetUiSessionManager.cs`：固定白名单参数调用内置官方 `uniget.exe`，读取 status/manager list/installed/updates/search；安装 `package install --manager --id [--version/--source/--scope] --wait true`，按管理器升级全部更新 `package update-manager --manager --wait true --timeout 3600`；写入后必须回读核验，区分 Verified/Unverified/Failed；不调用 uninstall、不传 `--skip-hash/--force/--interactive/--elevated`，不经过 shell；不自动重启/清理/重试。会话管理器自动启动内置 `UniGetUI.exe --headless`，复用已有会话，只结束本次自启进程树。
> - 原版“安装与升级…”对话框默认第一页改为 **“UniGetUI 安装与升级（推荐）”**，保留原有“已验证安装包”和“Winget 安装 / 卸载 / 显式升级”两页；新页显示管理器就绪状态、只读搜索/查更新、确认后安装所选包/升级该管理器全部可用更新，并明确由 UniGetUI/官方包管理器执行、不经过 BCU 受保护宿主、可能触发 UAC。父代理实际从原版打开该页，确认自动启动内置 headless 会话，状态显示 **UniGetUI 2027.1.0 已就绪**，并真实显示 `manager list`（Winget/npm/pip/dotnet-tool 等已启用，Chocolatey/msstore 未启用）；关闭对话框后自启进程干净退出。截图见 `artifacts/ui-review/original-unigetui-backend-connected.png`。未真实执行 install/update（只用 fake 验证状态机与参数），真实只读 `uniget status/manager list/installed/updates/search` 已通过。
> - 新增 `packaging/fetch-unigetui.ps1`：固定官方 `v2027.1.0`、校验 SHA256 后解压并附带 MIT LICENSE/第三方声明；当前开发产物临时放在忽略的 `bin/Release/AnyCPU/unigetui`，正式安装器尚未完成。
> - GitHub：Shared 新增 `GitHubOctokit.cs`，使用官方开源 SDK **Octokit.NET 14.0.0** 作为生产只读最新 Release 查询与仓库搜索；保留网关测试，默认构造使用 Octokit；原手写 raw HTTP 只为旧注入测试和 exact-tag 升级（digest）暂留。实际只读用 Octokit 查询了 `octokit/octokit.net` 最新发布与仓库搜索成功；未安装/升级。
> - 全套 **242 项通过**（原 208 + UniGetUI 27 + Octokit 7）。

> 进度（2026-12-31，**原版 GitHub 搜索界面 + 自签名开发安装包**；**注：本段安装包为初步构建，随后经独立安全审查全面加固并被最终包替换；最终事实见下一进度块**）：
> - 原版“安全工具”新增 **GitHub 仓库搜索（Octokit，只读）…**（`GitHubSearchDialog` + `GitHubSearchUiSupport`）：关键词/10·20·30 条上限、只读异步搜索、ListView 结果与完整详情（仓库/描述/规范 URL/语言/Stars/最近更新）、仅对校验通过的 `https://github.com/<owner>/<repo>` 启用打开/复制；空/控制字符/超长查询不发请求，关闭取消迟到结果，200% DPI 整行布局通过。父代理实际从原版菜单打开并输入 `obsidian`，真实 Octokit 返回 10/约 113574 条匹配；选中第一项显示完整描述、URL、Stars、更新时间和启用的打开/复制按钮；截图 `artifacts/ui-review/original-github-search-live.png`、`original-github-search-selected.png`。真实浏览器打开/写系统剪贴板未执行（仅注入委托测试）。全套 **268 通过，0 失败，0 跳过**。
> - 方案 A 自签名开发版一体安装包已生成：`packaging/build-dev-installer.ps1`、`dev-install.ps1`、`dev-uninstall.ps1`、`DEV_INSTALLER.md`；产物 `artifacts/installer/BCU-Agent-Dev`（385.0 MB，758 文件）与 `BCU-Agent-Dev.zip`（151,089,239 bytes，SHA256 `a2d8edf48391149c6373fff332e3e1635717512aeb154fce77e13b1001b226e1`）。安装器自动部署用户可写的原版+内置 UniGetUI 到 `%LOCALAPPDATA%\Programs\BCU Agent\app`、自包含 x64 宿主与受保护卸载脚本到 `%ProgramFiles%\BCU Agent\host`/`uninstall.ps1`、数据/审计到 `%ProgramData%\BCU Agent`；创建本机自签测试证书并加入 Root/TrustedPublisher、签名宿主+主程序、严格 ACL/owner、快捷方式和 HKLM 卸载项；失败回滚、升级旧宿主备份；卸载默认保留审计/隔离备份且只移除 marker 记录的测试证书。父代理独立复核清单 754 条全部 SHA256 匹配、host 与发布 528/528 文件相对路径和哈希一致、无嵌套重复、ZIP 758 条目与目录一致、sidecar 匹配、打包 exe/dll 与最新构建一致；PS7/PS5.1 AST 0 错误；Windows PowerShell 5.1 非管理员实际运行 install/uninstall 均立即中文提示并 exit 1，无系统改动。**未运行管理员安装/卸载**，真实 UAC、证书信任、signtool/WinVerifyTrust、icacls/ACL、宿主启动、快捷方式与“应用和功能”路径仍需一次性 VM/授权测试机实测；正式分发仍需替换为 SignPath/Certum 等受信任证书。

> 进度（2026-12-31，**Octokit 全量替换 + AI UniGetUI 只读工具 + 安装包安全加固**）：
> - GitHub：`GitHubUpdateService` 删除所有手写 HTTP/JSON 客户端、`Func<HttpClient>` 注入与 raw exact-tag 分支，最新与 exact-tag 均走 `OctokitGitHubGateway`（exact 用 `Repository.Release.Get(owner,repo,tag)`，tag 严格匹配，失败统一映射）；手写 raw 仅测试/精确摘要路径彻底消失。Octokit 14 不暴露 publisher digest，exact-tag 资产 `DigestSha256=null`，Host 仍强制下载后实际 SHA256/大小/有效 Authenticode 并如实警示“无发布者摘要”。真实只读 smoke：`octokit/octokit.net` latest/exact `v14.0.0` 成功；`git-for-windows/git` exact 映射 14 个资产，全部 digest null；未下载/执行/安装。新增离线 Octokit transport 测试 4 项。
> - AI CLI/MCP：新增严格只读 `unigetui-list-managers/search/updates/installed`（别名 `unigetui-managers`）与 MCP `unigetui_list_managers/search/updates/installed`；旧 9 工具保持，DSH 实测共 13 个只读工具，新 4 个 `readOnlyHint=true/destructive=false`、无写工具、源码无 InstallAsync/UpgradeManagerAsync/Process.Start。真实 CLI 与 DSH MCP 调用成功：管理器列表（14 项，Winget 等可用）、真实 Winget 搜索（3 条）、可更新列表与已安装列表；每次只读后自启 headless 干净退出。修复既有 `UniGetUiService.GetUpdatesAsync` 误读 `packages` 的 bug（官方返回 `updates` 数组），严格解析并加真实形状回归，原版安装升级对话框的可更新查询同步修复；真实 AI 查询未执行任何安装、升级、卸载或清理。
> - Host ACL 守卫：包装代理与父代理发现 `HostRuntimeGuard.EnsureOnlyTrustedWriters` 将 `Modify/FullControl` 复合位 OR 入掩码，会把合法 `Users:ReadAndExecute+Synchronize` 误判为写权限；已改为仅原子写位，新增 `HostDeploymentGuardTests` 2 项（RX 不写/Modify FullControl 检出）。完整重建原版 BCU、CLI、Tests 与自包含 x64 host-publish，全套 **301 通过，0 失败，0 跳过**。
> - 安装包独立只读安全审查发现并修复：预植 marker 诱导删任意机器根证书（先递归校验已有目录 owner/DACL/reparse，拒绝普通用户可预植 DataRoot/HostParent，证书只按 My 实际私钥/主体/代码签名 EKU 身份复用/清理）；`icacls /grant:r` 不清旧显式 ACE（改为 .NET 对每对象重建仅 SYSTEM/Administrators(+Users RX for host) 的全新受保护 DACL 并逐对象读回，marker/audit 同样覆盖；卸载器固定当前用户预期路径/快捷方式、删除证书前校验 Subject 并复验）；32 位 PowerShell 装错 Program Files（强制 64 位进程/OS，脚本不自提权；ARP `UninstallString` 经固定路径 `-Verb RunAs` 自提权）；signtool PATH 回退（只从受保护 Program Files 的 Windows Kits x64 找且 Microsoft 有效签名）；升级失败混合版本（旧 app/host/卸载脚本/注册表/marker 快照回滚+原子 marker）；证书删除不吞错（逐 store 复验、失败残留警示/记录 pending、手工命令）；桌面/开始菜单与旧备份清理顺序、卸载可重试、证书复用剩余 >30 天等。
> - 最终产物：`artifacts/installer/BCU-Agent-Dev` 385.0 MB/758 文件（754 payload）；`BCU-Agent-Dev.zip` **151,089,239 bytes，144.1 MB，SHA256 `a2d8edf48391149c6373fff332e3e1635717512aeb154fce77e13b1001b226e1`**（sidecar 匹配）。父代理独立复核：manifest 754 条全量哈希匹配、host-publish 528/528 文件路径与哈希一致、无嵌套重复、ZIP 758 条目与目录一致且无反斜杠、安装脚本与源码一致、BOM 正确、打包 exe/dll 与最终构建一致。`build-dev-installer.ps1` 现在无论是否 `-SkipBuild` 都先由固定 SHA256 官方归档重建 87 文件干净 UniGetUI 并拒绝 `Settings`/运行态缓存（实测真实 headless 运行会写入本机 Settings，曾从临时包发现并清除）；最终包 `unigetui` 无 Settings、87 文件、ZIP 无运行缓存。PS7/PS5.1 AST 0 错误，静态 harness 两版本各 63 项 ALL PASS；Windows PowerShell 5.1 非管理员实际运行最终 install/uninstall 均 exit 1 且仅打印权限提示，无系统改动。
> - **仍未验证**：管理员真实安装/卸载、UAC/ARP `-Verb RunAs`、Set-Acl/SetOwner 写全新 DACL 及宿主真实启动守卫、自签证书生成/signtool/WinVerifyTrust、失败回滚与自删真实进程锁定路径、Shell 快捷方式；**真实 UniGetUI install/update/uninstall 写操作**；目标机 .NET 8 Desktop Runtime；正式受信任签名。旧初步包 hash 不再作为交付；当前机器未安装、未导入测试证书。

> 进度（2026-12-31，**UniGetUI 单包精确升级 + 真实低风险写验收**）：
> - 原版 UniGetUI 页移除“升级该管理器的全部更新”按钮/handler，改为“可升级项”下拉 + “升级所选更新（单包）…”：只列当前管理器、`IsUpgradable` 且目标 `NewVersion` 可校验的项；不自动选择；二次确认展示单包 `当前→目标` 与风险；取消不调用；成功后按回读 `RemainingUpdates` 重建，Failed 保留旧列表。服务新增 `UpdatePackageAsync` 固定参数 `package update --manager <id> --id <pkg> --wait true`（不传 version/source/scope/force/interactive/elevated），显式命令失败→Failed，超时/不明确→Unverified 且不重试，成功后双回读（安装版本必须等于目标新版本、目标必须不在刷新后的 `updates` 列表）才 Verified。旧 `UpdateManagerAsync` 标为 LEGACY，仅保留服务兼容测试，原版 UI 无任何批量入口或调用。
> - 父代理真实低风险验收（直接调用 Shared 服务 + 内置官方 headless；只操作全新的便携 `jqlang.jq`，不动其他已装软件）：`InstallAsync` 安装 `jq 1.8.1` 回读 Verified；更新检查得到 `jq 1.8.1→1.8.2`（总 27 项）；`UpdatePackageAsync(..., "1.8.2")` 回读 **Verified**，`jq` 升至 1.8.2、目标不再可升级，`remaining=26` 且 jq 不在其中；前后其他 Winget 包版本差异为 **0**。随后官方 `winget uninstall --id jqlang.jq --exact` 成功，官方与全新 UniGetUI 会话均恢复基线 **199 已安装 / 26 可更新 / 无 jq**，无 `jq.exe`、WinGet links、包目录或 headless 残留。此前另一次真实 `InstallAsync` 安装最新 `jq 1.8.2` 也回读 Verified、其他包零变化；该次也由官方 Winget 清理。日志见忽略目录 `artifacts/ui-review/real-unigetui-install-latest.log`、`real-unigetui-upgrade-smoke.log`。
> - 用户提醒清理 Winget 在 C 盘产生的临时缓存：已删除本次测试相关的 `%TEMP%\WinGet`（临时源/清单缓存）、`%TEMP%\Microsoft.PackageManagement`、项目测试遗留 `bcu-*-tests`/`bcu-scoop*` 空目录，以及 `DesktopAppInstaller\LocalState\DiagOutputDir` 中 14:30–14:35 本次测试产生的 36 个诊断日志（0.85 MB）；未动 Winget 已安装包、安装源正式状态或用户其他文件。`bin\Release\AnyCPU\unigetui\Settings` 等 UniGetUI 运行态由打包脚本从固定官方归档重建时清除；最终 bundle 内 `unigetui` 为 87 文件干净包、无 `Settings`。
> - 代理另实际从原版菜单打开“安装与升级…”并点击“检查可用更新（只读）”，真实显示 26 个可核对目标版本的可升级项且未选目标时升级按钮禁用；截图 `artifacts/ui-review/original-unigetui-single-upgrade.png`、`original-unigetui-single-upgrade-updates.png`。**原版 UI 上的真实升级点击仍未执行**（真实写验收走同一 Shared 服务方法；UI 写状态机由 fake runner 测试覆盖），需 UAC/重启的管理器升级也未验证。
> - 全套 **310 通过，0 失败，0 跳过**（+9 单包升级服务/UI 测试）。完整重建后重新生成最终包：`BCU-Agent-Dev.zip` **151,089,239 bytes，144.1 MB，SHA256 `a2d8edf48391149c6373fff332e3e1635717512aeb154fce77e13b1001b226e1`**（sidecar 一致）；目录 758 文件（754 payload），host-publish 528、app/unigetui=87 干净官方文件；打包 exe/dll 与最终重建一致。

> 进度（2026-12-31，**GitHub Actions 自动编译测试 + GitHub Release 预发布**）：
> - 用户要求用 GitHub CI 自动编译/测试并生成可执行文件。新增 `.github/workflows/bcu-agent-ci.yml`：`windows-2022` 上还原并用完整 MSBuild 构建原版 BCU→Tests→CLI；测试前用 `Set-DisplayResolution -Width 1920 -Height 1080 -Force` 将托管 runner 从默认 1024×768 提升并校验实际 1920×1080；跑全套 **310 通过，0 失败**；发布自包含 x64 宿主；运行 `build-dev-installer.ps1 -SkipBuild`（内部从固定官方归档重建 87 文件干净 UniGetUI）生成 758 文件（754 payload）开发安装包并上传 ZIP/SHA256/README 与 TRX artifacts（保留 14 天）。Actions 均按仓库既有 SHA 固定；构建 job `contents: read`。
> - 首次云端 run `52918214822`（commit 65e14e3b）309 通过/1 失败：`MainForm_UsesChineseListViewAndWrappedDetails_WithoutShowingWindow` 因 1024×768 屏幕把 1080 最小宽度钳制到 1022；没有降低断言，而是在 workflow 设置真实 1920×1080 桌面后 run `52918759334`（commit 1c5cafab）全绿、artifact 成功上传。随后新增 tag 发布 job（`publish-release`，仅 tag `v*-agent-dev*`，权限 `contents: write + actions: read`）：下载同 run artifact、校验 SHA256 sidecar、`gh release create --prerelease --verify-tag` 直接附加下载文件。
> - 第一次 tag `v6.3.0-agent-dev.1` 的构建/测试全绿，但发布 job 因 `upload-artifact` 解包保留仓库相对路径而找不到扁平文件；已修复为 `find` 定位并校验，推送新 tag **`v6.3.0-agent-dev.2`**（commit `e4a3372e`）。run **`52921599359`** 全绿：构建 job 310 测试通过，发布 job 下载并校验成功，生成预发布 **https://github.com/wohusaixing/Bulk-Crap-Uninstaller/releases/tag/v6.3.0-agent-dev.2**。Release assets 可直接下载：`BCU-Agent-Dev.zip`（151,088,801 bytes，GitHub asset digest `sha256:a6cac731cae346acc436e94bfb779f22d16410550ea5c0aed9087e4d887d3737`）、`BCU-Agent-Dev.zip.sha256`（已下载复核为同一 hash）、`DEV_INSTALLER.md`。CI 日志 `CI_BUILT_ZIP_SHA256` 与 sidecar、GitHub digest 三者一致；cloud bundle 检查：758 文件/754 payload/unigetui 87。master run `52921586733` 也全绿；原有上游 `CI` 同时全绿。构建日志仅有 Node.js 20 actions 强制 Node 24 的 deprecation warning，不影响结果。
> - 注意：本地忽略目录产物 hash `a2d8edf48391149c6373fff332e3e1635717512aeb154fce77e13b1001b226e1`（151,089,239 bytes）与 CI 产物 `a6cac731…`（151,088,801 bytes）因编译器/zip 时间戳略有差异，源码一致；对外直接分发以 GitHub Release 资产为准。两者均仍为自签名开发预发布，管理员安装/UAC/ACL/签名信任/卸载自测及原版 UI 真实点击升级仍未验证。

## P0 已交付的基础（仅作背景）

- [x] 只读盘点、搜索、证据、预览 CLI/MCP（DSH 9 工具）。
- [x] 共享核心库、薄 CLI、普通权限 WinForms GUI（可启动、自包含便携包）。
- [x] 实验宿主：卸载、签名文件安装、Winget 安装（任意注册源/多安装器/缺哈希展示风险）；同会话文件/目录/注册表候选审阅隔离；65 项测试通过。
- [x] 真实手工验收：Winget 安装→卸载 portable 包、Downloads 中无 UAC 安装器卸载→重装。
- [x] 代码已提交推送个人 fork（`9410979f`、`090a3f29`；范围更新 `59c96545` 待确认推送完成）。

> 未交付：宿主未在管理员保护目录部署，真实 UAC/ACL/窗口交互未验收；不能在真机上把新宿主的自动化当作已可用。

> 界面重做（2026-12-31）：人类普通权限 GUI 完成中文化与布局整改：集中中文文案与状态映射、四个主中文页签（宿主页含结果与审计两个子页签）、TableLayoutPanel/GroupBox 分区、标准 ListView 四列与可换行只读详情、可拖动分割、显式 DPI 尺寸；修复顶部按钮换行重叠、列表行截断与详情截断。实际截图复核后进一步加宽列表名称/版本列，并让禁用执行按钮保留动作名（“受保护卸载…/受保护安装…/受保护 Winget 卸载…”等），未就绪状态单独显示。全套 171 项测试通过；独立启动并截取四个页签，中文、分区与选中详情正常。极端长名称仍按标准列表省略号显示（完整值在右侧详情）；动态共享/宿主原始摘要仍可能为英文；尚未真人逐项交互验收。

## P1 用户指定先做：结构化结果 → GUI 结果/状态/审计/恢复

> 进度（2026-12-31）：P1 第1–5项已在代码层落地并有单测（结果投影、GUI结果/状态、受保护审计导出、备份列表/恢复命令与GUI入口；全套74项通过）。宿主仍未部署，真实 UAC/窗口/结果文件/恢复未验收；不能因代码完成就宣称真机可用。

### 1. 结构化结果通道

- [ ] 在共享核心定义版本化的宿主结果信封：attempt/action ID、动作类型、开始/结束时间、终态（Verified/Unverified/Failed/Partial/Cancelled/Rejected/Unsupported）、摘要、非敏感事实、清理逐项结果/隔离 ID、错误分类。
- [ ] 宿主在受保护审计写权威事件；另原子写一份普通用户可读的**展示用结果投影**（本地用户目录，明确不是批准/不可伪造证据）。避免把敏感路径/参数默认暴露；Winget 命令只存必要证据。
- [ ] 崩溃/异常退出留下可识别未完成结果，下次读取显示 interrupted/unknown，不伪造成功。
- [ ] 结果文件轮转/大小上限/并发会话隔离；单次动作只对应一份结果，不让旧结果当成新完成。
- [ ] 单元验证：成功/失败/取消/异常、写入中断、旧结果不被误读；实际宿主未部署故不能做真实进程结果验收。

### 2. GUI 结果页面

- [ ] GUI 增加结果/历史页：读取普通用户结果投影，显示状态、时间、动作、简述、清理逐项结果与隔离 ID；明确“展示投影，不是授权”。
- [ ] GUI 发起受保护动作后进入“已请求/等待宿主/完成或未知”的状态；不能假装 ShellExecute 返回就等于成功。
- [ ] 当结果为 Unverified/Failed 时展示原因与下一步建议（查看审计/重试需重新确认），不提供把结果转成执行计划的按钮。
- [ ] GUI 仅展示已部署且签名有效宿主的动作按钮；未部署状态清晰。

### 3. 宿主运行状态

- [ ] 定义 GUI 能观察的无权限状态（如结果/请求状态文件与宿主独占锁的只读投影）；不要求普通用户访问管理员保护目录。
- [ ] 展示空闲、运行中（有宿主请求/心跳）、成功、失败、取消、未知；宿主崩溃超时不能永久“运行中”。
- [ ] 并发时说明已有宿主动作，不允许多次点击排队。
- [ ] 运行状态是展示信息，不能成为执行许可或替代真实锁。

### 4. 受保护审计查看

- [ ] 宿主新增受限只读导出（高阶命令，例如 `host-audit --limit N` 或 GUI 请求）：仅返回宿主正常写入的脱敏事件字段，不让 GUI/普通进程直接写审计或指定任意输出路径越界。
- [ ] 审计页显示事件时间、动作类型、attempt、终态、失败/清理结果；敏感路径/命令参数按策略截断或本地显示。
- [ ] 导出为普通用户可读副本时明确“只读展示副本可能被本机用户改写，权威审计仍在受保护目录”；或通过宿主只读查询，不落可写权限。
- [ ] 审计读取失败/截断/缺字段要显示未知，不假装完整。

### 5. 备份恢复 UI 与命令

- [ ] 宿主命令 `host-list-backups` / `host-restore --id <quarantineId>`（命名可统一）：仅接受宿主自己的隔离 ID，不接受任意路径/注册表路径；UI 显示备份类型、原目标、摘要、时间、状态。
- [ ] 恢复前打开宿主自有确认窗，说明将恢复到哪里、会否覆盖；原路径已有数据时拒绝，不自动覆盖重装软件的新文件/新值。
- [ ] 文件/目录按已验证恢复方法；注册表按已有全类型恢复方法。恢复后核对身份、写单独审计/结果；恢复失败保留备份不改原目标。
- [ ] GUI “备份与恢复”页列出可恢复隔离记录并允许请求宿主恢复；加载状态受限时说明未找到或无法读取。
- [ ] 测试：列表、确认、取消、原位置占用拒绝、成功恢复、失败保留；真实宿主 UAC 仍未验收。

## P2 Winget 补全

> 进度（2026-12-31）：Winget 卸载、共享源/manifest/list 解析、GUI 任意注册源选择、多安装器/缺哈希证据展示、Winget 卸载按钮，以及**显式 Winget 升级**（精确目标版本、当前→目标确认、确认后复核、升级后 Winget+BCU 版本双核验、GUI 目标版本入口）均已落地并有单测（全套90项通过）。升级不允许自动 latest、不隐式触发、不自动清理/重启。Scoop/官网/GitHub 升级与更大安装卸载覆盖尚未实现；宿主仍未部署，真实 UAC/Winget 生产路径未验收。

- [ ] 宿主 `uninstall-winget`：仅已安装精确包、显示来源/版本/发布者/风险，用户确认后调用可信 Winget 卸载；卸载后 `winget list` + 新鲜盘点确认包消失，否则 Unverified；不动依赖/不强制清理/不自动升级。
- [ ] GUI Winget 页允许选择任意已注册源（加载 source list），执行意图传 `--source`；自定义/多安装器/缺哈希风险在 GUI 预览中结构化显示，不要求去命令行。
- [ ] GUI 多安装器证据展示：每个安装器类型/架构/scope/URL/哈希/缺失风险，说明 Winget 默认选择的不确定性；不传任意 installer-index 参数。
- [ ] Winget 升级（见 P4）：显式识别已装旧版本、选择目标版本、确认、执行后核对新旧版本；与安装拒绝已装包的规则分开。
- [ ] fake gateway 测试与必要的真实只读输出核对；未部署宿主前不跑真实 `winget install/uninstall` 生产路径。

## P3 同会话清理增强

> 进度（2026-12-31）：硬保护语义已落地（Blocked/CanUserSelect/宿主预检）。清理健壮性新增 Windows FindFirstStreamW 检测隐藏备用数据流：普通文件捕获、目录树每个文件及目录本身都拒绝非默认 `::$DATA` 流，枚举失败不猜；随机 HKCU 测试键验证 REG_NONE 与 REG_DWORD_BIG_ENDIAN 原始类型/字节往返，REG_RESOURCE_LIST/未知类型仍拒绝且不删。全套109项通过；仍未真实 UI/UAC/清理验收，目录竞态/EFS/ACL/元数据及注册表 LINK/RESOURCE_LIST 未支持，ACL 不备份恢复。

- [ ] 细化候选保护状态：警告但可显式选择（低置信度） vs 结构/共享保护必须禁止；不再一个 bool 混用。共享/仍用/占用等保护不能靠用户勾选绕过。
- [ ] 清理审阅窗可测试视图模型；默认勾选/不勾/Unsupported 禁用/警告后调整；真人或 CUA 验收待可交互时做。
- [ ] 目录：缩小捕获与重命名间竞态（句柄/持锁/原子 rename 方案研究/原型）；隐藏 ADS 检测；明确恢复元数据范围；不能可靠备份的类别拒绝。
- [ ] 注册表：补 REG_NONE / REG_DWORD_BIG_ENDIAN 往返；LINK/RESOURCE_LIST 等要么保真支持要么明确拒绝；ACL/owner 是否恢复需设计，不能假定默认继承等于原权限。
- [ ] 继续对照上游 `JunkRemoveWindow`、`FileSystemJunk`、`Registry*Junk` 与 scanner 候选语义，不重造劣势规则。

## P4 安装/卸载覆盖范围 + 升级（新纳入范围）

> 进度（2026-12-31）：卸载覆盖新增 SdbInst、受限 WindowsFeature、直接 EXE 的 InstallShield/Unknown，以及**受限 StoreApp/MSIX**（上游 Comment 全包名严格校验、排除系统/保护/Windows目录，进程内 Windows PackageManager.RemovePackageAsync，无 PowerShell/Helper；不开放清理；API成功仍只按新鲜盘点消失判 Verified）。新增测试后全套117项通过。Steam/Oculus/Chocolatey/PowerShell/SimpleDelete、Scoop/官网/GitHub 升级仍未实现；StoreApp 真实 API 未调用/UAC未验收，本机当前无 StoreApp 缓存可验证真实包名。
>
> 更新：GitHub Release **只读更新检查**已实现并接入 GUI（仅 AboutUrl/InstallSource 明确 GitHub repo 根，不猜；官方 releases/latest API；UpToDate/UpdateAvailable/Unknown；资产只展示；无下载/无执行/无 token；不真实外网 smoke）。全套125项通过。GitHub 下载/验签/升级执行仍未实现，Scoop/官网升级未实现。
>
> 更新2（2026-12-31）：GitHub **显式升级宿主路径**已实现并经标准输出独立复跑135项通过：精确 `upgrade-github --app-id --repo --tag --asset`，新鲜盘点映射同一仓库/版本可升级，GitHub tag release 查询、draft/prerelease拒绝、唯一 .msi/.exe GitHub资产、可选 digest 与实际 SHA256/大小/有效签名核对、保护暂存区、自有权重确认、确认后复核、固定 WindowsInstallerLauncher 执行、升级后唯一匹配目标版本才 Verified；无 digest 但有效签名可继续并警示。GUI 仅加了严格启动策略，尚无实际按钮/自动带入；未真实联网下载/执行/UAC。
>
> 更新3：GUI Installed software 页已接入只读 GitHub 检查后的资产选择与“Start protected GitHub upgrade…”按钮；仅 UpdateAvailable、repo/版本/资产严格匹配、宿主已部署签名有效时可用，只提交严格 `upgrade-github` UAC 高阶意图，不直接下载/执行。全套139项通过；仍未真实GUI/UAC/联网升级验收。
>
> 更新4（2026-12-31）：Scoop **只读更新检查**已实现并接入 GUI（默认/注入/SCOOP根，仅从 InstallLocation `<root>\apps\<app>` 明确映射，读取 current manifest/install/version 与指定桶或唯一匹配桶 manifest；多桶冲突/缺清单/坏JSON/非法版本/逃逸 Unknown；不调用 scoop/PowerShell/不写文件/不联网）。全套164项通过。Scoop 实际升级执行未实现且未在真实 Scoop 安装上验证；本机未安装 Scoop，测试全临时fixture。

### 安装/卸载范围

- [ ] 盘点上游 `UninstallTools` 支持的卸载器类型/适配器、BCU GUI 实际能卸载的软件类型，列出目标支持矩阵。
- [ ] 逐步实现受保护宿主的类型化卸载适配器：更多直接 EXE/InstallShield/SdbInst 等；MSIX/Store/AppX、Winget 管理的包通过对应可信机制；不把原始 `UninstallString` 交 shell 执行。
- [ ] 每种适配器有证据/风险展示、身份预检、更新后核实、失败不假成功；不支持时说明原因，不静默退回任意命令。
- [ ] 安装来源：已支持 HTTPS 有效签名 `.msi/.exe` 与 Winget；研究/实现 MSIX/APPX、Scoop 安装、更多官网/GitHub Release 安装方式。本地文件安装待讨论（关系不大）。

### 升级（用户确认纳入）

- [ ] 定义显式升级模型：先新鲜盘点当前安装版本/身份/来源，再查候选新版本与来源；用户看到当前→目标版本、来源、哈希/签名/风险并确认；安装后核验新旧版本与身份。普通安装路径仍不能隐式触发升级。
- [ ] Winget 升级：可信 Winget 查询可用升级，固定目标包 ID/源/目标版本，明确用户确认，核对升级后版本；任意注册源政策复用。已装包可升级但非自动/静默。
- [ ] Scoop 升级：检测 Scoop 应用/桶/版本证据，通过可信 Scoop 机制升级，记录来源并确认结果；注意 Scoop 条目识别与上游 `ScoopFactory` 的关系。
- [ ] 官网软件升级：对明确来源映射的应用查询官方发布信息/下载更新，验证官方 HTTPS/签名主体/哈希，再执行并核对；无可靠来源映射不猜 URL、不自动下载。
- [ ] GitHub 软件升级：需要已核实的仓库映射与 GitHub Release 资产；核对发布者/资产名/签名/摘要、版本比较与预发布策略，不能任取仓库。支持检查更新与确认后下载升级；无映射不自动猜。
- [ ] 每个升级来源均重新确认、失败/不确定返回 Unverified，不提供“一键全部升级”绕过逐项确认（除非用户后续明确要求并重新设计）。

## P5 下一阶段（用户暂缓）

- [ ] 延迟清理：重启后安全重建/固定上下文、重装/变化拒绝、完整性状态设计；不存可写候选清单当删除授权。
- [ ] 打包部署：方案 A 自签名开发版一体安装包（原版主界面 + 自包含宿主 + 干净官方 UniGetUI + 受保护卸载脚本）已经独立安全审查加固并只读验收（最终 SHA256 `a2d8edf48391149c6373fff332e3e1635717512aeb154fce77e13b1001b226e1`）；**未实际安装/UAC 验收**。下一步在一次性 VM/授权测试机真实安装→启动原版确认宿主就绪→签名/ACL/卸载验证→再替换正式受信任证书与自动更新。

## 每轮检查问题（必须回答）

1. 本轮改动让用户实际可完成哪件之前做不到的事，或清除了哪条主线阻塞？
2. 是否写入了真正的业务路径（生产 Program/GUI/宿主）而不是孤立类型/测试？
3. 是否仍遵守只读入口、GUI 普通权限、唯一 UAC 宿主确认与核验边界？
4. 哪些只编译/单测，哪些真实手工验证过，哪些仍未验收？不能把前者说成后者。
