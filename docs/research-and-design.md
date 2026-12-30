# 调研与设计记录

日期：2026-12-30（Asia/Shanghai）

## 1. 用户目标与已确认范围

让 AI 能帮用户盘点本机软件、用证据说明哪些软件值得保留或移除、按授权安装/卸载，并在卸载后清理对应残留。第一版包括安装、卸载、残留清理；升级暂不实现。卸载与残留清理分别确认。安装可来自 winget、厂商官网或 GitHub Release 等相对可信来源，但每次都要展示具体来源并得到用户确认。

## 2. 已核实的上游事实

- 上游仓库：`BCUninstaller/Bulk-Crap-Uninstaller`，Apache-2.0，基线 `30da6093`（master，2026-09-07）；本项目的 fork 为 `wohusaixing/Bulk-Crap-Uninstaller`。
- 上游**已经有** `source/BCU-console/Program.cs`，不是“没有命令行”：
  - `list --format=json` / `export` 可输出应用清单（JSON 字段见 `ApplicationEntrySerializer`）。
  - `uninstall` 只接收 `.bcul` 过滤列表，支持 `/Q`、`/U`、`/V`、`/N`（dry-run）、`/J=<Level>`（残留清理）。
  - `/U` 官方帮助明确警告仅在充分测试后使用；`/J` 默认级别 `VeryGood`，但低置信度清理危险。
  - 其程序清单继承 `source/app.manifest` 的 `requireAdministrator`，因此上游 CLI 连只读清单也要求完整管理员令牌。
  - 上游 `BCU-console` 的卸载直接调用 `Delete()` 清理残留（见 `RunUninstall`），不会走图形界面 `JunkRemoveWindow` 中的注册表备份流程；且卸载任务中个别应用失败时，`RunUninstall` 的返回码仍是 0。这些是 AI 层不能直接照搬 `/J` 和“看退出码即成功”的原因。
- 上游 `UninstallTools` 是可复用的核心：盘点工厂、卸载任务、`JunkManager.FindJunk`。图形界面的残留窗口会先备份非文件类残留，再删除；文件由 `FileSystemJunk.Delete` 送入回收站，注册表项由 `RegistryKeyJunk.Delete` 直接删除。
- 上游当前构建：本机通过 Visual Studio 18 的完整 MSBuild 成功构建 `BCU-console`（`/restore`，Release，AnyCPU）；仅用 `dotnet build` 失败于 `MSB4803`，因为 `UninstallTools` 含 COM 引用。官方 CI 同样使用完整 MSBuild。

证据链接：

- [BCU-console 源码](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/blob/master/source/BCU-console/Program.cs)
- [上游项目结构](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/tree/master/source)
- [BCU 使用手册/命令行](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/blob/master/doc/BCU_manual.html)
- [官方 CI 构建方式](https://github.com/BCUninstaller/Bulk-Crap-Uninstaller/blob/master/.github/workflows/ci.yaml)

## 3. 替代方案与选型

- **winget（Windows 包管理器）**：Windows 11 已内置；本机确有 `v1.30.320`。最合适承担安装/升级的底层。其本机 `list`/`install` 帮助没有 JSON 输出开关，所以 AI 层需要结构化封装，而不是把原始中文表直接交给模型当事实。
- **BCUninstaller**：开源、Apache-2.0，强在 Windows 原生应用的卸载、残留扫描、置信度和既有卸载适配。继续采用它并在 fork 加 AI 层，符合用户偏好；不需要替换。
- **Devolutions UniGetUI**：MIT，官方仓库 `Devolutions/UniGetUI`，多包管理器 GUI，适合作为“人用的图形软件商店/更新面板”，可作为后续独立推荐，但不代替 BCU 的残留清理；其仓库未发现官方 AI/MCP 接口证据。
- **结论**：不重写卸载器，也不把安装塞入 BCU 核心。新增独立的通用 agent 接口层，组合 `UninstallTools`（盘点/卸载/残余扫描）与 winget/经核实的安装包（安装）。先把关键动作做成机器可读、可计划、可审计的原语；AI 的判断策略留在模型/用户侧。

## 4. 第一版接口方向（实现合同见后续小节）

- 一个本地可执行程序（agent 接口层），本身以普通用户权限做只读操作；真正修改系统时再按需触发管理员授权，而不是让整个 AI 常驻管理员。
- 同时提供 JSON CLI 与标准 MCP 入口；不绑定厂商。AI 只调用概念操作，不直接拼 shell。
- 计划与执行分离：
  1. `inventory`/搜索给出只读候选与证据；
  2. `plan` 固化具体目标、版本/路径/哈希/指纹与风险；
  3. 用户看到计划并确认后，`apply` 才执行；过期或目标已变化的计划必须拒绝。
  4. 卸载的 apply 不隐式删除残留；之后单独 `cleanup` 计划并再次确认。
- 不信任名称匹配：目标必须唯一，优先用安装记录/包 ID/路径等稳定标识，并保留快照指纹；重扫发现不一致就停下。
- 结果必须机器可读：成功、未匹配、歧义、部分失败、权限不足、取消、计划过期分开表达；不能把 stderr 中文文本当唯一结果。
- 清理审计：清理前生成备份目录，逐项记录备份位置和删除结果；文件走回收站。失败项不静默忽略。
- 安装计划至少包含：来源类型、包 ID 或精确下载 URL、发布者/项目、版本、哈希或数字签名验证结果、安装范围/参数、是否需要管理员。winget 安装不强制静默；未验证的安装包不能进入 apply。

## 5. 环境观察（易变事实，只作当日记录，禁止硬编码）

- 2026-12-30：核对时先区分了代理客户端的本地控制 HTTP 接口与其子进程提供的实际数据代理；控制接口不是 HTTP/SOCKS 数据代理。具体进程、端口仅记在带时间的本地运行记录，不写入 tracked 文档。
- 同日发现用户级 Git 全局配置中留有失效的代理设置，未修改它。克隆 fork 时从当前 WinINET 设置读取可用代理，仅对该条 `git clone` 命令用临时 `-c` 覆盖，克隆成功；本地仓库未写入代理配置或端口。
- 结论是规则而非端口：每次联网先核对当前系统/进程/协议事实；使用临时、可验证的传输覆盖；不改全局配置，不把当日端口写进代码或 `AGENTS.md`。

## 6. 独立评审后的路线修正（2026-12-30）

原始原型曾加入 `ApplyService`、提权状态的 `PlanExecutor`、`CleanupEngine` 和 `ElevatedWorkerMain`。独立评审（`.git/testagent/review.md`）对执行原型给出 3 个 Blocker：B-01 worker 将同用户可写 plan/result/artifact 当成批准内容，校验与启动间有 TOCTOU；B-02 未限定路径启动 winget/msiexec/regedit 可被用户可写目录或 cwd 劫持；B-03 清理仅把被卸载目标当“已安装全集”，上游防共享目录误删保护失效。另有卸载成功证据不足、清理重装误删、扫描丢派生字段、扫描弹窗破坏 MCP、提前签发未签名风险、只查最终重定向、备份路径丢失等 Major。

决定：**删除全部执行/提权/清理入口，第一版当前交付改为只读盘点与预览计划。** `BCU-agent` 不包含 `apply`、`plan cleanup`、`apply_plan` 或任何安装器/卸载器启动；`inspect` 不接受未签名风险；预览计划的风险接受不写入 artifact。MCP 工具从 12 个降为 9 个并加入 required schema/JSON 工具级参数错误测试。用户最终要的安装/卸载/清理没有取消，只是需要另行设计受保护执行边界和清理上下文，通过评审后才可重新加入。新的实际合同在 `docs/agent-interface.md`。
