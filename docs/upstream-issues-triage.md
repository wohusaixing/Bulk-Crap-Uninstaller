# 上游 issue triage 记录（供本 fork 后续选做）

快照日期：2026-12-31（Asia/Shanghai）

## 0. 目的与结论

- 本文件只做**上游 issue / PR 的只读筛选和优先级建议**，不是修复公告，也不声称任何问题已在本分支解决。
- 上游仓库已从个人仓库迁到组织：`BCUninstaller/Bulk-Crap-Uninstaller`（本 fork 的 `parent/source` 均指向它）。
- 上游 `master` HEAD：`30da609384c98ba6e35c6530129541ea4ff3970a`（2026-09-07，`README.md - reorder download links`）；本 fork 当时 HEAD：`4dec3fc8`。
- 当前真实快照：**170 个 open issues、39 个 open PRs**。讨论 #289 中社区用户 jasonulbright 贴出的“170 issues / 34 PRs”中 issue 数一致，但 PR 数已落后于当前快照；其“约 50 个可关闭、19 个可合并、若干 PR 有风险”等只是该用户个人 triage，**本次未逐项复验**，不应直接当合并结论。
- 与社区讨论 #289 的关系：维护者 Klocman 表示仍会看 PR、偏好“每个 PR 只做一件事、代码说得通且能运行”；也有维护者/用户担忧恶意或低质量贡献（如 XZ 类比）。因此本 fork 的原则是：**先本地复现、加回归测试、走自己的 CI；不向真实用户软件做未授权写操作；不把上游开放的 PR 当成已验收代码直接合并**。
- 本次没有对上游 issue 评论/打标签/关闭，也没有向上游提交 PR、合并 PR 或修改上游仓库；只把筛选结果记录在本分支。

## 1. 快照统计

- 来源：`gh issue list --repo BCUninstaller/Bulk-Crap-Uninstaller --state open --limit 1000`（内容含 170 个 issue 元数据），以及 `gh pr list --state open --limit 200`（39 个 PR 的标题/可合并状态）。
- 本地忽略目录留档：`artifacts/research/upstream-open-issues-2026-12-31.json`、`upstream-open-issues-titles.txt`、`upstream-open-prs-2026-12-31.txt`、`upstream-selected-issues-excerpts.txt`。这些是易变调研数据，不进 Git；本文的记录以快照日期为准。
- 标签分布（一个 issue 可多标签）：`bug` 21、`junk/app detection` 28、`automatization` 2、`enhancement` 34、`low priority` 22、`cant-reproduce` 11、`wontfix` 2、`invalid` 1、`help wanted` 2；**85 个 issue 没有任何标签**（需人工分诊）。
- 重要限制：以下内容大量来自**用户报告**，不是已经复现的根因。修复前必须拿到原始导出/最小复现，并证明不会引入新的误删或自动化回归。

## 2. 优先级口径

| 级别 | 含义 | 我们分支的处理建议 |
| --- | --- | --- |
| P0 · 安全/数据损失调查 | 误删目录/注册表、关闭无关程序、共享数据被删、错误高置信度清理 | 只做复现与防护测试；不凭猜测直接改删除范围；本分支旧直接清理已被安全模式门控，但仍要核对共享库、宿主候选与上游路径 |
| P1 · 安全、隐私、运行时支持 | 明文 HTTP 遥测、过期运行时、签名、防篡改/自检 | 与产品可信度直接相关；单独开分支评估，不和清理范围扩大混做 |
| P2 · 自动化正确性/可靠性 | CLI/退出码/交互卡住、Winget/Scoop/Chocolatey 解析、MSI 崩溃、选择状态、安装/升级/卸载委派 | 优先选有明确代码定位、可用单测/无特权 fixture 覆盖的；复用上游已有开放 PR 前先审查 |
| P3 · UX/长尾检测 | 深色主题、翻译、更多应用识别规则、低优先级增强 | 不先做；除非与主线直接相关或上游 PR 已接近可合并 |
| Deferred · 产品边界暂不采用 | 把删除授权持久化、全盘无目标自动清理等 | 当前安全合同不采用；只记录理由，避免以后“越做越危险” |

## 3. 与主线直接相关的候选

### 3.1 P0：安全/误删调查

| Issue | 摘要（用户报告/上游标签） | 与本分支的关系/建议 |
| --- | --- | --- |
| [#504](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/504) | 卸载 “Create MD5 check sums” 后，用户称 15GB PortableApps 文件夹被整体删除；协作者请求导出与实际复现，至今未见明确根因 | **最高优先级安全调查**。先找目录归属/父目录判断漏洞，补“绝不删除应用根/父目录、共享容器”回归；未复现前不能声称修复。对应社区提到的删除路径测试 PR 需先核实落在哪里 |
| [#727](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/727) | 卸载 Mentor Graphics CAMCAD Runtime 后，残留建议要清理半个 Windows 注册表（HKLM/Software/Classes 等），却标成高置信度 | 与宿主同会话清理/残留置信度直接相关；需按“注册表根/共享键保护 + 不默认勾选”削弱；须先有键级 fixture 与误删防护测试 |
| [#669](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/669) | 卸载无关小程序却要关闭 Firefox、Everything、NVIDIA、Discord 等几乎所有后台程序 | 检查本 fork 是否仍存在共享的自动结束进程逻辑；原版旧强制关闭入口应保持门控；新宿主不应自动结束无关进程；先补“只允许明确归属且用户确认”的测试 |
| [#794](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/794) | BCU 把一个普通 `softwares` 文件夹里的内容当成 Revo Uninstaller 安装（25GB），卸载时试图动整个软件文件夹 | 根因可能是卸载器/目录猜测错误；与“目录清理必须来自可信安装归属”一致。先复现识别链路，不贸然放宽目录扫描；纳入 #504 同一组防护测试 |
| [#734](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/734) | 用户报告深度清理后删掉大量无关注册表/应用受影响；协作者强调必须逐项核对列表，并要求提供具体导出 | 说明“仅靠备份/恢复提示不够，候选必须默认保守并明确不确定性”。检查我们宿主的默认勾选、共享键、恢复备份（注册表隔离）测试是否覆盖这类跨应用影响；不要把它当成已修复 |
| [#758](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/758) | 同时装 Blender 4.2/4.4，卸载 4.4 时共享的 `AppData\Roaming\Blender Foundation\Blender` 被当成单一残留删掉 | 与“另一版本仍使用则不得清理”的共享使用保护一致。用本 fork 的共享使用防护验证是否存在同类目录误判；若缺失则补多版本共享测试 |
| [#520](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/520) | 卸载名为 “Update” 的 MongoDB 程序时，Chrome/Office 更新器、Discord 自启等被标成高/极高置信度残留 | 通用名/Updater 伪阳性。上游已有开放 PR #1025 “Avoid matching leftovers by generic updater names”，先审查而非重复实现；我们的宿主候选也需共享名降置信度 |
| [#690](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/690) | 把符号链接识别成可执行程序，产生重复可卸载项 | 检查扫描器符号链接处理；本 fork 的清理路径已要求拒绝重解析点，但“识别为安装项”仍可能受上游 parser 影响；可做低风险检测修复 |
| [#699](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/699) | 卸载 Malwarebytes 时 Minecraft 被列为“Good confidence”残留 | 残留意向判定错误；和安全清理误删直接相关，需要复现数据/规则测试；不要只调低某应用特例 |
| [#724](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/724) | 卸载 ExpressVPN 后，JDownloader、Mozilla、Zotero、Office、Cloudflare 都被标 Good/Very good，理由只称“名称完美匹配”；ExpressVPN 自己反而 Bad | 命名匹配算法明显可疑；优先补“相似度/共享 token 不应高置信度”的单元测试；与 #520/#699 同组 |
| [#647](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/647) | “Clean Up Program Files Folder” 即使管理员也报权限/提示错误 | 原版旧清理入口已安全模式禁用；仍应确认该问题不会在宿主维护/卸载逻辑中复现；优先度低于数据损失项 |

**本组原则：** 先把以上当作“威胁模型/回归清单”，不是“待删列表”。任何默认勾选、清理根目录、注册表范围、共享目录、进程关闭的改动都必须同时有反面测试；旧原版清理入口继续保持安全模式门控。

### 3.2 P1：隐私、运行时、供应链

| Issue | 摘要 | 与本分支的关系/建议 |
| --- | --- | --- |
| [#1065](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/1065) | 统计、崩溃报告、评分通过明文 `http://...:7721` 发送；查询串含 Brotli+base64、稳定 `userId`（由 Windows SID、claims、网卡 MAC 派生） | **高优先级隐私/信任问题**，与我们的安装包、AI/审计定位冲突。先查本 fork 中是否仍启用这些遥测/崩溃上传及默认值；建议评估禁用/显式 opt-in/HTTPS/移除稳定硬件标识；不要偷偷上传本地软件清单 |
| [#1057](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/1057) | .NET 8 已于 2026-11-10 结束支持；当前 BCU 仍目标 `net8.0-windows10.0.18362.0`，安装器还会引导装 .NET 8 | 本 fork（原版/测试/宿主）也仍围绕 net8；需单独立项做 .NET 10 迁移（上游开放 PR #962 可评估）；同时更新 CI SDK、自包含宿主/发布说明、兼容测试，不能只改一行目标框架就宣称完成 |
| [#1031](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/1031) | 建议使用 SignPath Foundation 等免费开源代码签名，缓解签名缺失/过期带来的信任问题 | 与方案 A 计划一致（当前仅自签开发包）。正式分发前评估 SignPath/Certum；不把自签开发证书当生产签名。这是流程/供应链事项，不是简单源码修复 |
| [#923](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/923) | 希望启动时自检依赖文件是否缺失/不可读，以应对杀软误删随机 DLL | 与本 fork 的“宿主签名/路径/部署完整性”及安装包完整性可结合；评估启动时清单自检并给出修复建议，不做自动联网下载替换；优先级中 |
| [#813](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/813) | 安装器在已有更高 .NET 版本时仍安装旧运行时 | 与本 fork 当前 dev 安装器无关（我们的主程序仍框架依赖、宿主自包含）；做 .NET 10 迁移/正式安装器时一起处理，避免重复装旧运行时 |
| [#1013](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/1013) | 应用内更新体验：从 v6.2 被送到 GitHub 下 setup，安装器又询问安装路径，希望内置自更新 | 与本 fork 的 Octokit 发布检查、发布/CI 流程可关联；但自更新涉及签名、下载校验、管理员提升/替换主程序，不可简单自动执行；列为后续产品设计题 |

### 3.3 P2：自动化正确性与可靠性（更适合先做）

| Issue / 相关 PR | 摘要 | 建议 |
| --- | --- | --- |
| [#993](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/993) | `MsiTools.InitLookups` 在共享 MSI 组件时重复键崩溃；`ConcurrentDictionary` 不接受 null 值 | **较好的首个小修候选**：代码定位明确、可用共享组件 fixture 写无管理员单测；上游开放 PR 列表里未见直接修它的 PR（#992 标题提到 MsiTools 但 files API 只列 ChocolateyFactory/UninstallHandler，需核实） |
| [#994](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/994)、[#995](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/995) | ChocolateyFactory 漏掉最后/唯一包、重复键崩溃；UninstallerAutomatizer daemon 客户端断开后死循环/僵尸线程 | 适合 parser/进程 fixture 单测；上游 PR #992 声称修这些，但社区提醒可能编译不过，且实际 files 与标题不完全一致；**先审 PR #992，不要重复写或盲合** |
| [#978](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/978) + PR #999 | Scoop `install.json` 的 architecture（如 `64bit`）在 manifest 字典中缺键导致 `KeyNotFoundException` | 小修候选，上游已有开放 PR #999 “Fix Scoop architecture fallback”；先检查覆盖/测试再决定是否复用，避免重复 |
| [#971](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/971) | 用户报告 BCU 卸载 WinGet 安装的包持续失败，猜测用了 `--product-code` 而非 `--id` | 对我们很重要（我们也将 Winget/UniGetUI 作为重要路径），但根因需验证。检查本 fork 的 Winget 卸载归属/参数与上游共享代码；上游 PR #1027 仅改 `.github/workflows/winget.yml`，与标题不符，不可直接当修复 |
| [#948](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/948) + [#388](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/388) | 希望优先用包管理器（Winget/Scoop/Chocolatey）卸载，而不是厂商卸载器；Scoop persist 在厂商卸载后残留 | 与我们“安装/升级交给 UniGetUI/官方管理器”方向一致；但卸载仍应走安全确认；评估由宿主按可信归属委派官方包管理器卸载、保留 persist 语义；属于后续设计，不直接套旧 `UninstallString` 执行 |
| [#576](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/576)、[#579](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/579) | Autodesk 静默卸载卡用户提示；msiexec 占用 CPU“假活”绕过 stall 检查；维护者建议看 I/O 停滞而非固定超时 | 与我们宿主执行第三方卸载器/超时/不确定状态有关。可借鉴“无 I/O 停滞检测 + 不误杀长任务”的设计；需要真实/可控 fixture，不要在无把握时自动重试或强杀 |
| [#468](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/468)、[#781](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/781)、[#976](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/976) | 复选框/筛选后显示已选，但卸载时报 “No uninstaller selected” | 上游已有 PR #1022（筛选后修复选择）和 #1092（空格键卡住）等；先审现有 PR、补 UI 状态测试，避免重复；原版 GUI 仍是人类主界面，值得修 |
| [#1068](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/1068) | OBS “通过 Window/File 卸载”时冻结 | 旧 TargetWindow/文件选取卸载入口已被我们的安全模式禁用；先确认此路径在当前安全模式不可达（可作为已缓解记录），不把它当作新执行路径开发 |
| [#86](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/86) | 阻止系统重启后进度窗停止更新、卸载器停止运行 | 旧批量执行/进度架构问题；新宿主不直接复用旧执行，但自动化可靠性经验可记录；低优先 |
| [#1047](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/1047)、[#935](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/935) | 计划任务残留未纳入清理；希望“始终保留/防止卸载”应用 | 任务清理属于后续扩展类型（先补安全模型/备份/恢复和 VM 验收，不纳入近期）；“始终保留”与 AI 建议/保护清单方向相容，可做后续易用性增强 |

### 3.4 暂缓 / 与本分支安全边界冲突

| Issue | 内容 | 本分支立场 |
| --- | --- | --- |
| [#736](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/736) | 不做卸载也自动扫描/清理残留 | **暂不采用**。与本分支“仅在本次解锁/卸载后的同一宿主会话内重新扫描并单独确认”的产品决策冲突；更广的独立扫描会缺少原始上下文，风险高 |
| [#703](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/issues/703) | 关闭残留窗后仍保留可恢复的扫描列表 | 不保存“可写候选清单作为后续删除授权”；可以保存审计/报告只读副本，若未来要做必须重新扫描并在宿主确认，不能复活旧候选直接删 |
| 深色模式/翻译/UI 重设等（如 #228、#1012、#981、#1000 等） | 大量合法但与当前主线无直接关系的增强 | 不在当前优先队列；避免分散安全/自动化主线。翻译/UI 可作为上游独立贡献，不必搬进本 fork 主线 |
| 应用检测长尾（如 #560 WindowsApps、#716 Opera、#800 VMware、#949 Squirrel、#1033 Epic 等） | 补某软件/游戏识别规则 | 等具体需求或上游修复成熟再做；Squirrel/Electron 的开放 PR #1075 要特别注意残留范围风险（见下） |

## 4. 开放 PR：先复用审查，不要重复造/盲合

当前开放 PR 39 个。与上面候选项直接相关的（据标题/文件列表初筛，**均未审 diff、未编译、未合并**）：

- 清理安全/误删：`#1021` 保护另一已装版本使用的共享残留；`#1024` 把 Windows 目录排除出残留清理；`#1025` 避免通用 updater 名匹配残留；`#1019` 允许显示全部低置信度残留；`#1022` 筛选后选择状态；`#1063` 计划任务子文件夹扫描；`#1064` 跳过已列应用文件夹链接；`#1088` 忽略空白 ProgID；`#1075` Squirrel/Electron。
- 解析/崩溃/自动化：`#992`（Chocolatey/Automatizer）、`#999`（Scoop architecture）、`#1017`（WinGet 卸载命令带点参数）、`#1027`（标题 WinGet，但文件只有 `winget.yml`）、`#1071` 防止扫描卡在 helper 进程、`#1072` 启动检查缺失程序集、`#1090` 非英文系统 integrity 测试、`#1095` 缓存旧值、`#1092` 空行时空格卡复选框。
- 运行时/UI/工程：`#962` .NET 10/依赖/CI；`#1018` 保护正在使用的 .NET runtime；`#1020` .NET 8 Universal Uninstaller 空列表；`#1044`/`#1046`/`#1030` 等翻译类、`#1000`/`#1052` 等 UI/主题类（不在本表展开）。

**社区评论特别提醒、需要人工审查（未验证为事实，不能据此直接处置 PR）：**

- `#1075`（Detect Squirrel / Electron auto-updater apps）：社区称其可能把大量/全部 `%LocalAppData%` 当作残留；本次只读文件列表确认它改了 Squirrel 检测、`BulkUninstallTask`、`UninstallManager` 等 10 个文件。原则：任何会扩大残留发现面的 PR，必须先过“不默认勾选、不碰共享/父目录、不扩大清理根”的反面测试；在未审计前不合。
- `#992`：社区称“无法编译”；当前 API `mergeable=MERGEABLE` 但标题说 MsiTools/三项修复，而 files API 仅列 `ChocolateyFactory.cs`、`UninstallHandler.cs`；需实际构建+按 issue 验证。API mergeable 只是合并冲突状态，不是编译/测试通过。
- `#1027`：标题称修 WinGet 运行问题并稳定，但 files API 只有 `.github/workflows/winget.yml` 改动（32 加/17 删）；与标题不匹配且触及发布工作流；不要合并/复用，先让维护者核实。
- 其他 PR 数量/可合并状态随时间变化，以上只是 2026-12-31 快照；不要用“社区说 19 个安全”替代实际 CI。

## 5. 建议的后续顺序（等用户决定做哪些，不自动开修）

1. **先做安全复核与防误删回归**：#504/#727/#758/#794/#734/#520/#724 对应的数据保护测试和威胁模型；先确认本 fork 已门控的旧清理路径与宿主清理各自边界，不凭 issue 猜测删除行为。
2. **P1 安全/隐私**：#1065 明文 HTTP 遥测/稳定用户 ID（评估禁用或显式 opt-in 的方案，先不改用户设置/不发送数据）；#1057 .NET 10 迁移另开专题，参考 PR #962 但要全量构建/CI/宿主发布验证。
3. **P2 小修**：#993 MsiTools 共享组件崩溃；审 #992 后决定 #994/#995；审 #999 后决定 #978；审 #1017/#1027 与 #971；这些都能用单测或无特权 fixture 验证，适合先走本 fork CI。
4. **需要设计再动**：#948/#388 用官方包管理器卸载/清理 Scoop persist；#1047 计划任务残留；#1013 自更新；#923 启动完整性自检；都要先补安全边界/测试，避免把安装/清理范围无限扩大。
5. **不纳入当前队列**：#736 自动全盘扫描、#703 持久化待删候选、深色主题/翻译/大规模 UI 重设计。

## 6. 复核与刷新方式

```powershell
gh issue list --repo BCUninstaller/Bulk-Crap-Uninstaller --state open --limit 1000 --json number,title,labels,createdAt,updatedAt,url,body
gh pr list --repo BCUninstaller/Bulk-Crap-Uninstaller --state open --limit 200 --json number,title,author,mergeable,isDraft
gh issue view 504 --repo BCUninstaller/Bulk-Crap-Uninstaller --comments
gh pr view 1075 --repo BCUninstaller/Bulk-Crap-Uninstaller --json files
```

本记录的“建议优先级”是本 fork 的工程判断，不改写上游标签或时间线；上游 issue 的原文和后续评论可能更新，修复前重新打开对应链接核对。
