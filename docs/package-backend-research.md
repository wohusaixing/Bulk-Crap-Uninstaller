# 安装/升级后端评估：优先复用 UniGetUI 等开源项目

最后更新：2026-12-31（Asia/Shanghai）

## 1. 结论

不再把 Winget/Scoop/Chocolatey 等包管理器逐个重写成 BCU 自己的解析器和执行器。安装与升级优先复用成熟开源项目：

1. **主选：UniGetUI 官方 headless + `uniget` CLI/IPC，作为隐藏聚合后端。** 它已经统一驱动 WinGet、Scoop、Chocolatey、PowerShell、npm、pip、dotnet-tool 等大量包管理器，并返回结构化 JSON。
2. **不直接 fork 整个 UniGetUI GUI 当主界面。** 该仓库 MIT 许可、代码量大（两套 UI solution、100 余项目、SDK 10），直接改造整个 GUI 做第二个产品会再次偏离“原版 BCU 主界面”的方向。只有在 CLI/IPC 缺能力时，才做小的可上游合并的 fork/补丁。
3. **BCU 自己保留的部分**：原版 BCU 列表/筛选/属性 UI、受保护卸载/升级确认、结果/审计/备份恢复；以及隐藏宿主的部署体验，不再让最终用户手工部署。
4. **官方直连仍作为轻量后备**：Winget 官方 CLI/COM API、Scoop 官方 CLI。但不再为它们分别维护整套自定义解析和包操作实现。

## 2. 官方资料

- [WinGet 官方文档（Microsoft Learn）](https://learn.microsoft.com/en-us/windows/package-manager/winget/)：WinGet 是 Windows Package Manager 服务的官方客户端，负责发现、安装、升级、卸载和配置应用；某些安装器在非管理员运行时由 WinGet 请求提升。
- [WinGet 官方仓库](https://github.com/microsoft/winget-cli)：包含 CLI、PowerShell 模块和 COM API。
- [Scoop 官方仓库](https://github.com/ScoopInstaller/Scoop)：Windows 用户级包管理器；BCU 不应把用户可写的 Scoop 脚本塞进管理员宿主执行，而应让 Scoop 在用户上下文用自己的官方命令完成操作。
- [UniGetUI 官方仓库](https://github.com/Devolutions/UniGetUI)：MIT 许可；Windows 优先的多包管理器 GUI，官方定位是已安装 CLI 包管理器的前端。
- [UniGetUI CLI 文档](https://github.com/Devolutions/UniGetUI/blob/main/docs/CLI.md)、[IPC 文档](https://github.com/Devolutions/UniGetUI/blob/main/docs/IPC.md)、[包管理器配置文档](https://github.com/Devolutions/UniGetUI/blob/main/docs/PACKAGE_MANAGERS.md)。

## 3. UniGetUI 源码级与实测评估

### 3.1 仓库观察（2026-12-31）

- 官方 `Devolutions/UniGetUI` `main`：提交 `b4120db`（2026-12-16，标题涉及 Azure Artifacts 与 PowerShell 5.x 限定的 NuGet V2 feeds）；LICENSE 为 MIT，Copyright (c) 2025 Martí Climent。
- 项目结构模块化：`src` 下有 `UniGetUI.PackageEngine.Managers.*`（WinGet、Scoop、Chocolatey、PowerShell、npm、pip、dotnet 等）、`UniGetUI.Interface.IpcApi`、`UniGetUI.Tui`、`UniGetUI.CliLauncher`、`UniGetUI.Avalonia` 等。
- 有两套 UI solution：`UniGetUI.Windows.slnx`、`UniGetUI.Avalonia.slnx`；`global.json` 要求 .NET SDK 10.0.403。Windows 版含 WinUI/WinAppSDK 依赖，完整构建与维护成本高。
- 包管理器代码与 Core/Icons/Settings 等有较多项目依赖，不是单个轻量库；但 CLI/IPC 已经把统一自动化面暴露出来，适合作为外部进程后端。
- 官方最新 release 查询到 `v2027.1.0`（2026-12-09）；`UniGetUI.x64.zip` 约 60 MB，解压含 `UniGetUI.exe`、`uniget.exe`、`pinget.exe`、运行时与第三方声明。

### 3.2 本机只读实测（官方 release 便携包，headless）

在忽略目录解压官方 `UniGetUI.x64.zip`，以 `UniGetUI.exe --headless` 启动，只执行只读 CLI；没有运行 install/upgrade/uninstall：

- `uniget.exe status`：success，`running=true`，transport `named-pipe`，version `2027.1.0`；
- `uniget.exe app status`：success，`headless=true`、`windowAvailable=false`、`canQuit=true`；无窗口即可自动化；
- `uniget.exe manager list`：返回 JSON，包含每个管理器的 enabled/ready、可执行路径、能力位、健康状态；已识别并启用当前可用的 Winget、PowerShell、npm、pip、dotnet-tool 等，Scoop/Chocolatey 因未安装而 disabled；
- `uniget.exe package installed --manager winget`：success，返回结构化数组（name/id/version/newVersion/source/manager/isUpgradable 等）；
- `uniget.exe package updates --manager winget`：success，返回结构化更新数组；
- `uniget.exe package search --manager winget --query ... --max-results 3`：success，返回结构化搜索结果；
- `uniget.exe app quit`：success，headless 进程正常退出。

### 3.3 官方 CLI 的关键能力

CLI 文档（2026 CLI redesign）公开了：

- 包查询：`package search`、`package details`、`package versions`、`package installed`、`package updates`；
- 变更：`package install`、`package uninstall`、`package update-all`、`package update-manager`；
- 操作：`operation wait --id ...`，异步返回 operation id；
- 管理器：`manager list`、`manager enable/disable`、`manager reload`、`manager maintenance/action` 等；
- 安装参数含 `--manager --id --source --version --scope --elevated true|false --interactive --skip-hash --wait` 等；卸载/升级同样按稳定 manager id 操作；
- 默认 named pipe IPC；`--headless` 无窗口运行；`app quit` 可关停。

这说明：

1. **UniGetUI 可以直接作为我们安装/升级页的后端**，用结构化 JSON 渲染到原版 BCU 的对话框，不必自己解析 Winget/Scoop 表格。
2. 代价是用户机器上必须安装/存在 UniGetUI 可执行进程与所需包管理器；它本身是 GUI-first，`uniget`/`UniGetUI.exe` 必须成套保留，不能只复制单个 launcher。
3. 它的是本地 IPC，设计用于本地自动化，不是远程服务；若采用需管理随 BCU 启动/退出或独立安装的生命周期。

## 4. 接入形态选择

### 4.1 推荐：便携 UniGetUI 作为隐藏聚合后端，随 BCU 一起交付

- 我们的安装器把官方 UniGetUI 便携包放在自己的应用目录（保留其 LICENSE/THIRD-PARTY-NOTICES），对用户不显示 UniGetUI 窗口/托盘。
- 原版 BCU 的“安装与升级…”对话框通过 `uniget.exe` 调用本地 headless/IPC 服务获取包列表、搜索、详情、可更新项，并用官方 `package install/uninstall/update-manager` 执行；BCU 只负责展示、确认、错误提示。
- 对当前已有自定义 Winget 对话框：逐步改成 UniGetUI 后端的展示层；旧的 `WingetService`/自定义解析只在 UniGetUI 不可用时作为后备，后续评估后删除，避免两套真源。
- 对尚未安装的包管理器（例如 Scoop）：UniGetUI 管理器列表显示 disabled；BCU 可提供“安装/启用 Scoop”的入口或让用户用官方方式安装，不在 BCU 里重写 Scoop。
- 优点：立刻获得 WinGet、Scoop、Chocolatey、npm、pip、PowerShell、dotnet-tool 等安装/升级/卸载的统一能力；不用自己持续追各包管理器输出格式；MIT 可再分发。
- 风险/待验证：60 MB 级依赖体积；是否会在 `%LOCALAPPDATA%`/便携目录写数据；首次启动初始化时间；各包管理器本身缺失时的交互；以及**安全边界**——包管理器/UniGetUI 自己可能请求提升，这部分动作不再经过我们原有的单一管理员宿主，需要明确接受或单独约束（例如只允许用户在当前会话中主动确认后执行）。

### 4.2 备选：直接调用各官方包管理器

- Winget：官方 CLI/COM API；
- Scoop：官方 CLI，用户上下文；
- Chocolatey：官方 CLI，仅安装后再启用；
- 需要自己处理输出/版本差异，但依赖最少。

### 4.3 不推荐：fork 整个 UniGetUI 作为新的主应用

- 会变成另一个新的 GUI 产品，再次偏离用户期望的原版 BCU 主界面；
- 代码体量大、SDK/UI 依赖重、上游更新快，我们维护不过来；
- 只在发现 UniGetUI CLI/IPC 缺少必要能力时，才在独立 fork 中做小而集中的改动并尽量上游贡献。

## 5. 对方案 A（隐藏宿主 + 一体安装包）的更新含义

目标用户流程仍是：

1. 安装一次 BCU；
2. 在原始 BCU 主界面查看、筛选软件，点安装/更新/卸载；
3. 必要的 Windows UAC 提示由系统显示；用户在确认框确认；
4. 完成后显示真实结果。

建议安装包最终包含：

- 原版 `BCUninstaller.exe`（普通权限主界面，中文界面沿用原版本地化）；
- 已签名隐藏宿主 `bcu-agent-host.exe` 及受保护目录/ACL（BCU 自己少量保留的受保护能力）；
- 便携 UniGetUI（MIT，隐藏 headless 聚合后端）及官方 notice 文件；
- 卸载器、签名、版本升级策略。

签名仍是分发前提：开发/VM 阶段可用自签测试证书，正式分发走 SignPath Foundation（若符合资格）或 Certum Open Source 等受信任证书；安装器把宿主/组件部署和管理自动化，不要求最终用户手工配 ACL。

## 6. 下一步工作

1. 写一个 UniGetUI 后端适配层（仅调用官方 `uniget.exe`，结构化 JSON，不复制包管理器代码），先用只读 `status/search/installed/updates` 验证；
2. 把原版“安装与升级…”对话框迁移到该后端，保留 BCU 的确认/错误展示；
3. 设计随 BCU 的 UniGetUI 生命周期、许可声明、缺失包管理器的提示与安全边界；
4. 做 Plan A 的一体安装/卸载脚本或安装器（开发环境先自签，正式签名可替换）；
5. 在一次性 VM 做真实安装/升级/卸载验收，之后再考虑是否还需要保留自定义 Winget/Scoop 代码。

## 7. GitHub 软件搜索与发布查询：改用 Octokit.net

用户进一步明确：GitHub 软件搜索/发布查询也不要自己从头写网络访问、分页、限流和资产解析，优先用成熟开源项目。

### 7.1 选型

- **官方 .NET SDK：[Octokit.net](https://github.com/octokit/octokit.net)**（MIT，GitHub 官方维护）。提供 `GitHubClient`、仓库 Search、`Repository.Release`（获取 release、按 tag、资产列表）等类型化 API；文档：[Working with Releases](https://octokitnet.readthedocs.io/en/latest/releases/)。
- **可选辅助：GitHub CLI（`gh`）** 的 `gh search` / `gh release view --json ...` 可直接输出结构化 JSON，适合本机已登录/已安装 `gh` 的场景；但它是外部 CLI 且依赖用户登录状态，因此不作为普通用户的唯一依赖。
- **Velopack 等更新框架**（如集成）解决的是“应用自身如何自动更新”，不能查询任意已安装软件的 GitHub 发布，因此不替代 Octokit；只有需要给 BCU 自身做自动更新时再评估。

### 7.2 接入原则

1. **更新来源优先级**：Winget/Scoop/Chocolatey 等已经能管理的包，更新信息来自 UniGetUI/官方包管理器；不要再用 GitHub 搜索去猜。GitHub 只处理明确映射到 `owner/repo` 的条目（应用元数据明确给出的仓库根；不根据名称/发布者猜）。
2. **替换自写 REST 客户端**：新建的查询走 Octokit.net 的类型化客户端（仓库搜索、releases/latest 或按 tag、assets 列表/image/download URL/digest 若模型暴露）；逐步淘汰 `GitHubUpdateService` 中手写 `HttpClient`、分页/错误/限流解析。现有已通过测试的版本比较/映射策略可保留为纯逻辑，不重复造 GitHub SDK。
3. **认证与限流**：支持可选 GitHub token（Octokit `GitHubClient` 的 credentials）提高速率限制；未登录时如实显示公共 API 限流/不可用，不伪装成功。不要写死 token，也不把 token 放日志/结果文件。仓库搜索和发布检查结果可短时缓存，避免每次打开都打网络。
4. **下载/升级**：GitHub 资产下载、哈希/Authenticode 校验、暂存和执行仍由原定的安全路径负责（宿主或受控流程）；Octokit 只用于查询/获取受信任的发布元数据和资产 URL。如果 UniGetUI 已支持某应用安装/升级，优先用它的官方后端。
5. **验收**：用 Octokit 的 fake/接口或注入 HTTP 验证仓库搜索、release、asset、rate-limit/网络错误；不真实安装或升级软件。若迁移期间旧 `GitHubUpdateService` 仍被现有对话框使用，先新增 Octokit 适配层替换查询，再删除旧客户端，避免长期两套。

## 8. 本轮实施状态（2026-12-31）

- Shared 已新增 `UniGetUiService.cs`（固定 allowlist 参数、JSON 读取、安装/按管理器升级后回读核验）和 `UniGetUiSessionManager.cs`（自动启动/复用/仅结束自有 headless 进程）；原版“安装与升级…”默认页已切到 UniGetUI 聚合后端，保留旧两页。父代理实际打开原版对话框，看到“UniGetUI 2027.1.0 已就绪（已启动内置 headless 会话）”与真实 `manager list`；关闭后自启进程退出。尚未真实执行 install/update，未部署完整安装包。
- 新增 `packaging/fetch-unigetui.ps1`：固定官方 UniGetUI `v2027.1.0`，SHA256 校验（`c5cba7e3435b7204f54b36b6a2149b14e6a4297d37eb0fab4f8081d908b30b5c`），解压到开发输出临时目录并附带 MIT LICENSE/THIRD-PARTY-NOTICES；正式一体安装器仍在后续。
- Shared 已新增 `GitHubOctokit.cs`；`GitHubUpdateService` 生产默认最新 Release 查询改用 Octokit.NET 14.0.0，仓库搜索服务带输入校验/超时/中文限流错误/5 分钟缓存；旧手写 raw HTTP 仍保留给注入测试与 exact-tag 升级 digest，后续完成迁移后删除。已用 Octokit 真实只读查询 `octokit/octokit.net` 最新发布与搜索成功。
