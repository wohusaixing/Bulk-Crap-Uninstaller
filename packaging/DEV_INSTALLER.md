# BCU Agent 自签名开发版一体安装包

> **警告：仅限开发/测试，不得作为正式安装包分发给普通用户。**
>
> 本安装包使用**自签名开发测试证书**，并会把该测试证书加入本机的
> `LocalMachine\Root` 和 `LocalMachine\TrustedPublisher` 信任存储。这意味着本机将信任由该测试私钥签名的代码。
> 只能在**一次性虚拟机（VM）**或你明确拥有并授权用于测试的电脑上运行。
> 不要在生产经营机、日常主力机或他人的电脑上运行，也不要把测试根证书或自签私钥带出测试环境。
> 正式分发必须改为受信任的正式代码签名（例如 SignPath Foundation 或 Certum Open Source 代码签名证书），届时替换签名步骤和证书信任策略；自签根绝不能被静默安装到普通用户电脑。

## 1. 这个包解决什么

它是方案 A 的**开发阶段部署载体**：把当前构建的原版 BCUninstaller、便携官方 UniGetUI 后端和自包含 x64 受保护宿主打成一个可离线传播的目录/ZIP，并提供管理员安装与卸载脚本。

- 原版 BCUninstaller（框架依赖 .NET 8 Desktop Runtime）+ 上游运行依赖/资源 + 官方便携 UniGetUI（含 MIT `LICENSE` 与 `THIRD-PARTY-NOTICES.txt`）。
- `bcu-agent-host` 自包含 x64 发布（含运行时），安装到受保护目录。
- 自签名测试代码证书的创建、信任、签名、记录与卸载清理。
- `Program Files\BCU Agent\host` 与 `ProgramData\BCU Agent` 的 owner/ACL 收紧，与宿主启动守卫对齐。

这一步**只解决了开发自签打包与部署脚本**，并没有在本机执行安装、UAC、证书导入、`icacls`、`signtool` 或真实软件安装/升级。首次运行必须在 VM/授权测试机验证，详见第 8 节。

## 2. 构建安装包

在普通（非管理员）PowerShell 中运行，输出只写入 `artifacts\installer`；构建脚本本身不签名、不提权、不写系统目录。

```powershell
# 推荐：复用已经构建并验证过的现有输出，不改源码、不并行构建
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\packaging\build-dev-installer.ps1 -SkipBuild
```

输出：

- 目录：`artifacts\installer\BCU-Agent-Dev\`
- ZIP：`artifacts\installer\BCU-Agent-Dev.zip`
- ZIP 校验：`artifacts\installer\BCU-Agent-Dev.zip.sha256`
- 清单：包内 `bundle-manifest.tsv`，记录 `payload\` 下每个文件的 SHA256；安装前会逐项校验。

不加 `-SkipBuild` 时，构建脚本会：

1. 找到完整 Visual Studio 的 `MSBuild.exe`（优先 `vswhere`），用完整 MSBuild 构建 `BulkCrapUninstaller.csproj`（Release/AnyCPU）；**不能用普通 `dotnet build` 代替**，因为 `UninstallTools` 含 COM 引用。
2. 若 `bin\Release\AnyCPU\unigetui` 缺失，运行 `packaging\fetch-unigetui.ps1` 获取固定版本官方 UniGetUI。
3. 执行宿主还原与自包含发布：
   - `dotnet restore source\BCU-agent.Host\BCU-agent.Host.csproj -r win-x64 -p:SelfContained=true -p:Platform=x64`
   - 完整 VS MSBuild `BCU-agent.Host.csproj /t:Publish /p:Configuration=Release /p:Platform=x64 /p:RuntimeIdentifier=win-x64 /p:SelfContained=true /p:PublishDir=<artifacts\dev-installer\host-publish>\`
4. 任何构建或打包校验失败都明确报错退出，不生成“看似成功”的残缺包。

> 当前轮次的打包工作只执行了 `-SkipBuild`；默认重建路径的脚本已实现，但未在本轮重新执行整套构建。

### payload 选材

- `payload\app`：显式 allowlist 复制 `BCUninstaller.exe/.dll/.deps.json/.runtimeconfig.json`、`BCU-agent.Shared`、`Octokit` 及上游必需依赖、`Resources`、`runtimes`、本地化卫星目录，以及完整 `unigetui\`。明确排除 `testhost*`、`MSTest*`、`Microsoft.Test*`、`Microsoft.VisualStudio*`、`BCU-agent.Tests*`、`bcu-agent*.exe/dll`、`*.pdb`、`BCUninstaller.settings/log`、`CertCache.xml`、`InfoCache.xml` 等测试或运行时残留。
- `payload\host`：`artifacts\dev-installer\host-publish` 下全部自包含文件，根下 `bcu-agent-host.exe`。
- `install.ps1` / `uninstall.ps1` / `README.txt`：分别是 `packaging\dev-install.ps1`、`dev-uninstall.ps1`、本文档的副本。

## 3. 在一次性 VM / 授权测试机安装

前置条件：

- Windows 10/11 x64，管理员账户可触发 UAC；建议使用 **Windows PowerShell 5.1**（脚本兼容 5.1 语法，也已按 PowerShell 7 可运行的写法编写，但本轮只在 AST 层面验证）。
- 目标机有 .NET 8 **Desktop Runtime**（主程序为框架依赖构建；自包含宿主不需要额外运行时）。
- 目标机已安装或准备好 UniGetUI 将使用的官方包管理器（例如 Winget/npm/pip 等）；未启用的管理器不会因为安装 BCU 而自动启用。
- 使用你打算长期使用的那个用户桌面启动提升的 PowerShell（不要在“其他管理员账户”下安装后却从原用户启动；`LOCALAPPDATA` 和开始菜单属于执行安装的当前用户配置）。

步骤：

1. 把 `BCU-Agent-Dev.zip` 复制到 VM 并解压（或复制整个 `BCU-Agent-Dev` 目录）。
2. 在解压目录空白处按住 Shift 右键，选择“在此处打开 PowerShell 窗口”，或从开始菜单打开 Windows PowerShell 并 `cd` 到该目录。
3. 运行（会弹 UAC；只在测试机确认）：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

   如需同时创建桌面快捷方式（默认**只**创建开始菜单快捷方式）：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -DesktopShortcut
   ```

4. 安装脚本会校验管理员身份与 payload 完整性 → 生成/复用测试证书并导入本机信任 → 部署文件 → 签名最终 exe → 收紧 ACL → 创建开始菜单快捷方式与卸载项 → 写入受保护 marker → 只读验证签名/数据目录。
5. 安装完成后，从开始菜单启动 **“BCU Agent 开发版”**。脚本本身**不会启动** BCU，也不会自动发起 UAC 或执行安装/卸载。

第一次运行前可先确认 ZIP：

```powershell
Get-FileHash .\BCU-Agent-Dev.zip -Algorithm SHA256
Get-Content .\BCU-Agent-Dev.zip.sha256
```

脚本检测到非管理员时会输出中文提示并退出。不要用普通权限强行运行。

## 4. 安装位置

| 内容 | 位置 | 说明 |
| --- | --- | --- |
| 主程序 + UniGetUI | `%LOCALAPPDATA%\Programs\BCU Agent\app`（运行时解析 `LocalApplicationData`） | 普通用户可写，BCUninstaller 可保存便携设置，UniGetUI 可读写自己的数据；**不装到 Program Files** |
| 卸载脚本 | `%ProgramFiles%\BCU Agent\uninstall.ps1`（运行时解析，随宿主父目录一起收紧 ACL） | **管理员受保护目录**中的脚本，可由应用列表卸载项或管理员 PowerShell 调用；绝不放到用户可写的 LocalAppData |
| 受保护宿主 | `%ProgramFiles%\BCU Agent\host`（运行时解析 `ProgramFiles`） | 宿主 exe 为根下 `bcu-agent-host.exe`，全部自包含文件直接复制 |
| 数据/审计 | `%ProgramData%\BCU Agent`，含 `audit\` | 宿主启动前已创建；默认卸载保留审计/隔离备份 |
| 安装 marker | `%ProgramData%\BCU Agent\dev-install.json` | 受管理员保护；记录测试证书 thumbprint、安装路径、快捷方式和卸载项位置；**不**放在普通用户可写目录来决定信任 |
| 开始菜单快捷方式 | 当前用户 `Programs\BCU Agent 开发版.lnk` | 指向已安装的 `app\BCUninstaller.exe`；默认不建桌面快捷方式 |
| 卸载注册项 | `HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment`（64-bit 视图） | 显示“BCU Agent（开发测试版 / 自签名）”，`UninstallString` 指向受保护的 `%ProgramFiles%\BCU Agent\uninstall.ps1`；marker 的 `UninstallScript` 也记录同一受保护路径 |

不添加开机自启、计划任务、服务或防火墙例外。

> **安全边界说明**：`app` 和 UniGetUI 位于当前用户可写的 `LocalAppData`，这是为了让原版 BCU 和 UniGetUI 在普通权限下正常保存配置与使用官方包管理器；受保护宿主位于管理员保护的 Program Files，负责它自己的高权限动作。安装/升级由 UniGetUI/官方包管理器执行，不经过 BCU 受保护宿主，可能由它们自己触发 UAC。不要把这个开发布局当成“整个应用都受保护”。
>
> **卸载提权边界**：`HKLM` 的 `UninstallString` 会由“应用和功能”以管理员身份启动 PowerShell。如果它指向普通用户可写的 `%LOCALAPPDATA%\Programs\BCU Agent\uninstall.ps1`，普通用户就能改写脚本，诱导管理员确认 UAC 后执行任意代码。因此本包把卸载脚本及其 marker/`UninstallString` 目标固定在管理员保护的 `%ProgramFiles%\BCU Agent\uninstall.ps1`，并在安装末尾以与宿主相同（或更严）的 ACL 锁定整个 `%ProgramFiles%\BCU Agent` 父目录；**不**在 LocalAppData 放置任何卸载脚本。

## 5. 自签名测试证书与签名

- 在 `LocalMachine\My` 创建 `CodeSigningCert` 类型自签证书，subject 为 `CN=BCU Agent Development Test`，RSA 3072 / SHA256，约 180 天有效，私钥策略 `NonExportable`。只导出公钥 `.cer` 到临时目录，导入后删除临时文件。
- 公钥导入 `LocalMachine\Root` 与 `LocalMachine\TrustedPublisher`。这是**仅用于测试机的测试根信任**。
- 通过动态发现的最新 Windows Kits 10 x64 `signtool.exe` 签名：
  - `%ProgramFiles%\BCU Agent\host\bcu-agent-host.exe`（必须成功且 `Get-AuthenticodeSignature` 为 `Valid`，否则安装失败）；
  - 已安装的 `app\BCUninstaller.exe`（同证书，尽力签名并告警；宿主签名才是 HostRuntimeGuard 的强制项）。
  - 使用 `/sm /sha1 <thumbprint> /fd SHA256`，无生产时间戳（自签开发包可接受）。不重新签名第三方 `UniGetUI.exe` 等官方已有签名文件。
- 宿主守卫对齐：`HostRuntimeGuard.VerifyInstalledHost` 要求宿主 exe 位于 `%ProgramFiles%\BCU Agent\host` 内、路径无重解析、管理员身份、`%ProgramData%\BCU Agent\audit` 存在、宿主 exe 与数据目录 owner 为 SYSTEM/Administrators/TrustedInstaller 且无普通用户写类 ACE，最后验证 Authenticode 状态 `valid`。`HostLaunchPolicy` 只要求状态有效且签名主体非空，不限制证书主体，所以自签 `CodeSigningCert` + 受信任测试根在原理上可满足。
- 复用与清理：重复安装/升级时，如果 marker 记录的测试证书仍在 `LocalMachine\My`、主体匹配、私钥可用且未临近过期，则复用；否则生成新证书，成功替换后清理 marker 记录旧证书。**卸载只删除 marker 记录的 thumbprint**，不会遍历/删除其他未知证书。若首次安装失败，会尽力回滚本次新建的证书信任和文件。

> 再次提醒：信任自签测试根会使本机接受由该测试私钥签名的代码。测试机应是一次性/可重建的；不要导入来源不明的证书；不要把私钥导出或复制到别处。

## 6. ACL 与回滚、升级重装

脚本使用 well-known SID（避免本地化组名问题）通过 `icacls.exe` 收紧：

- 宿主父目录 `%ProgramFiles%\BCU Agent` 与宿主目录：禁用继承；`SYSTEM (S-1-5-18)`、`Administrators (S-1-5-32-544)` 完全控制；`Users (S-1-5-32-545)` 仅读/执行；owner 设为 Administrators；`/T` 覆盖全部子文件。
- 数据目录 `%ProgramData%\BCU Agent`（含 `audit`）：禁用继承；仅 SYSTEM、Administrators 完全控制，**没有 Users 写/改 ACE**；owner 设为 Administrators；`/T`。这对应宿主守卫对 `DataRoot` 的 owner 与写权限检查。
- app 目录保持普通用户可写（继承自用户的 LocalAppData），**不**收紧为管理员所有。

安装顺序：管理员/payload 校验 → 准备数据目录与审计 → 停匹配路径进程 → 部署 app 文件 → 复制受保护卸载脚本到 `%ProgramFiles%\BCU Agent\uninstall.ps1` 并部署宿主文件 → 准备并信任证书 → 签宿主与主程序 → 收紧 `%ProgramFiles%\BCU Agent`（含卸载脚本）、宿主和数据目录 ACL → 只读验证最终宿主签名/数据目录 → 快捷方式与注册项（指向受保护卸载脚本）→ 写 marker（记录受保护卸载脚本路径）。`try/catch` 失败时尽力移除：本次注册项、快捷方式、首次新建的 app/host/数据目录与安装根、本次新建或导入的测试证书信任，并删除临时 `.cer`；同时回滚受保护卸载脚本（见下）。

升级重装策略：

- 仅停止可执行文件路径位于目标 `app` / `host` 目录内的 `BCUninstaller`、`UniGetUI`、`uniget`、`pinget`、`bcu-agent-host`；不会盲杀其他位置的同名进程。
- app 文件以覆盖/补齐方式更新（对已存在的目录采用 PowerShell 通配符合并复制，不再次递归复制目录；隐藏的根级文件仅在缺失时补入），安装包不带 `BCUninstaller.settings` 等用户状态，因此原 app 目录中的便携设置不会被删除；复制后还会核对 payload 的每个相对路径文件在目标中存在且字节长度一致，防止目录嵌套或漏复制。
- 宿主目录若已存在，先改名为同父目录下的 `host.old-<guid>` 回滚备份，再创建新的 `host` 部署、签名与收紧 ACL。安装成功后删除旧宿主备份；若成功安装后旧备份因占用未能删除，会给出警告和备份路径，可手工清理。部署/签名/ACL 等中途失败时，脚本会移除新宿主并尝试把旧宿主移回原位，恢复失败会保留备份路径供手工恢复。
- **受保护卸载脚本的回滚**：安装前若 `%ProgramFiles%\BCU Agent\uninstall.ps1` 已存在（升级自较新布局），先读取其内容备份；复制新脚本后若失败，会恢复旧脚本。首次安装或旧布局升级（原先没有受保护脚本）失败时，会删除新复制的 `%ProgramFiles%\BCU Agent\uninstall.ps1`；若本次新建了 `%ProgramFiles%\BCU Agent` 父目录，还会清理整个父目录，保证新复制的受保护卸载脚本不残留。
- 从旧版布局（卸载脚本在 LocalAppData）成功升级后，脚本会在新 marker/卸载项已提交且安装完成后，移除 `%LOCALAPPDATA%\Programs\BCU Agent\uninstall.ps1` 这一旧的非受保护副本；更新失败时不会提前删除旧副本，以便旧安装仍可卸载。
- 不改动 `%ProgramData%\BCU Agent` 下已有备份/审计/隔离数据；marker 更新为新安装记录。
- 若**已有旧安装**的更新在 app 已被覆盖后才失败，旧宿主可由上述备份恢复，但 app 文件不是逐文件事务回滚；脚本会保留原有证书（若是复用）并报告错误。更新路径不是数据库事务，不能保证回滚到完整旧版本。首次安装失败的清理见上；更新失败后请检查错误并在 VM 重新运行/手工卸载。
- 若旧安装的证书仍有效则复用；复用的证书若缺少 Root/TrustedPublisher 条目会补导入，新导入的信任在失败时回滚。

## 7. 卸载

可通过 Windows“应用和功能”卸载项，或管理员 PowerShell：

```powershell
# 默认：移除应用、宿主、开始/桌面快捷方式、卸载注册项和本安装记录的测试证书；
# 保留 %ProgramData%\BCU Agent 的审计/隔离备份
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:ProgramFiles\BCU Agent\uninstall.ps1"

# 同时删除整个 %ProgramData%\BCU Agent（含审计、隔离备份）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:ProgramFiles\BCU Agent\uninstall.ps1" -RemoveData
```

“应用和功能”卸载项与上面的命令都指向受保护的 `$env:ProgramFiles\BCU Agent\uninstall.ps1`。脚本要求管理员身份并读取受保护的 `%ProgramData%\BCU Agent\dev-install.json`。校验 app/安装根/宿主/数据目录路径、marker 的 `UninstallScript` 是否等于 `%ProgramFiles%\BCU Agent\uninstall.ps1` 以及 40 位证书 thumbprint 后才会删除。普通用户不能改写受保护卸载脚本；管理员仍应只从可验证的包安装/卸载。

它：

1. 只停止目标安装路径下的进程；
2. 删除 marker 与当前预期位置记录的 `.lnk` 快捷方式、开发版卸载注册项；
3. 删除 `app`、安装根 `%LOCALAPPDATA%\Programs\BCU Agent`、`%ProgramFiles%\BCU Agent\host`；
4. 只按 marker thumbprint 从 `LocalMachine\Root`、`LocalMachine\TrustedPublisher`、`LocalMachine\My` 删除该测试证书；若证书已不存在则跳过；其他证书一律不碰；
5. 默认保留 `%ProgramData%\BCU Agent` 其余内容，只移除 marker；`-RemoveData` 才递归删除整个数据目录；
6. **最后**处理受保护卸载脚本：若正在运行的脚本路径确切等于 `%ProgramFiles%\BCU Agent\uninstall.ps1`，则删除正在运行的该受保护副本（自删）；若从 bundle 根或其他外部副本运行，则**绝不删除正在运行的 bundle/外部脚本**，只移除安装目录内的受保护副本（若存在）；随后仅当 `%ProgramFiles%\BCU Agent` 为空时才删除该父目录。自删放在证书/数据清理之后，因此较早步骤失败时受保护卸载脚本仍保留，便于修复后重试。

它**不会**卸载任何用户真实软件、删除用户文档或改动其他应用的信任/数据。开始菜单在管理员提升下必须对应用户配置；若 marker 缺失/路径不符/证书指纹格式错误/受保护卸载脚本路径不符，脚本中文报错并拒绝删除。卸载过程中较早的目录删除失败会保留 marker，便于修复后重试；`-RemoveData` 仅在证书和程序清理后执行；若最后受保护脚本或空父目录清理失败，脚本返回非零并给出路径。

## 8. 已验证范围与未验证风险（必须读）

本轮实际完成：

- 生成了 `BCU-Agent-Dev` 目录与 ZIP、SHA256；检查必需文件与 ZIP 条目；
- 用 PowerShell AST parser 对 `build-dev-installer.ps1`、`dev-install.ps1`、`dev-uninstall.ps1` 做静态语法/参数检查；
- 检查脚本没有硬编码当前用户名、开发机路径、端口，未把当前构建目录当安装目标；
- 静态核对卸载提权边界：`UninstallString`、marker 的 `UninstallScript` 与受保护卸载脚本复制目标均为 `%ProgramFiles%\BCU Agent\uninstall.ps1`；LocalAppData 安装树不再包含卸载脚本；卸载脚本校验 marker 中的该路径并只在最后自删。

**未实际执行、需要在 VM/授权测试机验证：**

- 未运行 `install.ps1` 或 `uninstall.ps1`；未真实提权/UAC、未创建或导入/删除证书、未运行 `signtool`、未执行 `icacls`/修改 owner、未写 `Program Files`/`ProgramData`、未创建快捷方式或注册表项、未启动/停止已安装应用。
- 因此以下都必须实测：`New-SelfSignedCertificate -KeyExportPolicy NonExportable` 与 `signtool /sm /sha1` 的组合、`Get-AuthenticodeSignature`/WinVerifyTrust 是否 `Valid`、宿主启动时 `HostRuntimeGuard` 对 owner/ACL 的真实判定（特别是 `Program Files\BCU Agent` 父目录、卸载脚本与 `ProgramData\BCU Agent` 的 `icacls` 结果）、`icacls /setowner "*S-1-5-32-544" /T` 的实际行为、UAC 提升账户下的 `LOCALAPPDATA` 归属、开始菜单/桌面快捷方式解析、HKLM 64-bit 卸载项与真实“应用和功能”卸载。
- 卸载脚本最终删除正在运行的受保护副本、仅移除空的 `%ProgramFiles%\BCU Agent` 父目录、以及从 bundle 根调用时不删除正在运行的 bundle 脚本，这些代码路径均未在本包上真实运行；需在 VM 实测（Windows PowerShell 5.1 在临时目录可自删运行中的脚本与空目录，但不等于本安装场景已验证）。若受保护脚本/父目录最后清理失败，脚本会返回非零；若正常的 UAC “应用和功能”卸载指向被杀软/占用阻断，请检查 `Program Files\BCU Agent` 的实际 ACL 与进程。
- 未验证无管理员身份运行脚本时在 Windows PowerShell 5.1/7 的中文提示与退出码；未在 PowerShell 5.1 实际执行（仅静态/AST 兼容性检查）。
- 未真实通过 UniGetUI 安装/升级/卸载任何软件；也没有验证真实包管理器执行时的 UAC 行为。真实安装/升级按钮目前仅有 fake 后端测试与只读 headless 后端实测。
- 主程序仍为框架依赖，未验证目标 VM 的 .NET 8 Desktop Runtime 安装及原版全部功能；宿主自包含发布已由上游流程实际产出，但安装后的运行/签名由本包负责，尚未实测。
- 升级重装的中途失败不是完全事务性；首次安装回滚也仅尽力而为。若目标机已有异常 ACL/占用进程/同名测试证书，需要按错误在 VM 上排查。
- 正式签名尚未接入。后续将签名步骤替换为 SignPath Foundation 或 Certum Open Source 等正式证书（或相应的受信签名服务），并移除自签根导入；在此之前此包只能内部测试。

安装后只读自检命令（不要修改系统）：

```powershell
$hostExe = Join-Path $env:ProgramFiles 'BCU Agent\host\bcu-agent-host.exe'
Get-AuthenticodeSignature -FilePath $hostExe | Format-List Status, StatusMessage, SignerCertificate
Get-ChildItem -LiteralPath (Join-Path $env:ProgramFiles 'BCU Agent') -Force
(Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment').UninstallString
Get-ChildItem -LiteralPath (Join-Path $env:ProgramData 'BCU Agent') -Force
icacls (Join-Path $env:ProgramFiles 'BCU Agent\host')
icacls (Join-Path $env:ProgramFiles 'BCU Agent\uninstall.ps1')
icacls (Join-Path $env:ProgramData 'BCU Agent')
```

如果你在 VM 中实测到问题，请保留 `%ProgramData%\BCU Agent\dev-install.json` 与安装输出，便于修正 `icacls`/签名/卸载路径；不要在真实主力机上反复试验证书导入。
