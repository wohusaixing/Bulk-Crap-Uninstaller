# BCU Agent 自签名开发版一体安装包

> **警告：仅限开发/测试，不得作为正式安装包分发给普通用户。**
>
> 本安装包使用**自签名开发测试证书**，并会把该测试证书加入本机的
> `LocalMachine\Root` 和 `LocalMachine\TrustedPublisher` 信任存储。这意味着本机将信任由该测试私钥签名的代码。
> 只能在**一次性虚拟机（VM）**或你明确拥有并授权用于测试的电脑上运行。
> 不要在生产经营机、日常主力机或他人的电脑上运行，也不要把测试根证书或自签私钥带出测试环境。
> 正式分发必须改为受信任的正式代码签名（例如 SignPath Foundation 或 Certum Open Source 代码签名证书），届时替换签名步骤和证书信任策略；自签根绝不能被静默安装到普通用户电脑。
>
> **管理员 PowerShell 必须是 64 位。** 32 位 PowerShell / x86 ISE 会把 `Program Files` 解析成 `Program Files (x86)`，安装器会明确拒绝；脚本不会自动提权。请从开始菜单搜索“Windows PowerShell”，右键“以管理员身份运行”。从“应用和功能”启动的卸载项由注册表命令自行请求 UAC。

## 1. 这个包解决什么

它是方案 A 的**开发阶段部署载体**：把当前构建的原版 BCUninstaller、便携官方 UniGetUI 后端和自包含 x64 受保护宿主打成一个可离线传播的目录/ZIP，并提供管理员安装与卸载脚本。

- 原版 BCUninstaller（框架依赖 .NET 8 Desktop Runtime）+ 上游运行依赖/资源 + 官方便携 UniGetUI（含 MIT `LICENSE` 与 `THIRD-PARTY-NOTICES.txt`）。
- `bcu-agent-host` 自包含 x64 发布（含运行时），安装到受保护目录。
- 自签名测试代码证书的创建、信任、签名、记录与卸载清理。
- `%ProgramFiles%\BCU Agent`（含宿主、受保护卸载脚本）与 `%ProgramData%\BCU Agent` 的**全新受保护 DACL/owner**，与宿主启动守卫对齐并更严格。
- 保护管理员卸载路径：`UninstallString` 与 marker 都指向管理员保护目录内的 `uninstall.ps1`，不指向用户可写的 LocalAppData；注册表命令在需要时用 `-Verb RunAs` 请求 UAC。

这一步在本轮只做静态/非特权验证，**没有在当前电脑执行安装、UAC、证书导入、`signtool`、`Set-Acl` 权限修改、快捷方式、注册表或真实软件安装/升级**。必须在一次性 VM/授权测试机做真实动态验收。

## 2. 构建安装包

在普通（非管理员）PowerShell 中运行，输出只写入 `artifacts\installer`；构建脚本本身不签名、不提权、不写系统目录。**由负责统一构建的流程在源码/宿主发布更新后执行最终打包。**

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\packaging\build-dev-installer.ps1 -SkipBuild
```

输出：

- 目录：`artifacts\installer\BCU-Agent-Dev\`
- ZIP：`artifacts\installer\BCU-Agent-Dev.zip`
- ZIP 校验：`artifacts\installer\BCU-Agent-Dev.zip.sha256`
- 清单：包内 `bundle-manifest.tsv`，记录 `payload\` 下每个文件的 SHA256；安装前会逐项校验。

不加 `-SkipBuild` 时，构建脚本会：

1. 找到完整 Visual Studio 的 `MSBuild.exe`（优先 `vswhere`），用完整 MSBuild 构建 `BulkCrapUninstaller.csproj`（Release/AnyCPU）；**不能用普通 `dotnet build` 代替**，因为 `UninstallTools` 含 COM 引用。
2. 无论是否使用 `-SkipBuild`，都会运行 `packaging\fetch-unigetui.ps1`，校验固定 SHA256 后从官方归档重新解压干净的 UniGetUI 便携后端，排除之前真实运行可能写入 `bin\Release\AnyCPU\unigetui\Settings` 的本机缓存/会话日志；并验证无 `Settings` 且恰为官方归档的 87 个文件，否则拒绝打包。
3. 执行宿主还原与自包含发布：`dotnet restore` + 完整 VS MSBuild `/t:Publish`（Release/x64/win-x64/SelfContained=true，输出至 `artifacts\dev-installer\host-publish`）。
4. 任何构建或打包校验失败都明确报错退出，不生成残缺包。

### payload 选材

- `payload\app`：显式 allowlist 复制 `BCUninstaller.exe/.dll/.deps.json/.runtimeconfig.json`、`BCU-agent.Shared`、`Octokit` 及上游必需依赖、`Resources`、`runtimes`、本地化卫星目录中的**上游资源**，以及刚重建的干净官方 `unigetui\`（87 个文件）。明确排除 `testhost*`、`MSTest*`、`Microsoft.Test*`、`Microsoft.VisualStudio*`、`BCU-agent.Tests*`、`bcu-agent*.exe/dll`、`*.pdb`、`BCUninstaller.settings/log`、`CertCache.xml`、`InfoCache.xml`、UniGetUI 的 `Settings/` 运行态等测试或运行时残留（卫星资源目录中的 MSTest 等副本由构建脚本复制后排除）。
- `payload\host`：`artifacts\dev-installer\host-publish` 下全部自包含文件（与源 528 文件逐个路径/哈希一致，不产生 `cs\cs` 等嵌套），根下 `bcu-agent-host.exe`。
- `install.ps1` / `uninstall.ps1` / `README.txt`：分别是 `packaging\dev-install.ps1`、`dev-uninstall.ps1`、本文档的副本。

## 3. 在一次性 VM / 授权测试机安装

前置条件：

- Windows 10/11 **x64**，管理员账户可触发 UAC。
- 必须使用 **64 位 Windows PowerShell 5.1**（64 位 `powershell.exe`）以管理员身份运行；不要使用 32 位 PowerShell、x86 ISE 或 32 位终端。脚本在管理员检查后立即要求 `Is64BitProcess` 与 `Is64BitOperatingSystem`，不满足会中文提示“请使用 64 位 Windows PowerShell”并退出。
- 目标机有 .NET 8 **Desktop Runtime**（主程序为框架依赖构建；自包含宿主不需要额外运行时）。
- 目标机已安装或准备好 UniGetUI 将使用的官方包管理器（例如 Winget/npm/pip 等）。
- 使用你打算长期使用的那个用户桌面启动管理员 PowerShell（不要在“其他管理员账户”下安装后又从原用户启动；`LOCALAPPDATA`、开始菜单属于执行安装的当前用户配置，卸载器也会严格按当前用户路径校验）。

步骤：

1. 把 `BCU-Agent-Dev.zip` 复制到 VM 并解压（或复制整个 `BCU-Agent-Dev` 目录）。
2. 从开始菜单搜索 **Windows PowerShell**（不是 x86 ISE），右键选择 **“以管理员身份运行”**；在该窗口 `cd` 到解压目录。
3. 运行（脚本**不会**自己请求 UAC；必须在已提升的窗口运行）：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\install.ps1
   ```

   如需创建桌面快捷方式（默认**只**创建开始菜单快捷方式）：

   ```powershell
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\install.ps1 -DesktopShortcut
   ```

4. 安装脚本会校验管理员身份与 64 位 → 校验 payload 完整性 → 对既有 DataRoot/HostParent/HostRoot/AppRoot 做 owner/DACL/reparse 预检 → 校验既有 marker 字段 → 备份旧 app/host → 部署新文件、复制受保护卸载脚本 → 准备/验证/信任测试证书 → 签名并验证 → 重建全新 DACL/owner 并逐对象读回 → 创建快捷方式/卸载项 → 原子写 marker 并最终读回 → 只读验证。旧 app/host 备份在全部成功后删除；失败会回滚。
5. 安装完成后，从开始菜单启动 **“BCU Agent 开发版”**。安装脚本本身**不会启动** BCU，也不会自动发起 UAC 或执行安装/卸载。

第一次运行前可确认 ZIP：

```powershell
Get-FileHash .\BCU-Agent-Dev.zip -Algorithm SHA256
Get-Content .\BCU-Agent-Dev.zip.sha256
```

非管理员运行 `install.ps1` 会输出中文提示并 exit 1，不会继续、也不会自动弹 UAC。不要用普通权限强行运行。

## 4. 安装位置

| 内容 | 位置 | 说明 |
| --- | --- | --- |
| 主程序 + UniGetUI | `%LOCALAPPDATA%\Programs\BCU Agent\app`（运行时解析 `LocalApplicationData`） | 普通用户可写，BCUninstaller 可保存便携设置，UniGetUI 可读写自己的数据；**不装到 Program Files** |
| 受保护卸载脚本 | `%ProgramFiles%\BCU Agent\uninstall.ps1`（`ProgramFiles\BCU Agent` 根下） | **管理员受保护目录**中的脚本；marker 的 `UninstallScript` 与 HKLM `UninstallString` 都指向它；绝不放到用户可写的 LocalAppData |
| 受保护宿主 | `%ProgramFiles%\BCU Agent\host`（运行时解析 `ProgramFiles`） | 宿主 exe 为根下 `bcu-agent-host.exe`，全部自包含文件直接复制 |
| 数据/审计 | `%ProgramData%\BCU Agent`，含 `audit\` | 宿主启动前已创建；默认卸载保留审计/隔离备份 |
| 安装 marker | `%ProgramData%\BCU Agent\dev-install.json` | 管理员保护的原子写入文件；记录测试证书 thumbprint/subject、待清理旧证书、安装路径、固定快捷方式路径、受保护卸载脚本位置；**不**放在普通用户可写目录来决定信任 |
| 开始菜单快捷方式 | 当前用户 `Programs\BCU Agent 开发版.lnk` | 指向已安装的 `app\BCUninstaller.exe`；默认不建桌面快捷方式 |
| 桌面快捷方式（可选） | 当前用户 `Desktop\BCU Agent 开发版.lnk` | 仅在 `-DesktopShortcut` 且原本不存在时新建；原本已存在则保留；marker 记录固定预期路径（若存在/本次创建），供卸载器按固定路径处理 |
| 卸载注册项 | `HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment`（64-bit 视图） | 显示“BCU Agent（开发测试版 / 自签名）”；`UninstallString` 是调用 64 位 Windows PowerShell 5.1 的自提权命令（见第 7 节） |

不添加开机自启、计划任务、服务或防火墙例外。

> **安全边界说明**：`app` 和 UniGetUI 位于当前用户可写的 `LocalAppData`，这是为了让原版 BCU 和 UniGetUI 在普通权限下正常保存配置与使用官方包管理器；受保护宿主位于管理员保护的 Program Files，负责它自己的高权限动作。安装/升级由 UniGetUI/官方包管理器执行，不经过 BCU 受保护宿主，可能由它们自己触发 UAC。不要把这个开发布局当成“整个应用都受保护”。
>
> **卸载提权边界**：`HKLM` 的 `UninstallString` 会由“应用和功能”以管理员身份启动 PowerShell。若指向普通用户可写的脚本，普通用户可改写脚本并诱导管理员确认 UAC 后执行任意代码。本包把卸载脚本固定在管理员保护的 `%ProgramFiles%\BCU Agent\uninstall.ps1`，并以全新 DACL 保护整个 `%ProgramFiles%\BCU Agent` 父目录；LocalAppData 安装树不放置卸载脚本。旧版布局遗留在 LocalAppData 的 `uninstall.ps1` 只在升级全部成功后才清理。

## 5. 自签名测试证书、签名工具与清理验证

- 在 `LocalMachine\My` 创建 `CodeSigningCert` 类型自签证书，subject 为 `CN=BCU Agent Development Test`，RSA 3072 / SHA256，约 180 天有效，私钥策略 `NonExportable`。只导出公钥 `.cer` 到临时目录，导入后删除临时文件。
- 公钥导入 `LocalMachine\Root` 与 `LocalMachine\TrustedPublisher`。这是**仅用于测试机的测试根信任**。
- **签名工具只从受保护路径发现**：动态检查 `Program Files\Windows Kits\10\bin\*\x64\signtool.exe` 与 `Program Files (x86)\Windows Kits\10\bin\*\x64\signtool.exe`（运行时解析特殊文件夹，不读取/回退到 PATH，不使用用户可写目录的 `signtool`）。每个候选必须路径无重解析、位于 Program Files 根下、`Get-AuthenticodeSignature` 为 `Valid` 且签名主体为 `Microsoft Corporation`；否则安装失败并提示安装 Windows SDK Signing Tools。
- 通过校验的 signtool 签名：
  - `%ProgramFiles%\BCU Agent\host\bcu-agent-host.exe`（必须成功且 `Get-AuthenticodeSignature` 为 `Valid`，否则安装失败）；
  - `app\BCUninstaller.exe`（同证书，尽力签名并告警；宿主签名才是 HostRuntimeGuard 的强制项）。
  - 使用 `/sm /sha1 <thumbprint> /fd SHA256`，无生产时间戳。不重新签名第三方 `UniGetUI.exe` 等官方已有签名文件。
- 宿主守卫对齐：`HostRuntimeGuard.VerifyInstalledHost` 要求宿主 exe 位于 `%ProgramFiles%\BCU Agent\host` 内、路径无重解析、管理员身份、`%ProgramData%\BCU Agent\audit` 存在、宿主 exe 与数据目录 owner 为 SYSTEM/Administrators/TrustedInstaller 且无普通用户写类 ACE，最后验证 Authenticode 状态 `valid`。`HostLaunchPolicy` 只要求状态有效且签名主体非空，不限制证书主体，所以自签 `CodeSigningCert` + 受信任测试根在原理上可满足。
- **证书复用/清理的严格身份条件**：
  - 安装只读取已通过受保护目录预检的旧 marker；旧 marker 必须校验 `Product = BCU Agent Development`、`DevSelfSigned = true`、`CertificateSubject = CN=BCU Agent Development Test`、40 位十六进制 `CertificateThumbprint`，否则拒绝安装（不做任何改动）。
  - 复用时必须实际在 `LocalMachine\My` 找到同 thumbprint、具备私钥、Subject **精确等于** `CN=BCU Agent Development Test`、带 Code Signing EKU（`1.3.6.1.5.5.7.3.3`）、NotBefore 已生效，并且剩余有效期 **大于 30 天** 的证书；否则创建新证书。旧证书只会被复用于本产品自签宿主/主程序签名。
  - 清理旧证书/回滚新证书前，还会对将要删除的每个 store 验证 thumbprint 与 Subject；不满足即不为该指纹删除证书，并记录失败。绝不因为 marker 里的 40 位 hex 就删除 Root/TrustedPublisher 中任意无关证书。若旧 marker 指纹在 `LocalMachine\My` 中不能验证为本产品开发证书，则**不复用也不清理**该指纹，并给警告。
  - 删除操作按 Root → TrustedPublisher → My 顺序，逐 store 使用 `-ErrorAction Stop`，删除后逐个复验指纹消失，**不再静默吞错**。清理旧证书若信任 store 失败，会保留 My 私钥以便重试，并把该旧指纹记入 marker 的 `PendingUninstallCertificateThumbprints`。
  - 安装失败回滚若新建证书或新增信任删除后仍有残留，会显式红色警告列出残留 store、thumbprint 和管理员手工清理命令（`certutil -delstore Root/TrustedPublisher/My <thumb>` 或 `Remove-Item Cert:\LocalMachine\...`），不会以成功退出。
  - 卸载时对 marker 主指纹与待清理指纹的每个 store 证书先校验 Subject 必须精确等于开发证书 subject、指纹一致；不匹配则在删除任何文件/证书前拒绝，并保留 marker。

> 再次提醒：信任自签测试根会使本机接受由该测试私钥签名的代码。测试机应是一次性/可重建的；不要导入来源不明的证书；不要把私钥导出或复制到别处。

## 6. 预检、全新 DACL、回滚与升级重装

### 安装前预检（只读，发生在读取 marker / 修改任何文件或证书之前）

- 目标路径各段及**既有目录树**不得包含重解析点/junction。
- 既有 `%ProgramData%\BCU Agent`、`%ProgramFiles%\BCU Agent`、`%ProgramFiles%\BCU Agent\host`：递归检查每个对象的 owner 必须是 SYSTEM/Administrators/TrustedInstaller，且不能存在任何非受信主体（包括 CREATOR OWNER 等占位符）的显式/继承写类 Allow ACE。普通用户预建的 DataRoot（owner 为用户或给了用户写 ACE）会被明确拒绝，不读取其中 marker、不改证书/文件。
- 既有 `%LOCALAPPDATA%\Programs\BCU Agent` 与 `...\app`：递归检查非重解析、owner 为当前用户/受信主体；写类 ACE 只能来自受信主体、当前用户、CREATOR OWNER，或该用户 `LocalAppData\Programs` 原本继承的写主体集合（宿主/安装器不扩大普通用户 profile 已有写集合）。超出范围即拒绝。
- 既有 marker 只有通过上述预检后才读取；读取并校验字段后，旧 app 与旧 marker 字节均在内存中备份。普通用户无法在受保护 DataRoot 中抢先写 marker；全新 DataRoot 创建后立即重建 ACL，marker 只会在 ACL 锁定后原子写入，并在写入后再次重建 ACL/读回校验。

### 全新受保护 DACL（不再只靠 icacls `/grant:r`）

安装器使用 .NET `DirectorySecurity` / `FileSecurity` + `Set-Acl` 对 `%ProgramFiles%\BCU Agent`（含受保护卸载脚本、宿主、旧回滚备份）、`host`、`%ProgramData%\BCU Agent` 的**每个既有对象**逐个设置全新、受保护的 DACL：

- `SetAccessRuleProtection($true, $false)`：禁用继承并清空继承 ACE。
- 新 DACL 只显式包含：`SYSTEM` 完全控制、`Administrators` 完全控制；宿主树额外仅允许 `Users` 只读/执行（无任何写类权限）；数据目录**不含** Users 任何 ACE。不保留预有显式/继承 ACE，不引入 CREATOR OWNER 写权限。
- 每个对象的 owner 设为 `Administrators`。
- 设置后实际读回校验每个对象：`AreAccessRulesProtected` 为真、owner 受信、Allow SID 仅限预期集合、Users 无写类权限。`audit\`、marker、受保护卸载脚本都在读回范围内。
- marker 通过同目录临时文件 + `File.Replace`/`File.Move` 原子写入；写入后再次对 DataRoot 整体重建 DACL 并读回，随后确认 marker 内容可读回且关键字段正确。

### 安装顺序

管理员/64 位检查 → payload 完整性 →（只读）路径/既有目录/marker 预检 → 停匹配路径进程 → 将既有 `app` 移为同目录 `app.old-<guid>` 回滚备份（失败则中止）→ 新建 `app` 并复制/校验（保留旧 `BCUninstaller.settings` 若存在）→ 复制受保护卸载脚本 → 将旧 `host` 移为 `host.old-<guid>` 回滚备份 → 部署/校验新宿主 → 准备并验证证书/导入信任 → 签名并验证 → 对 HostParent/HostRoot/DataRoot 重建全新 DACL 并读回 → 快捷方式与注册项 → 原子写 marker 并再次重建 DataRoot DACL/读回 → 提交成功 → 清理旧证书、旧 app/host 备份、旧 LocalAppData 卸载脚本（失败只警告并记录/提示，不破坏已成功安装）。

### 失败回滚

- 本次新建的开始菜单/桌面快捷方式会被移除；**原本已存在**的快捷方式保留，不会在回滚时删除。桌面快捷方式原本存在时不会覆盖。
- 新建测试证书/新增信任按严格删除并复验；有残留则显式警告 + thumbprint + 手工命令；回滚失败始终 exit 1。
- 旧宿主若已移为 `host.old-<guid>`：删除新 `host` 并尝试恢复旧宿主；恢复失败报告备份路径。首次新建的 `HostParent` 会连同其中文件清理。
- 受保护卸载脚本：若安装前已存在，先读取旧内容，失败时恢复旧脚本；若原先不存在，失败时删除新复制的 `%ProgramFiles%\BCU Agent\uninstall.ps1`；首次新建的 HostParent 整体清理，确保新脚本不残留。
- 卸载注册项：安装前对既有 `HKLM\...\Uninstall\BCUAgentDevelopment` 键/值做只读快照；若本次已开始写注册项后失败，回滚会删除本次写入并恢复旧键/旧值（原先无旧项则删除）。恢复失败会显式警告。
- 旧 app 若已移为 `app.old-<guid>`：删除新 `app`，将其移回原位；恢复失败报告备份路径。首次新建的 AppRoot/InstallRoot 会清理。
- marker：若旧 marker 存在（已验证），用内存中的旧字节原子恢复；若原先无 marker，失败时删除新/半写 marker（临时文件也会清理）；首次新建的 DataRoot 随后整体清理。旧 marker 恢复失败会显式警告位置。
- 回滚不是数据库事务的绝对承诺：极端情况下（磁盘/权限/文件占用导致删除或恢复失败）会保留备份并明确警告路径，需在 VM 中检查。

### 升级成功后的清理

- 旧 `app.old-<guid>`、旧 `host.old-<guid>`：全部成功后删除；若删除失败（如被占用），醒目警告备份路径，不破坏已完成的新安装。卸载器会识别并安全清理这些本产品备份。
- 旧版布局（卸载脚本在 LocalAppData）成功升级后，才移除 `%LOCALAPPDATA%\Programs\BCU Agent\uninstall.ps1` 非受保护副本；失败升级不会提前删除它。
- 旧开发证书（被验证为同一产品开发证书、因剩余 <30 天或其它原因未复用）：成功后尝试清理；失败记录 marker 待卸载清理并提示手工处理。
- 不改动 `%ProgramData%\BCU Agent` 下已有审计/隔离备份内容。

## 7. 卸载

可通过 Windows“应用和功能”卸载项，或**管理员 64 位 PowerShell**：

```powershell
# 默认：移除应用、宿主、开始/桌面固定快捷方式、卸载注册项、受保护卸载脚本和本安装证书；
# 保留 %ProgramData%\BCU Agent 的审计/隔离备份，最后只移除 marker
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:ProgramFiles\BCU Agent\uninstall.ps1"

# 同时删除整个 %ProgramData%\BCU Agent（含审计、隔离备份）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "$env:ProgramFiles\BCU Agent\uninstall.ps1" -RemoveData
```

直接运行 `uninstall.ps1` **不会自动提权**，必须在已提升的 64 位 Windows PowerShell 里运行；普通权限运行会中文提示并 exit 1。通过“应用和功能”卸载时，注册的 `UninstallString` 本身会请求 UAC：

- `UninstallString` 使用 `%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe`（由运行时 `SystemRoot` 动态拼），外层 `-Command` 执行 `Start-Process -FilePath <同一 64 位 Windows PowerShell> -Verb RunAs -ArgumentList (...)`；内层参数以单个字符串传入并运行时用 `[char]34` 为 `%ProgramFiles%\BCU Agent\uninstall.ps1` 加双引号，避免 `Start-Process` 数组参数对含空格路径漏加引号。外层命令文本不含内嵌双引号，已用 PowerShell 解析器与模拟命令行核对。
- 受保护脚本本身仍要求已管理员运行；`-Verb RunAs` 只出现在注册表卸载命令中，脚本不会自动提权。

卸载验证与防线（即使 marker 被改也尽量降低伤害）：

1. 管理员检查、64 位检查后，严格按**当前（提升后）用户**解析预期路径：`AppInstallRoot == 当前 LocalAppData\Programs\BCU Agent\app`、`InstallRoot == 其父`、`HostRoot == ProgramFiles\BCU Agent\host`、`DataRoot == CommonApplicationData\BCU Agent`、`UninstallScript == 受保护 ProgramFiles\BCU Agent\uninstall.ps1`；不再只做后缀匹配，也不能用 marker 指向其他用户目录。任一不符即拒绝，未删除任何内容。
2. marker 校验产品、自签标志、证书 subject、主指纹与可选待清理指纹格式。**marker 的快捷方式字段完全不用于删除**；只允许删除当前用户真实 `Start Menu\Programs\BCU Agent 开发版.lnk` 与 `Desktop\BCU Agent 开发版.lnk` 这两个固定预期路径。
3. 在任何删除前预检所有待删 store（Root/TrustedPublisher/My）中对应 thumbprint 证书的 Subject 必须精确等于 `CN=BCU Agent Development Test` 且指纹一致；不匹配则拒绝且不删除文件/证书。实际删除每个 store 前再次验证，删除后复验指纹消失；只删除 marker 记录且通过验证的开发测试证书（含 `PendingUninstallCertificateThumbprints`）。

它按顺序执行：

1. 只停止可执行文件位于该安装 `app`/`host` 路径下的进程；
2. 移除固定预期开始菜单/桌面快捷方式和开发版卸载注册项；
3. 移除 `app`；移除 `InstallRoot` 下旧版 `uninstall.ps1` 副本与本产品 `app.old-<32hex>` 升级备份；若 `InstallRoot` 已空则删除，否则列出非本产品/未清理残留并**不删除未知项**；
4. 移除 `host`；识别并仅删除预期 HostParent 下名称严格匹配 `host.old-<32hex>`、非重解析的本产品备份；其余 HostParent 内容（除预期 `uninstall.ps1`）一律报非本产品残留、不删除；
5. 若有残留/删除失败：显式告警，保留受保护卸载脚本与 marker/数据，exit 1（不静默当成功）；
6. 按上述校验删除开发测试证书；任何证书删除/复验失败即保错退出，marker/数据/受保护脚本仍在，可重试；
7. **最后**处理受保护卸载脚本：若 `$PSCommandPath` 规范化后确切等于 `%ProgramFiles%\BCU Agent\uninstall.ps1`，则删除正在运行的该受保护副本（自删）；若从 bundle 根或其他外部副本运行，则**绝不删除正在运行的 bundle/外部脚本**，仅移除安装目录内的受保护副本（若存在）；随后仅当 `%ProgramFiles%\BCU Agent` 为空才删除该父目录。此步或空父目录清理失败时 marker/数据仍保留，exit 1；外部 bundle 副本可重跑完成；
8. 只有前面的文件、证书、受保护脚本和空父目录全部清理成功后，才移除 marker；`-RemoveData` 则在这一步才递归删除整个 `%ProgramData%\BCU Agent`。若 marker/数据清理失败，受保护脚本可能已移除，但可用 bundle 根 `uninstall.ps1` 重试。

它**不会**卸载任何用户真实软件、删除用户文档或改动其他应用的信任/数据；未知残留不自动删除。开始菜单/桌面路径必须对应安装时的当前用户；严格路径校验失败、marker 缺失/无效或非预期残留都会中文告警。

## 8. 已验证范围与未验证风险（必须读）

本开发包在脚本安全修复阶段只完成了以下静态/非特权验证；**最终 bundle/ZIP 由统一构建流程在源码与宿主重建后生成**，请以最终 `BCU-Agent-Dev.zip.sha256` 与构建记录为准，不要使用任何较早的残留 ZIP：
- 对 `build-dev-installer.ps1`、`dev-install.ps1`、`dev-uninstall.ps1` 做 PowerShell 7 / Windows PowerShell 5.1 AST 解析（均 0 错误）、未定义变量扫描与 UTF-8 BOM 检查；
- 非管理员运行 `dev-install.ps1` / `dev-uninstall.ps1`，确认在管理员检查处中文提示并 exit 1，未进行任何文件/证书/系统修改；
- 函数级/静态测试：验证脚本包含 `Is64BitProcess`/`Is64BitOperatingSystem`、无 `Get-Command signtool` PATH 回退、仅 Program Files Windows Kits x64、Microsoft 主体签名验证；卸载/安装证书 Subject 校验与不静默吞错；`UninstallString` 含 `-Verb RunAs`、无内嵌双引号、`-Command` 负载可被 PowerShell 解析且对含空格/撇号路径安全（用临时探针脚本验证 `Start-Process` 引用构造）；快捷方式仅固定路径；`app.old-*`/`host.old-*` 模式；新 DACL 函数结构、owner 预检和残留告警为静态检查；
- 修复阶段没有运行 `build-dev-installer.ps1` 覆盖最终产物（避免与统一源码/宿主构建竞态）；最终打包/哈希/验收由父代理完成。旧产物不视为修复后可安全运行的包。

**未实际执行、必须在 VM/授权测试机动态验证：**
- 未运行会执行实际变更的安装/卸载脚本（只测试了非管理员在管理员检查处立即 exit 1）；未真实提权/UAC、未创建或导入/删除证书、未运行 `signtool`、未执行 .NET `Set-Acl` 改 owner/DACL、未写 `Program Files`/`ProgramData`、未创建快捷方式或注册表、未修改或删除真实软件。
- 因此以下都必须实测：`New-SelfSignedCertificate -KeyExportPolicy NonExportable` 与 Microsoft-signed `signtool /sm /sha1` 组合、`Get-AuthenticodeSignature`/WinVerifyTrust 是否 `Valid`；`Set-ProtectedDirectoryAcl` 的 `DirectorySecurity/FileSecurity.SetAccessRuleProtection/SetOwner/Set-Acl` 在管理员令牌下的实际行为及逐对象读回（尤其 `ProgramFiles\BCU Agent`、卸载脚本、host、DataRoot 的 `audit`/marker 与 owner）；预检对旧版合法安装/普通用户预植 DataRoot/ACL 异常目录的实际判定；全新 DataRoot 创建到 ACL 锁定之间的极短窗口；marker 原子替换与失败回滚恢复；旧 app/marker/host/受保护卸载脚本的中途失败恢复。
- 未验证真实“应用和功能”通过 `UninstallString` 的 `-Verb RunAs` 自提权行为、UAC 取消/失败时的表现、64 位 PowerShell 检查在真实 32 位 PowerShell/x86 ISE 下的提示。
- 未动态验证非管理员直接运行卸载（exit1 已做）以外的自我保护；未动态验证真实自删正在运行的受保护脚本、仅删空 HostParent、以及从 bundle 根调用不删正在运行脚本（逻辑已按父代理临时目录实验设计并静态核对，本包尚未真实运行）。
- 未真实在主程序/UniGetUI/宿主运行中卸载；未验证文件锁定、服务/进程残留、杀软干扰下的清理与重试路径；未验证未知残留识别/退出码在 VM 的完整场景。
- 未真实通过 UniGetUI 安装/升级/卸载任何软件；未验证真实包管理器的 UAC 行为；主程序仍为框架依赖，未验证目标 VM 的 .NET 8 Desktop Runtime。
- **宿主 Guard 兼容性**：本包按规格给 `ProgramFiles\BCU Agent` 与 `host` 授予 `Users` 仅 ReadAndExecute。`HostRuntimeGuard.EnsureOnlyTrustedWriters` 的写类掩码已由源码代理修复为只按原子写位判定（不再 OR `Modify`/`FullControl` 复合值，否则会因 `Synchronize` 等读位重叠误拒 Users RX），并补充了回归测试；本包脚本自身也使用原子写位掩码。
- 正式签名尚未接入。后续将签名步骤替换为 SignPath Foundation 或 Certum Open Source 等正式证书（或相应受信签名服务），并移除自签根导入；在此之前此包只能内部测试。

安装后只读自检命令（不要修改系统）：

```powershell
$hostExe = Join-Path $env:ProgramFiles 'BCU Agent\host\bcu-agent-host.exe'
Get-AuthenticodeSignature -FilePath $hostExe | Format-List Status, StatusMessage, SignerCertificate
Get-ChildItem -LiteralPath (Join-Path $env:ProgramFiles 'BCU Agent') -Force
(Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment').UninstallString
Get-ChildItem -LiteralPath (Join-Path $env:ProgramData 'BCU Agent') -Force
Get-Acl -LiteralPath (Join-Path $env:ProgramFiles 'BCU Agent') | Format-List Owner, AccessToString, AreAccessRulesProtected
Get-Acl -LiteralPath (Join-Path $env:ProgramFiles 'BCU Agent\uninstall.ps1') | Format-List Owner, AccessToString, AreAccessRulesProtected
Get-Acl -LiteralPath (Join-Path $env:ProgramData 'BCU Agent\dev-install.json') | Format-List Owner, AccessToString, AreAccessRulesProtected
```

如果你在 VM 中实测到问题，请保留 `%ProgramData%\BCU Agent\dev-install.json`、`%ProgramFiles%\BCU Agent` 的 ACL 输出与安装日志，便于修正 `Set-Acl`/签名/卸载路径；不要在真实主力机上反复试验证书导入。
