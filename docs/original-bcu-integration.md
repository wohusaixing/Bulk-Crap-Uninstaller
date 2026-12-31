# 原版 BulkCrapUninstaller 接入 Shared 与受保护宿主的迁移评估

> 日期：2026-12-31（Asia/Shanghai）  
> 状态：评估时快照 + 随后父代理验收更新（第 10 节）。只读代码研究不是功能验收；未运行安装/卸载/清理，未完成真实 UAC 验证。  
> 行号基于当前工作树（含正在进行的 Phase 1 增量接入）；并行修改可能让行号小幅偏移，**符号名是稳定锚点**。  
> 产品方向来源：`docs/project-state.md:18-21`、`docs/todo.md:7-13`。

## 1. 关键结论

1. **原版不是只读外壳，而已经是完整的提权 WinForms 应用。** 原版可执行清单直接要求 `requireAdministrator`（`source/app.manifest:19`，由 `source/Directory.Build.props:25` 应用于 `BulkCrapUninstaller`）。因此原版卸载、清理、删除注册表项等操作通常都在启动时已经提升的主进程内或由它启动的子进程中完成，**没有“每次动作一个 UAC 受保护宿主”的边界**。新增的受保护宿主才把提权集中为一次动作。
2. **原版真实变更面远不止“卸载按钮”。** 除 loud/quiet/MSI/目录扫描卸载外，还包括直接删除卸载注册项、改写显示名、禁用自启动、接管目录所有权、独立启动项管理器、Tweaks 脚本、系统工具，以及生成可绕过宿主直接执行的卸载 `.bat/.ps1`。迁移必须一张清单逐项收敛。
3. **原版卸载不能原样搬进新安全路径。** `AppUninstaller.RunUninstall` 会通过 `UninstallTools` 解析并执行原始 `UninstallString`/`QuietUninstallString`（含 shell 回退）或固定 MSI 参数；它没有宿主的机制白名单、签名/目标重核验、逐动作审计和新鲜盘点验收。新路径只能把用户选择映射为 `AppIdentity`，由宿主重新发现并构造受限机制。
4. **原版清理的删除/备份实现不能复用为新宿主的实现。** `JunkRemoveWindow` 在提权进程内直接调用 `IJunkResult.Delete()`：文件走回收站、注册表键/值永久删除、`RunProcessJunk` 甚至直接执行注册表中的命令。备份是可选的、部分类型缺失（尤其注册表值只备份字符串类型），没有硬保护校验、逐项回读或统一恢复。新宿主必须继续使用自己的 `JunkManager` 候选发现 + `CleanupCandidatePolicy` + 隔离/撤销/审计路径，不能把原版候选清单交给普通权限进程或宿主外的删除器。
5. **原版主窗口、列表、筛选、属性、复制、数据导出、主题和导航可保留。** 这些应作为新主壳与视觉资产；新增安全入口应融入原版菜单、右键菜单和对话框，不再扩展独立 `BCU-agent.Gui`。但“生成可直接执行的卸载脚本”不是安全只读导出，应单独处理。
6. **Phase 1 已有增量代码，但只是过渡。** 当前工作树新增了原版主窗口的 `安全工具 → 受保护卸载所选软件…`、右键“受保护卸载（安全模式）…”和共享策略（见第 6 节）；它**没有替换或禁用任何旧入口**，且原版清单仍是 `requireAdministrator`。因此不能据此称为“原版已经安全化”或已验收。
7. **临时双路径可以接受，但必须显式且不可成为终点。** 推荐做法：过渡期先保留旧入口并醒目标注“旧版直接执行（当前在提升的 BCU 进程中运行）”；随后加入默认开启的“安全模式”统一禁用旧写入入口、只保留受保护宿主路径；最终删除旧直接写代码与模式开关，收敛为单一路径。**仅把原版清单改成 asInvoker 不等于安全**：部分 HKCU、用户目录、启动项操作无需管理员也能成功，必须同时切断旧调用路径。

## 2. 原版权限、确认与卸载执行模型

### 2.1 启动权限

- 原版入口 `source/BulkCrapUninstaller/EntryPoint.cs:32-72` 直接运行 `MainWindow`；带 `/startupmanager` 时整个进程以启动项管理器为入口（同文件 `66-72`）。
- 原版没有进程级 `asInvoker` 覆盖；它继承 `source/app.manifest:19` 的 `requireAdministrator`。首次启动时 UAC 一次，之后原版内的所有卸载、清理、注册表写入都复用这个已提升令牌。
- 原版确认是 **应用内对话框**（`BeginUninstallTaskWizard`、`MessageBoxes`、`JunkRemoveWindow`、自卸载确认等），不是受保护宿主自己的确认窗，也不是操作系统对单个动作的 UAC 确认。

### 2.2 普通卸载主线

1. 入口调用 `AppUninstaller.RunUninstall(selected, all, quiet)`（`source/BulkCrapUninstaller/Functions/AppUninstaller.cs:179`）。
2. 未开启 `AdvancedDisableProtection` 时，先对 `IsProtected` 目标弹警告并移除；开启后保护目标也可进入流程（同文件 `190-199`；保护开关在 `source/BulkCrapUninstaller/Forms/Wizards/BeginUninstallTaskWizard.cs:75` 还有一次检查）。这是“可配置警告”，不是新清理合同的硬阻断。
3. `BeginUninstallTaskWizard.Initialize` 接收选择并构建任务项（`BeginUninstallTaskWizard.cs:92-113`）；向导按步骤显示相关应用、运行中进程、设置和最终确认，点确认时 `button2_Click` 将结果交回（同文件 `48-54`、`134-198`）。
4. 返回 `AppUninstaller` 后，可选创建系统还原点、执行外部前置命令，再 `UninstallManager.CreateBulkUninstallTask(taskEntries, GetConfiguration(quiet))`、设置并发并 `status.Start()`（`AppUninstaller.cs:207-249`）。
5. 工作线程取任务并调用 `BulkUninstallEntry.RunUninstaller(...)`（`source/UninstallTools/Uninstaller/BulkUninstallTask.cs:133-185`，实际启动在 `BulkUninstallEntry.cs:283-294`）。可为 quiet 启动 `UninstallerAutomatizerDaemon`（`BulkUninstallTask.cs:140-142,229-237`），并可自动杀卡住的子进程、重试失败 quiet 任务（`BulkUninstallEntry.cs:375-391,448-493`）。

### 2.3 真正启动卸载器的地方

- `source/UninstallTools/Uninstaller/UninstallManager.cs:70-150` 的 `RunUninstaller`：
  - quiet 时解析 `QuietUninstallString`，否则解析 `UninstallString`（`78-111`）；解析失败还保留原始整串 `fallBack`（`93,109`），最终 `UseShellExecute=true` 交给 shell/系统启动（`126-132`）。
  - `RunUninstaller` 会直接启动注册表文本所代表的任意程序/脚本；这是原版能力的来源，也是新架构不能用它充当“受保护卸载”的原因。宿主当前只支持固定的 MSI、严格验证的直接 EXE、SdbInst、白名单 WindowsFeature、受限 StoreApp 五种机制（`source/BCU-agent.Host/UninstallMechanism.cs:11-18,36-42,103-223`）。
- `UninstallManager.cs:206-236,238-255`：MSI 模式由固定 GUID 生成 `MsiExec.exe /I{GUID}`、`/qb /X{GUID} REBOOT=ReallySuppress /norestart` 或 `/X{GUID}`，`UseShellExecute=false` 并 `StartAndWait`。
- `UninstallManager.cs:258-285`：`Modify` 解析 `ModifyPath`（同样来自清单）并带参数 `StartAndWait`。
- 完成判定在原版主要来自退出码/取消码/被杀状态（`BulkUninstallEntry.cs:395-453,474-491`），并未像宿主那样在动作后强制全量重新盘点并核对归因。

## 3. 原版全部真实变更入口

### 3.1 卸载、修改与外部命令

| 用户入口 | 绑定与实际调用 | 执行位置/确认 | 迁移判断 |
| --- | --- | --- | --- |
| 工具栏普通卸载 `toolStripButtonUninstall` | `MainWindow.Designer.cs:518` → `RunLoudUninstall`（`MainWindow.cs:1120-1123`）→ `AppUninstaller.RunUninstall(..., false)` | 原版已提权进程 → wizard 确认 → 子进程卸载器 | 安全模式应改为单目标受保护卸载；批量另设计 |
| 工具栏 quiet 按钮 `toolStripButton2` | `MainWindow.Designer.cs:524` → `RunQuietUninstall`（`MainWindow.cs:1125-1152`）→ `RunUninstall(..., true)` | 同上，优先 quiet 字符串/daemon | 宿主当前没有等价 quiet 语义；不能默默降级或回退旧路 |
| 工具栏修改 `toolStripButtonModify` | `MainWindow.Designer.cs:532` → `modifyToolStripMenuItem_Click`（`MainWindow.cs:1679-1682`）→ `AppUninstaller.Modify`（`AppUninstaller.cs:733-784`）→ `UninstallManager.Modify` | 原版已提权进程；保护项仅警告，`ModifyPath` 原样解析 | 宿主无 `modify` 高阶命令；安全模式先禁用或以后加类型化 modify |
| 基本操作菜单卸载/安静卸载 | `MainWindow.Designer.cs:1131,1140,1146` → 同上 `RunLoudUninstall` / `RunQuietUninstall` | 同上 | 与工具栏一起统一接管 |
| 列表右键卸载/安静卸载 | `MainWindow.Designer.cs:641,650,656` → `RunLoudUninstall` / `RunQuietUninstall` | 同上 | 右键也要替换；只加新菜单不消除旧右键风险 |
| 快捷键 | `MainWindow.cs:1167-1199`（`SetupHotkeys`）：`Delete` → 普通卸载；`Shift+Delete` → 安静卸载；`Ctrl+Shift+Delete` → `manualUninstallToolStripMenuItem`（即 AdvancedUninstall 清理）；`B` 创建注册表导出、`R` 打开 Regedit 等 | 通过菜单项点击进入同一批旧 handler | 隐藏按钮不够；快捷键、双路径都必须受安全模式门控 |
| 列表双击“卸载” | `MainWindow.cs:1237-1267`（`uninstallerObjectListView_CellEditStarting`），设置项 `UninstallLikeDoubleClick` 选择时 `RunLoudUninstall`（`1259-1260`；枚举见 `source/BulkCrapUninstaller/Forms/UninstallerListDoubleClickAction.cs:6-10`） | 旧直接卸载 | 安全模式需把双击动作改成受保护卸载或禁用 |
| 右键“手动卸载”/高级菜单 | `MainWindow.Designer.cs:662,1320` → `RunAdvancedUninstall`（`MainWindow.cs:1097-1118`）→ `AppUninstaller.AdvancedUninstall`（`AppUninstaller.cs:319-338`） | **名字容易误解：它不运行卸载器，只对所选应用扫描并清理残留**；仍走原版提权进程 | 归入清理迁移，不能当作卸载机制复制 |
| 高级操作 → MSI 安装/修改、卸载、安静卸载 | `MainWindow.Designer.cs:1311,1325` 及右键 `680,686`；handler `MainWindow.cs:884-897` → `AppUninstaller.UninstallUsingMsi`（`AppUninstaller.cs:473-525`）→ `UninstallManager.cs:206-223` | 原版已提权进程内 `StartAndWait`；保护项警告，单目标限制 | `/X` 可映射宿主 WindowsInstaller；`/I`（修改）与 `/qb`（安静）没有等价宿主命令，不可假装等价 |
| 卸载进度窗“手动卸载”按钮 | `source/BulkCrapUninstaller/Forms/Windows/UninstallProgressWindow.cs:397-423` 调用构造时传入的 `_uninstallManuallyAction`；回调由 `AppUninstaller.cs:249` 传入 `SearchForAndRemoveJunk` | 原版提权进程内直接清理选中条目 | 归入旧清理；安全路径下不能存在该回调 |
| 拖放目标窗口 `OpenTargetWindow` | `MainWindow.cs:1560-1575`：`AppUninstaller.GetApplicationsFromDirectories` 后直接 `RunUninstall(apps, all, true)` | 旧 quiet 批量卸载路径 | 安全模式禁用；以后可把匹配结果转成受保护意图 |
| 从目录卸载 `UninstallFromDirectory` | 菜单绑定 `MainWindow.Designer.cs:1426` → `MainWindow.cs:1604-1607` → `AppUninstaller.UninstallFromDirectory`（`AppUninstaller.cs:527-598`） | 选目录、`DirectoryFactory.TryCreateFromDirectory` 扫描，再逐个 `RunUninstaller(false,...).WaitForExit(60000)`（`557,576`）；不经过任务向导 | 高风险且宿主无对应扫描/发现命令；安全模式禁用，不应尝试“换壳”保留 |
| 修改 `ModifyPath` | 见工具栏修改；`AppUninstaller.cs:752-770` 检查保护/ModifyPath/进程后原样执行 | 旧直接执行 | 暂不在宿主范围；清单中明确标为不支持 |
| 外部前后置命令 | `AppUninstaller.cs:235-240,261-266,641-667`：读取设置中的多行命令，拆出文件名后 `StartAndWait` | 在已提权主进程中运行任意配置命令 | 安全模式禁用；若保留必须视作独立显式的高级策略，不能混入受保护卸载 |

### 3.2 清理：触发、扫描、选择、删除与备份

#### 触发入口

- **卸载后清理**：`AppUninstaller.RunUninstall` 在 `UninstallProgressWindow.ShowUninstallDialog` 期间通过回调允许“手动卸载”触发清理（`AppUninstaller.cs:242-249`；`UninstallProgressWindow.cs:39-47,397-423`）。进度窗关闭后，从 Completed、Invalid 或 Skipped 且注册项已不存在的目标中选残留目标；若用户在 `LookForJunkQuestion` 确认（`MessageBoxes.cs:169-193`），调用 `SearchForAndRemoveJunk`（`AppUninstaller.cs:251-259`）。
- **独立卸载/清理前的手动扫描**：`RunAdvancedUninstall` → `AppUninstaller.AdvancedUninstall` 直接解锁后调用 `SearchForAndRemoveJunk`（`AppUninstaller.cs:319-338`），不询问是否扫描，显示候选窗后直接清理。
- **工具 → 清理 Program Files 残留**：`MainWindow.cs:676-679` → `AppUninstaller.SearchForAndRemoveProgramFilesJunk`（`AppUninstaller.cs:448-471`）；用 `JunkManager.FindProgramFilesJunk` 扫描 `ProgramFilesOrphans`（`source/UninstallTools/Junk/JunkManager.cs:177-183`），候选同样进入 `JunkRemoveWindow`。

#### 候选发现与默认勾选

- `SearchForAndRemoveJunk` 调用 `JunkManager.FindJunk(selected, allValidUninstallers, ...)`（`AppUninstaller.cs:350-380`；入口 `JunkManager.cs:129-175`）。`FindJunk` 发现所有 `IJunkCreator`，逐目标扫描并加入 `target.AdditionalJunk`，最后 `CleanUpResults`（`JunkManager.cs:135-174`）。过滤仅做去重、排除系统/已知目录和排除 BCU 自身路径（同文件 `20-115`），不是完整安全证明。
- `JunkRemoveWindow.SetupListView` 在 `SetObjects` 后调用 `SelectUpTo(ConfidenceLevel.Good)`（`JunkRemoveWindow.cs:401-436`）；`SelectUpTo` 清空全部勾选，只勾 `GetConfidence() >= selectedConfidenceLevel`（同文件 `386-399`）。所以默认勾选 **Good 和 VeryGood**，不是只勾 VeryGood。
- 默认“隐藏低置信度”复选框为勾选（`JunkRemoveWindow.Designer.cs:109-110`）；`JunkListFilter` 隐藏原始置信度 `<0` 的项（`JunkRemoveWindow.cs:297-306`）。全部项都为负时仍勾选但禁用切换；混合时用户可关闭隐藏（同文件 `47-55,185-193`）。下拉框可重选到 `Questionable/Bad`，此时额外确认（同文件 `196-218`）。用户也可手工逐项勾选，**没有不可勾选的硬保护状态**。
- 候选详情只展示置信度正负分项（`JunkRemoveWindow.cs:248-277`），没有宿主合同里的 `SupportedCleanupType`、`ReviewState`、硬保护证据码和服务器端预检。

#### 点击确认后的实际动作

1. `buttonAccept_Click`（`JunkRemoveWindow.cs:63-140`）检查所选文件路径是否仍有运行进程（同文件 `68-70`；`AppUninstaller.cs:95-102,121-132`）。
2. 只要所选集中有任何非 `FileSystemJunk` 项，就按 `Settings.Default.BackupLeftovers`（Ask/Yes/No）提示或自动创建备份；用户取消目录选择则中止（`JunkRemoveWindow.cs:72-131`、`MessageBoxes.cs:73-98`）。只有文件时因认为回收站即备份而不提示备份（`JunkRemoveWindow.cs:72`）。
3. `CreateBackup` 在用户选择目录下建 `BCU Backup <time>` 并 `RunBackup`（同文件 `142-173,292-295,354-384`），后者只遍历 `SelectedJunk` 调用 `junkNode.Backup(targetdir)`；失败列表会询问是否继续。
4. 窗体 `DialogResult.OK` 后，`AppUninstaller.ShowJunkWindow` 重新取 `SelectedJunk`，再做运行进程检查（`AppUninstaller.cs:400-406`），然后按 `RunProcessJunk` 优先、`StartupJunkNode` 次之排序，逐项调用 **`junkNode.Delete()`**（同文件 `409-441`，调用在 `434`）。若 `AdvancedSimulate` 为真只睡眠（`426-429`）。
5. `Delete()` 异常仅写 `Console.WriteLine` 后继续（`AppUninstaller.cs:436-439`），最后只要窗口返回 OK 就返回 `true`（`444`）；没有逐项结构化状态、删除后重新枚举验证或可审计记录。随后外层只触发列表刷新（`AppUninstaller.cs:279-287`）。

#### 各类型的删除与备份真实行为

| 类型 | `Delete()` 的实际动作 | `Backup()` 的实际动作/缺口 |
| --- | --- | --- |
| `FileSystemJunk`（`source/UninstallTools/Junk/Containers/FileSystemJunk.cs`） | `22-25` 备份为空；`27-37` 调 VisualBasic `FileSystem.DeleteFile/DeleteDirectory(..., SendToRecycleBin, OnlyErrorDialogs)` | 假设回收站即备份；无隔离 ID、无回移验证、无跨卷/ADS/重解析/共享门检查 |
| `RegistryKeyJunk`（`RegistryKeyJunk.cs`） | `46-52` 打开父键 `DeleteSubKeyTree`；父键打开失败时 `key?.` 静默不删 | `39-44` 用 `RegistryTools.ExportRegistry` 导 `.reg`；不做删除前结构/值/安全描述符核对与读回 |
| `RegistryValueJunk`（`RegistryValueJunk.cs`） | `64-70` 打开键后 `DeleteValue`，失败打开静默 | `30-57` 仅 String/ExpandString 导出字符串值；MultiString、Binary、DWord、QWord、Unknown 落入 `Debug.Fail`/可能不备份，None 也不写。**无备份仍可能被删除** |
| `StartupJunkNode`（`StartupJunkNode.cs`） | `30-33` 调 `StartupEntryBase.Delete()`（注册表/启动文件夹/计划任务/服务等各自实现） | `23-28` 调 `Entry.CreateBackup`，能力取决于具体启动项类型 |
| `RunProcessJunk`（`RunProcessJunk.cs`） | `30-43` `Process.Start(info)` 且 `UseShellExecute=true`（`36-37`），等待退出；即执行候选携带的命令 | `25-28` 空实现；无备份、无撤销。在提权进程中风险最高 |

> 结论：原版清理是“按置信度默认勾选 + UI 自选 + 直接 Delete/可回收站/可选文件导出”的旧模型；新宿主是“候选合同 + 硬保护不可选 + 宿主进程内再次校验 + 隔离/读回/恢复 + 审计 + 结构化结果”的模型。两者不能共用一个删除执行器。

### 3.3 原版清理与当前受保护宿主清理的关键差距

| 维度 | 原版 `JunkRemoveWindow` 路径 | 当前 `BCU-agent.Host` 同会话清理 |
| --- | --- | --- |
| 权限 | 已提权原版主进程内 `Delete()`；`RunProcessJunk` 可直接执行命令 | 管理员受保护宿主内；仅识别出的类型进入宿主自有的 `FileQuarantineEngine` / `RegistryQuarantineEngine` |
| 触发范围 | 卸载后、进度窗手动、高级菜单、独立 Program Files 清理 | 仅 `UninstallAsync` 得到 `Verified`、归因允许且机制为 WindowsInstaller 或 DirectExecutable 时；SdbInst/WindowsFeature/StoreApp 不提供清理（`source/BCU-agent.Host/ProtectedHost.cs:78,138-139,219-245`） |
| 候选输入 | 当前 live 列表中挑目标后直接发现候选 | 卸载前由宿主冻结原始目标输入闭包（`ProtectedHost.cs:164-181`，`ScannerInputClosure.Capture`），卸载后新鲜扫描全量已装列表，再以宿主自己的原始目标副本调用 `JunkManager.FindJunk`（`source/BCU-agent.Host/ResidualDiscovery.cs:45-67`；`source/BCU-agent.Host/ProtectedHost.Cleanup.cs:45-69`） |
| 保护语义 | 统计置信度；负证据只是默认不勾/可隐藏，用户仍可勾 | `CleanupHardProtection` 按上游静态 `ConfidenceRecords` 身份硬阻断：DirectoryStillUsed、ExecutablesArePresent、ProgramNameIsStillUsed、PublisherIsStillUsed、UsedBySimilarNamedApp、IsStoreApp（`ResidualDiscovery.cs:25-38`）；`ReviewState` 区分默认勾选/复核/不支持/Blocked（同文件 `122-140`） |
| 自选与篡改防护 | UI 直接返回 `CheckedObjects`，无服务端逐项再校验 | 审阅只接受宿主候选对象引用；非候选对象、Blocked、Unsupported、硬保护或缺失引擎任一出现，整次清理在移动前 `Rejected`（`ProtectedHost.Cleanup.cs:90-120`）；随后逐项重新捕获身份（`122-175`）再执行隔离（`177-219`） |
| 文件/目录 | 文件/目录进回收站；普通文件不另备份 | 只支持宿主能力集内的普通文件、受限同卷普通目录；捕获失败含 ADS/重解析/不支持则标不支持；由宿主隔离并返回记录 |
| 注册表 | 选择性 `.reg` 导出，部分值类型无备份；永久删除 | 支持类型原样捕获/读回后隔离删除，不支持类型不删；恢复走宿主单独确认（`restore-backup`） |
| 其他类型 | 启动项、服务、计划任务、RunProcess 等均可 `Delete()` | 当前只把 File、Directory、RegistryKey、RegistryValue 视为可支持；RunProcess/Startup 等保持不支持，不调用原版 `Delete()` |
| 清理确认 | `JunkRemoveWindow` 的 Accept 是唯一确认；备份提示混在其中；完成后仅列表刷新 | 与卸载确认分开；`WinFormsCleanupReviewUi.Review` 返回自选后，宿主仍校验/捕获；结果写 `CleanupSessionResult`、动作审计与结果投影（`ProtectedHost.Cleanup.cs:77-88,177-219`；宿主命令 `source/BCU-agent.Host/Program.cs:64-82`） |

**迁移红线：** 原版普通 GUI/AI 不得把候选列表、路径、注册表位置或删除计划传给宿主或另一普通权限进程。宿主当前没有“按外部候选清单清理”的命令，也不应新增这种入口。独立“清理残留”功能（没有紧邻的已确认卸载）若要做，必须新增宿主高阶命令，由宿主自己重新发现目标、重新扫描、自己展示审阅并执行；不能把原版扫描结果发给普通进程删除，也不能在宿主外调用原版 `JunkRemoveWindow` 来清理。

### 3.4 其它直接写系统/生命周期的入口

| 入口 | 实际动作 | 代码定位 | 迁移建议 |
| --- | --- | --- | --- |
| 删除注册表卸载项：高级菜单 `deleteToolStripMenuItem`、右键 `deleteRegistryEntryContextMenuStripItem` | **不是只删列表行**：确认后对 `IsRegistered` 条目调用 `RegistryTools.RemoveRegistryKey(item.RegistryPath)`，使其从“已安装”变为未登记/孤立项；不运行卸载器、不备份 | `MainWindow.Designer.cs:772,1368` → `MainWindow.cs:731-764`（删除在 `755`） | 宿主没有该命令；安全模式禁用。若以后需要，应是显式、带警告/备份的宿主高阶“移除注册”能力，不能让 GUI 直接写注册表 |
| 重命名列表项 | `selected.Rename(newName)` 写注册表 `DisplayName`，不是仅 UI 备注 | `MainWindow.cs:1051-1090`；`UninstallManager.cs:21-34` | 安全模式禁用或以后做宿主类型化设置；低优先级 |
| 禁用所选应用的自启动 | 遍历 `StartupEntries` 设置 `entry.Disabled=true` | `MainWindow.cs:1532-1553` | 直接写系统；宿主无命令，安全模式禁用；后续可做宿主类型化启动项动作 |
| 高级操作 → 接管所有权 `takeOwnershipToolStripMenuItem` | 为所选安装/卸载目录动态生成子项；`TakeOwnership` 直接启动 `cmd.exe /c takeown ... && icacls ... && pause` | `MainWindow.cs:546-557,561-564` | 提权 shell 直接改 ACL；安全模式禁用/移出软件管理范围 |
| 工具 → 启动项管理器 `openStartupManagerToolStripMenuItem` | 打开 `StartupManagerWindow.ShowManagerDialog`；窗口内可删除启动项/服务/计划任务、启停、改 all-users、移到注册表、导出备份 | `MainWindow.cs:1515-1530`；`source/UninstallTools/Dialogs/StartupManagerWindow.cs:51-63,160-187,350-408,410-437` | 原版中这是直接变更，不只是查看器。安全模式先禁用或改成只读查看；完整迁移需要单独宿主启动项能力，工作量大，不应混进首轮 |
| Tweaks（系统调整/脚本模板） | `ApplicationUninstallerEntry.IsScriptTweak` 识别 `RatingId` 以 `Tweak-` 开头；`ScriptHelper` 为每项生成 `"ScriptHelper.exe" uninstall Tweak-...`；`ScriptFactory` 再把它们作为普通条目列出；真实卸载调用内置委托 `OnUninstall`，直接写 HKCU/HKLM、删除键或执行其他系统设置操作 | `source/UninstallTools/ApplicationUninstallerEntry.cs:194-195`；`source/UninstallTools/Factory/ScriptFactory.cs:47-91`；`source/ScriptHelper/Tweaks.cs:311-341,45-49,141-144,337-341`；`source/ScriptHelper/Program.cs:30-34` | **不属于第三方软件卸载/清理主范围**；安全模式禁用或从安全列表隐藏。不要让提权宿主执行 `ScriptHelper.exe uninstall`；如未来要保留，按每个 tweak 重建成宿主类型化白名单动作，成本高、收益低 |
| 工具 → 尝试安装 .NET 3.5 | 启动 `Dism.exe /Online /Enable-Feature /FeatureName:NetFx3 /All` | `MainWindow.cs:1718-1721` | Windows 系统功能启用，不在本轮第三方软件范围；安全模式禁用原入口 |
| 工具 → 磁盘清理 `cleanmgr.exe` | 启动系统磁盘清理 | `MainWindow.cs:1723-1726` | 外部 Windows 工具，不在本轮；可保留为明确的系统工具快捷键，但不属于宿主管理合同 |
| 工具 → 创建还原点 | 调 `SystemRestore.BeginSysRestore` | `MainWindow.cs:1889-1904` | 系统还原写入口，属于系统级辅助；不在本轮软件管理主范围，安全模式按产品选择禁用或标外部系统工具 |
| 工具 → 卸载疑难解答 diagcab | 启动内置 Microsoft diagcab | `MainWindow.cs:1781-1786` | 外部 Microsoft 修复工具，可能自行改系统；不是宿主动作，安全模式不纳入受保护路径 |
| 列表右键 `Run` 子菜单 | 对单条目枚举可执行文件，选择后 `PremadeDialogs.StartProcessSafely(e.ClickedItem.Text)` | `MainWindow.cs:1341-1359,1621-1624`（调用 `StartProcessSafely`） | 相当于以提权界面直接启动应用/卸载器；不属于受保护路径，安全模式禁用 |
| 导出可执行卸载脚本 | 文件 → 导出 `.bat` 时把 `QuietUninstallString` 或 `UninstallString` 原样写进 bat；导出 StoreApps `.ps1` 时写 `Remove-AppxPackage` 命令并另存 | `MainWindow.cs:1728-1747`（StoreApps）、`1749-1779`（batch）；绑定 `MainWindow.Designer.cs:947,953` | 当前不执行，但产物直接绕过宿主与 UAC 确认；安全模式应禁用或至少强警告为“旧版直接执行脚本，不属于受保护操作”。不应与普通数据导出归为同一风险 |
| 帮助 → 卸载 BC Uninstaller（自卸载） | 用户确认后启动自带 `unins000.exe`，随后 `Environment.Exit(0)` | `MainWindow.cs:1232-1235`；`AppUninstaller.cs:603-627`；菜单仅在 `Program.IsInstalled` 时启用（`MainWindow.cs:809-813`） | **BCU 自身生命周期，不属于本轮管理第三方软件**；可保留独立路径/由自身安装包要求 UAC，不接入管理第三方宿主，也不把它算作用户软件升级 |
| 帮助 → 检查更新 / 启动后台自动检查 | 原版 `UpdateGrabber` 用 HEAD 跟随 GitHub Release 重定向，比较 BCU 自身版本；同意后仅用浏览器打开 `LatestReleaseUrl` | `MainWindow.cs:664-674`；`source/BulkCrapUninstaller/Functions/Tools/UpdateGrabber.cs:23-71,90-129,134-160` | **这是 BCU 自身更新，不是第三方软件升级功能**；保持独立、只读检查+浏览器打开，不属于本轮第三方升级路径。不要与 Shared 的第三方 GitHub/Scoop 更新检查混用 |

## 4. 原版中可原样保留的只读/UI 能力

以下部分不直接修改外部软件系统状态（设置/缓存文件属于 UI 自身状态），建议保留原版实现与交互，不另造工作台：

- **盘点主列表**：`UninstallerListViewUpdater.ListRefreshThread` 调 `ApplicationUninstallerFactory.GetUninstallerEntries` 并维护 `AllUninstallers`（`source/BulkCrapUninstaller/Functions/ApplicationList/UninstallerListViewUpdater.cs:227-261`）；保留原版的 OLV 列表、分组、图标、排序和勾选。
- **筛选/搜索/高级列表**：原版 `UninstallerListConfigurator`、`FilterShow*`、过滤编辑框和列表刷新；`MainWindow.cs` 的各 `view*`/filter handler（例如 `1577-1638,1707-1709,1883-1887`）。保留原版查询语义；不要把 Shared 的只读过滤强塞进 OLV。
- **属性/证据详情**：`OpenProperties`（`MainWindow.cs:992-1000`）→ `PropertiesWindow.ShowPropertiesDialog`（`source/BulkCrapUninstaller/Forms/Helpers/PropertiesWindow.cs:54-70,102-110`）；保留概览、文件信息、注册表、证书标签。
- **剪贴板复制/导出数据**：`ClipboardCopyFullInformation/Guids/ProgramName/RegistryPath/UninstallString`（`MainWindow.cs:681-704`）、高级剪贴板复制入口（`MainWindow.cs:1594-1597`）、选中项导出（`MainWindow.cs:782-795`；`AppUninstaller.ExportUninstallers` 在 `60-77`）。这些写的是用户选择的导出文件/剪贴板，不改变已装软件；**例外是 3.4 的 `.bat/.ps1` 可执行脚本**。
- **注册表备份导出**：`CreateRegistryBackup`/`createBackupFileDialog_FileOk`（`MainWindow.cs:706-729`）把所选注册路径导出到用户指定 `.reg`，不改原注册表；可保留“只读取证/导出”，不要宣称它是隔离恢复。
- **打开位置/网页/在线查信息**：安装位置/来源/卸载器位置/关于页/在线搜索（`MainWindow.cs:907-978,1007-1028` 及搜索 handler 区间）。这些是启动 Explorer/浏览器，不是 BCU 自身变更；但 `openKeyInRegedit`（`MainWindow.cs:924-935`）打开外部 Regedit 后用户可在其中修改，应与 BCU 自己的写入区分。
- **主题、列宽、语言、字号、备注、评分、更新提示设置等**：保留原版设置与资源本地化体系。新增受保护入口的中文/本地化字符串应沿用原版资源机制或共享中文文案，不拆成另一套 UI 系统。
- **宿主状态、结果投影、审计/备份只读视图**：属于新增安全能力，不应替换主列表；应作为 `安全工具` 子菜单或独立对话框接入。只读显示副本不是授权。

## 5. 建议的目标架构

```text
原版 BulkCrapUninstaller.exe（普通权限主壳，asInvoker）
  ├─ 原版 OLV 列表 / 筛选 / 属性 / 主题 / 只读 UI ── 原样保留
  ├─ Shared 只读服务（盘点投影、Winget 只读预览、安装包检查、GitHub/Scoop 检查）
  ├─ Shared ProtectedUninstallSelection / HostLaunchPolicy
  │    （仅生成严格高阶参数；不引用 Host 实现、不执行卸载/删除）
  └─ ProcessStartInfo { UseShellExecute=true, Verb="runas" }
         │ 一次用户动作 → 一次 UAC → 独立的已安装/已签名 BCU-agent.Host
         ▼
  BCU-agent.Host（requireAdministrator）
    ├─ 自己新鲜盘点、重新解析真实目标/身份/机制
    ├─ 自己展示动作确认；用户确认
    ├─ 执行固定机制；动作后再新鲜盘点/归因
    ├─ 仅满足条件时进入同会话清理：自己扫描候选→自己审阅→自己隔离/恢复/审计
    └─ 受保护审计、备份记录、只读结果投影
```

### 5.1 硬边界

1. **原版主壳不直接改系统。** `BulkCrapUninstaller` 应从 `requireAdministrator` 改为 `asInvoker`（本仓库自己的清单不能再用共享 `source/app.manifest` 给主壳继承管理员；可像 `BCU-agent.Gui` 一样用项目自有 manifest），只有 Host 保持 `requireAdministrator`。在此之前，Phase 1 的“受保护”菜单只是额外入口，不能宣称主进程最小权限。
2. **普通权限进程只提交高阶意图。** 现有共享启动策略只允许严格格式的 `uninstall --app-id app-<16hex>`、`install --url ... --source ... [--sha256 ...]`、`install-winget --id ... --version ... [--source ...]`、`uninstall-winget --id ... --source ...`、`upgrade-winget --id ... --source ... --version ...`、`upgrade-github --app-id ... --repo ... --tag ... --asset ...`、`host-audit --limit N`、`list-backups`、`restore-backup --id <32hex>`（`source/BCU-agent.Shared/HostLaunchPolicy.cs:19-39,61-66,89-217,219-241`）。原版 UI 不得拼原始命令、路径、参数、候选清单或计划路径。
3. **入口只做身份映射。** Phase 1 `ProtectedUninstallSelection.Evaluate` 对原始 `ApplicationUninstallerEntry` 检查 null/多选/`IsProtected`/`SystemComponent`/`IsUpdate`/`IsValid`/`UninstallPossible`，随后仅以 `AppRecord.FromEntry(entry).Id` 构造 `uninstall --app-id`（`ProtectedUninstallLauncher` 在 `source/BCU-agent.Shared/ProtectedUninstallSelection.cs:33-70,102-167`）。ID 只是查找提示，宿主会用同一 `AppIdentity.Create` 规则新鲜扫描匹配（`source/BCU-agent.Shared/AppRecord.cs:131-160`；`source/BCU-agent.Host/ProtectedHost.cs:54-76`）。
4. **宿主永远重新核验、自己确认。** 不使用原版已提权进程中的 `ApplicationUninstallerEntry.RunUninstaller`、`UninstallUsingMsi`、`Modify`、`JunkManager` 的 `Delete()` 或原版确认窗作为授权。宿主不信任原始命令/路径；只在自身进程用可信机制运行或调用 Windows API（`UninstallMechanism.cs:34-223`；`WindowsHostPlatform.cs` 等宿主实现）。
5. **不自动回退，不假装等价。** 宿主未部署/未签名、UAC 被拒、用户取消、选中多条、类型不受宿主支持、状态改变、结果 Unverified：都只返回明确状态并停止，**不得改调原版旧卸载/清理或默认静默重试**。共享启动器的 UAC 取消识别在 `ProtectedUninstallSelection.cs:138-159`；宿主对确认后变更返回未验证/未启动在 `ProtectedHost.cs:148-162`。
6. **结果/审计/备份以宿主为准。** 宿主每次动作写受保护审计并产出 `HostReport`+结果投影（`source/BCU-agent.Host/Program.cs:36-63,192-218`）。原版 UI 只显示投影/历史；审计导出、备份列表、恢复仍需通过宿主命令并由宿主自己再次确认（`restore-backup` / `HostBackupService.Restore`）。显示副本可被当前用户修改，不能作为批准。
7. **清理必须宿主自驱。** 见 3.3。原版卸载入口被替换后，宿主自己的卸载流程已经包含“同一宿主会话、Verified 后单独审阅清理”（`ProtectedHost.cs:232-254`；`ProtectedHost.Cleanup.cs:45-220`）。原版 NEW 卸载完成后不得再调用 `SearchForAndRemoveJunk` 或弹出可执行删除的旧 `JunkRemoveWindow`；应展示宿主的结果/是否提供清理以及后续审计。独立清理需要另立宿主高阶意图并等待现有同会话路径验收。

### 5.2 原版入口到目标能力的映射建议

| 原版入口 | 近期安全模式行为 | 长期目标 |
| --- | --- | --- |
| 工具栏/菜单/右键/快捷键/双击的 loud、quiet 卸载 | 单选中且宿主就绪 → `ProtectedUninstallLauncher`；多选暂时拒绝并说明“当前一个动作只接受一个目标”；无宿主/不支持类型不回退 | 继续支持单目标；若要批量，设计队列或宿主多目标动作，但每个目标仍须独立可归因、可确认/可审计 |
| MSI 三种模式 | “卸载”可映射宿主 MSI；`/I` 修改、`/qb` 安静不映射，安全模式禁用并标明宿主暂不支持 | 若确需修改/安静，增加宿主类型化 `modify`/有边界的 quiet 策略并单独验收；不要用原始参数补回 |
| 外部前置/后置命令、从目录卸载、TargetWindow、Run 菜单、高级手动卸载的“卸载器执行”部分 | 禁用；若做 TargetWindow，仅把匹配结果转成受保护单目标意图 | 除明确高阶能力外永久留在旧版兼容模式之外；从目录扫描若保留应只读预览 |
| 卸载后 `SearchForAndRemoveJunk` / 进度窗手动清理 | 新受保护卸载不使用回调清理；清理只在宿主内由用户单独确认 | 原版删除/清理写路径退役；宿主负责候选/执行/恢复/审计 |
| 高级“手动卸载”`RunAdvancedUninstall`、独立清理 Program Files | 安全模式禁用旧清理窗口；提示暂不支持独立清理 | 新增宿主高阶“重新扫描残留”动作（如 `cleanup-orphans`），宿主自扫/自审阅；未实现前不能假装接入 |
| `DeleteRegistryEntries` | 安全模式禁用，不从 UI 直接删注册项 | 需要时设计宿主类型化“移除已卸载注册项”，显示后果与恢复；否则永久不提供 |
| 重命名、禁用自启动、StartupManager、TakeOwnership | 安全模式禁用或只读展示 | 逐项决定做成宿主类型化能力，或作为明确移出软件管理范围的功能；StartupManager 优先级低于卸载/安装/升级/清理 |
| Tweaks | 安全模式隐藏/禁用；标注“原版系统调整，不属于受保护软件管理” | 默认不移植；如保留只能是明确旧版功能，不应通过提权宿主执行任意脚本 |
| `.bat/.ps1` 可执行卸载脚本导出 | 安全模式禁用；旧模式至少强警告 | 可导出只读数据，不导出绕过宿主的可执行命令；若用户明确需要旧脚本，放旧版兼容模式外并永久标识 |
| 自更新、自卸载、系统磁盘清理/还原点/安装 .NET 3.5/修复工具 | 独立产品/系统工具路径，不属于第三方软件受保护变更 | BCU 自更新/自卸载保持独立生命周期；OS 工具可移除或明确外链，不能混入宿主结果 |

### 5.3 过渡期“安全模式 + 双路径”的具体规则

- **可以暂时双路径**，但必须满足：旧入口显式标为“旧版直接执行/高风险/当前在提权进程运行”，新入口明确“只提交受保护宿主并需 UAC”，两者视觉/文案可辨；不能把新按钮加在原版旧按钮旁却不标注旧按钮仍直接执行。
- **安全模式开关应默认开启**（至少在开发/预览构建；最终新用户默认），开启时禁用/隐藏所有旧直接写入：`AppUninstaller` 的 `RunUninstall/AdvancedUninstall/SearchForAndRemoveJunk/SearchForAndRemoveProgramFilesJunk/UninstallUsingMsi/UninstallFromDirectory/Modify`、直接设置 `RunExternalCommands`、MainWindow 的 `DeleteRegistryEntries/RenameEntries/disableAutostart/TakeOwnership`、StartupManager 写入、Tweaks、可执行脚本导出等。仅有菜单隐藏不够：快捷键、双击、进度窗回调、上下文菜单都可能绕过；需要在 UI 绑定和核心 handler 两处 fail-closed，并测试每个入口。
- **旧版兼容模式**只能是用户显式选择并确认的临时出口，文案要写清“真实变更可能绕过受保护宿主、使用当前提升的 BCU 进程，结果/恢复无宿主保证”；默认不要自动保存/静默沿用；不要给受保护动作失败时自动回退到它。
- **解除主程序管理员权限要与门控同阶段完成。** 推荐先完成安全模式覆盖和测试，再把原版 `BulkCrapUninstaller` 的清单切到 `asInvoker`，验证原版只读扫描/筛选/属性仍可用。仅改清单不够：HKCU 写、用户启动项、用户目录删除、Tweaks 的 HKCU 操作在普通权限下仍可能成功，必须由门控/删除旧代码阻止。
- **长期必须单一路径。** 最终删除旧直接写入代码、事件接线、旧清理窗口写入口，以及“旧版兼容模式”开关；产品内只存在受保护宿主这一条真实变更路径。少数明确独立的 BCU 自更新/自卸载、系统外部工具不属于第三方软件管理路径，应在 UI/文档中单列，不能借“例外”保留旧卸载/清理后门。

## 6. Phase 1 现状（增量、未验收）

当前工作树已出现下列 Phase 1 接入；本文仅记录代码存在，**不声称通过测试、已构建或已验收**：

- `source/BulkCrapUninstaller/BulkCrapUninstaller.csproj:51` 新增对 `BCU-agent.Shared` 的项目引用；`HostLaunchPolicy` 从独立原型移到 Shared，避免两套启动策略。
- `source/BulkCrapUninstaller/Forms/Windows/MainWindow.cs:217` 构造阶段调用 `InitializeProtectedUninstallIntegration()`。
- 新 partial `source/BulkCrapUninstaller/Forms/Windows/MainWindow.ProtectedUninstall.cs:30-98` 在原版主菜单插入顶层 `安全工具`，并添加“受保护卸载所选软件…”、宿主/选择状态、安全提示；原右键菜单保留，仅插入“受保护卸载（安全模式）…”项（`79-92`）。提权意图只经 `ProtectedUninstallLauncher.Submit`（同文件 `143-169`）。
- 选择/启动策略集中在 `source/BCU-agent.Shared/ProtectedUninstallSelection.cs`：单条真实选择、保护/系统/更新条件检查、`AppRecord.FromEntry(entry).Id`、`uninstall --app-id` 固定参数、宿主就绪检查、只构造 `ProcessStartInfo` 并调用 `Process.Start` 一次；UAC 取消码 1223 映射为取消且不重试（`102-167`）。`HostLaunchPolicy.CreateStartInfo` 使用 `UseShellExecute=true, Verb="runas"`（`source/BCU-agent.Shared/HostLaunchPolicy.cs:219-241`）。
- 对应测试文件当前存在：`source/BCU-agent.Tests/ProtectedUninstallIntegrationTests.cs`（本文未执行）。

**Phase 1 的已知边界：**

- 只是新增路径；原版所有旧卸载/清理绑定仍在（`MainWindow.Designer.cs` 和 `AppUninstaller.cs` 未删除旧行为），所以仍是双路径。
- 原版清单仍是 `source/app.manifest:19` 的 `requireAdministrator`；原版主进程仍是管理员，Phase 1 还没有实现“普通权限 GUI”。必须先完成旧路径门控或下线才能安全降权。
- 只接受恰好一个选择；批量/多选、quiet、MSI Modify、从目录/TargetWindow、清理、安装、升级、其他写入口均未迁移。
- 宿主仅覆盖有限机制，原版旧路径覆盖更多格式；差异必须由 UI 明确显示，不能用旧路径兜底。
- 宿主仍未部署/生产签名、未做真实 UAC/ACL/确认窗/端到端验收；独立 `BCU-agent.Gui` 的历史只读/原型测试不能替代原版集成验收。

## 7. 分阶段迁移清单与工作量

> 估算为一名熟悉代码的开发者的**粗略开发量级**，含单元测试/编译/静态代码复核，不含签名、受保护部署、真实 UAC/VM 破坏性验收和人工 UI 验收。清理、升级和启动项管理的不确定性最大。

| 阶段 | 直接可做的事 | 实现落点/复用 | 粗估 | 主要风险/验收重点 |
| --- | --- | --- | --- | --- |
| **Phase 1（已规划/当前工作树增量）** 安全工具→受保护卸载所选 | 审查现有增量；保证只生成严格单目标意图、宿主未就绪禁用、UAC 取消不重试、不引用旧执行代码 | `MainWindow.ProtectedUninstall.cs`、`Shared/ProtectedUninstallSelection.cs`、`HostLaunchPolicy.cs`、Host `uninstall --app-id` | 小（约 0.5–1 人日收尾） | 不要把“新增菜单”说成安全化完成；原版仍管理员且旧入口仍在；需真实主窗构建/自动化测试复核 |
| **Phase 2** 原版内结果/状态/审计/恢复 + 只读更新检查入口 | 在“安全工具”下加入：宿主状态、最近结果/历史、受保护审计导出、备份列表、恢复所选备份、GitHub/Scoop 只读检查；把 Existing Shared `HostResultStore`/presenter 逻辑迁入或抽共享，不引用独立 Gui 可执行 | `BCU-agent.Shared/HostResults.cs`、`HostReviewViews.cs`、Scoop/GitHub 服务；宿主 `host-audit/list-backups/restore-backup`（`Program.cs:36-63`）；原版菜单/对话框 | 小到中（约 2–4 人日） | 只读投影可被用户篡改；恢复仍须宿主确认；不要复制第二套业务 presenter；结果与旧执行历史分开 |
| **Phase 3** 收敛原版卸载入口 + 安全模式 + 降权 | 把工具栏、基本菜单、右键、快捷键、双击、进度窗等旧卸载入口统一导向受保护单目标流程；对暂不支持项明确拒绝且不回退；加全量 legacy 门控/默认安全模式；把 BCU 自有 manifest 改 `asInvoker` 并回归原版只读功能 | `MainWindow.cs`/Designer 绑定、`AppUninstaller.cs` 入口 guard、`MainWindow.ProtectedUninstall.cs`、Shared launch policy、项目自有 manifest | 中到大（约 5–10 人日） | 容易漏掉快捷键/双击/回调/从目录等隐藏路径；批量与 quiet/Modify 不匹配；降权后旧功能可能失败；必须逐入口测试并做真实 GUI/UAC 验收 |
| **Phase 4** 安装与升级接入原版 UI | 在安全子菜单/对话框接入：已验证文件安装、Winget 只读发现/预览、Winget 安装/卸载/显式升级、GitHub 显式升级；Scoop 只读检查先行，实际升级若涉及用户级可信执行另行设计；入口只提交严格高阶意图 | Shared 的 `WingetService`/`WingetInspection`/安装包检查/`GitHubUpdates`；Host 已有 `install`、`install-winget`、`uninstall-winget`、`upgrade-winget`、`upgrade-github`（`Program.cs:83-136`）；从独立 Gui 迁移/抽取纯 UI 逻辑，不保留两套业务 | 中到大（约 5–10 人日） | 多安装器/缺哈希/自定义源风险展示要真实带入原版；不能隐式升级；WinGet 归因可能 Unverified；Scoop 实际升级未实现且不能在提权宿主跑用户可写脚本；主壳降权后才能正确 UAC |
| **Phase 5** 清理迁移 | **5a** 让原版受保护卸载只走宿主同会话清理，不再回调旧 `SearchForAndRemoveJunk`，原版只展示宿主状态/结果；**5b** 独立 Tools 清理如保留，新增宿主自扫自审阅高阶命令并单独确认；**5c** 逐步退役 `JunkRemoveWindow` 写入路径与旧 `Delete()` 调用 | Host 现有 `ProtectedHost.Cleanup.cs`/`ResidualDiscovery.cs`/隔离引擎；Shared `CleanupCandidate` 结果；原版 UI 只读结果或宿主自有审阅；旧 `AppUninstaller.cs`/`JunkRemoveWindow.cs` 退役 | 大（约 8–15 人日；独立清理另需宿主设计与验收） | 最高破坏风险；现有宿主只支持部分机制/部分类型，覆盖缺口要明示；不能把候选列表发给普通进程；并发、ADS/重解析、注册表类型、恢复验证仍需真实 VM；绝不把旧 `Delete()` 接到宿主 |
| **Phase 6** 其它写入口收口 + 删除旧路径/开关 | 处置 `DeleteRegistryEntries`、重命名、禁用自启动、接管所有权、StartupManager、Tweaks、OS 工具、`Run` 菜单、脚本导出；能明确移出范围的从安全界面移除；最终删旧 handler/代码与兼容模式开关，单一宿主路径 | `MainWindow.cs` 上述 handler、`StartupManagerWindow.cs`、`ScriptHelper`、`AppUninstaller.cs` 余下写方法、Designer 绑定 | 中（约 3–8 人日；若完整实现启动项/注册设置宿主命令另增） | 长尾入口最容易漏；StartupManager 若要完整迁入是独立大块；Tweaks 不建议迁；必须做“旧写路径不可达”的代码审计与测试 |

**外部阻塞/验收门槛（不计入上表）：** 受保护宿主必须被可信签名、安装到管理员保护路径并完成 ACL/校验验收；真实 UAC 需用户亲自响应；破坏性清理/卸载必须在 VM/一次性夹具验收。当前这些均未有验收证据，不能把开发估算或单测当成“可对真实软件安全使用”。

## 8. 主要风险与缓解

1. **虚假的安全感（最高优先）**：原版主窗仍 `requireAdministrator`，旧按钮/快捷键仍在；新增“安全工具”容易被理解成整体已安全。缓解：UI 明示旧入口风险/安全模式；完成门控后再降权；不夸大当前状态。
2. **旧路径被遗漏**：真实变更分散在 Designer event、MainWindow handler、全局热键、双击、进度窗回调、UninstallTools/StartupManagerWindow/ScriptHelper。缓解：以第 3 节清单为验收矩阵，一行一测试/人工核对；最终删除旧代码而非只隐藏按钮。
3. **覆盖/语义不一致**：宿主只支持有限卸载机制和清理类型，原版支持更多原始字符串/quiet/Modify/目录/Tweaks/Startup/RunProcess。缓解：安全模式明确“当前宿主不支持”，不回退；按需求扩展宿主机制，而不是放宽为原始命令；quiet/Modify/批量分别决策。
4. **身份映射失败或指向错误对象**：原版扫描设置、提权上下文/清单与宿主 `BcuSoftwareScanner` 不完全一致；`AppIdentity` 对目录型条目依赖版本/卸载串。缓解：映射后由宿主全量新扫唯一匹配；无匹配/多种匹配拒绝；不要用显示名/路径模糊匹配，不在 UI 侧“修正”id。
5. **清理业务与安全双失败**：旧 `RunProcessJunk` 执行命令、注册表值无备份、文件只进回收站；宿主清理仅同会话部分机制且未真实验收。缓解：禁止复用旧 Delete；维持宿主独立扫描/候选/校验/隔离/审计；先同会话，再考虑独立清理；真实 VM 验收前不开放破坏性使用。
6. **界面与验证碎片化**：独立 `BCU-agent.Gui` 与宿主 `WinFormsApprovalUi`/`WinFormsCleanupReviewUi` 的字符串、主题和交互可能与原版割裂。缓解：主壳使用原版设计语言与本地化资源；宿主自己的安全确认窗可保留（信任边界需要），但新入口中文/本地化一致；停止扩展独立 Gui。
7. **测试假阳性**：没有真实签名/部署/UAC 时，单测只证明策略和模拟状态机；主窗构造、真实点击、实际扫描和跨进程结果仍未验证。缓解：区分代码/测试/真实验收；在一次性 VM 完成签名部署、UAC、ACL、确认和结果读回验收。

## 9. 开发执行顺序建议（可直接照做）

1. **先审 Phase 1**：只做原版增量，不删除旧入口；补齐/运行原版集成测试并记录真实状态；在 UI/文档注明旧受保护入口仍在过渡期。
2. **下一步做 Phase 2 的只读闭环**：在 `安全工具` 下先显示宿主状态、最近结果/历史、导出只读审计、列出/恢复备份、GitHub/Scoop 只读检查；让用户能看见受保护动作的结果和恢复能力，再推动更多写入迁移。
3. **并行准备安全模式门控**：编写第 3 节入口矩阵；先把所有旧直接写入接上统一 fail-closed 策略并可测，再切原版主壳为 `asInvoker`；不要先降权再补门控。
4. **完成卸载收敛**：以单目标受保护卸载替换旧卸载入口，保留明确差异说明（批量、quiet、Modify、从目录、TargetWindow、不支持机制）；此步完成后开始下一批安装/升级 UI。
5. **再做安装/升级**：直接复用 Shared 只读服务和既有宿主命令，把独立 Gui 的纯逻辑抽到共享层或原版对话框，避免复制两套业务；Scoop 实际升级继续单独设计用户级可信执行。
6. **最后迁清理和其它写入口**：先用宿主同会话清理替代旧卸载后清理并退役旧 Junk 写入路径；再评估独立清理高阶命令；最后移除 `DeleteRegistryEntries` 等长尾旧写代码与安全模式开关，完成单一路径。

以上顺序把“可见的用户价值（安全卸载、结果/恢复）”和“减小误伤风险（旧路径门控、宿主验收）”交替推进；任何阶段都不得把单测/代码存在写成真机安全可用。

## 10. 验收更新（父代理独立复核）

- 原版 `source/BulkCrapUninstaller/BulkCrapUninstaller.csproj` 已成功构建，产出 `bin\Release\AnyCPU\BCUninstaller.exe` 与 `BCUninstaller.dll`；同目录 `bcu-agent.exe`/`bcu-agent-gui.exe`/`bcu-agent-host.exe` 仍在，CLI `version` 可运行。
- 独立执行全套 MSTest：178 通过、0 失败、0 跳过。新增测试使用 fake starter/inspect，不调用真实 `Process.Start`/`InspectProduction` 生产路径，未实例化实际原版窗口。
- 原版仍是 `requireAdministrator`：非提权启动挂在 UAC，未取得真实主窗口截图/菜单点击验收；不能宣称原版已可用于真实软件变更。
- 本阶段只证明：共享严格启动策略已供原版接入、原版可以编译、新受保护卸载路径的策略/取消/拒绝/不重试逻辑有测试。旧卸载/清理/注册表写入仍在，原版降权与安全模式门控是下一步要解决的核心问题。

## 11. 安全模式 + 降权 + 卸载改接验收更新

- 原版项目自有 `source/BulkCrapUninstaller/app.manifest` 为 `asInvoker`；共享 `source/app.manifest` 与 `source/BCU-agent.Host/host.manifest` 仍 `requireAdministrator`。
- 父代理在非提权状态实际启动 `BCUninstaller.exe`，无 `consent.exe`/UAC，窗口标题 `Bulk Crap Uninstaller v6.3 便携 x64`，原版中文界面正常加载，状态栏显示“安全模式：已开启（旧版直接写入已禁用）”。（首次运行的欢迎向导/资讯弹窗属于原版原有行为，只做关闭，不涉及软件变更。）
- `OriginalBcuSafetyMode` 强制开启且无 UI/设置/环境关闭开关；`AppUninstaller` 的旧直接写入方法全部在入口 fail-closed，MainWindow 旧写 handler 也有守卫，`/startupmanager`、`/sm` 入口被拒绝。
- 父代理在运行中的原版里只读选中 `Obsidian` 并使用 UI Automation 实读：
  - 基本操作：“卸载”“静默卸载”启用（均只提交受保护宿主）；“修改”禁用。
  - 高级操作：“手动卸载”、重命名、禁用自启动、删除注册表键、Regedit 打开键、取得所有权禁用；“创建备份”只读导出保留；“使用MsiExec卸载”仅“卸载(/X)”启用并改接受保护流程，“安装或配置(/I)”“静默卸载(/X /qb)”禁用。
  - 文件：普通数据导出启用；`.bat`、`.ps1` 可执行卸载脚本导出禁用。
  - 工具：启动项管理器、Program Files 清理、TargetWindow、从目录卸载、疑难解答、磁盘清理、.NET 3.5、还原点、应用和功能、系统还原禁用；设置可用。
  - 帮助：卸载 BCU 自己禁用；帮助/向导/更新/反馈/重置设置/关于保留；调试项隐藏。
- 实际截图见忽略目录 `artifacts/ui-review/original-independent-main-final.png` 与 `original-independent-safety-menu.png`。
- 全套测试 **187 通过**。安全模式为强制开启，暂时没有旧版兼容模式出口；旧直接写源码尚未删除而是多层门控阻断。下一步需把安装、升级、清理确认、结果/审计/恢复等真正的安全能力作为原版内菜单或对话框接入；当前未部署宿主，受保护路径仍禁用，不能声称真机可变更。

## 12. 原版内原生功能对话框验收更新

- 原版 `安全工具` 菜单在既有两个条目后继续新增：
  - `检查所选应用更新（只读）…` → `SafeOperations/AppUpdateDialog`；
  - `安装与升级…` → `SafeOperations/InstallUpgradeDialog`；
  - `结果、审计与恢复…` → `SafeOperations/HostCenterDialog`。
- 三者均为普通权限原版主窗口拥有的原生中文模态对话框；不引用独立 `BCU-agent.Gui` 可执行项目，只复用 Shared 服务与严格 `HostLaunchPolicy`。
- `AppUpdateDialog`：当前所选单个原版应用 → `AppRecord.FromEntry`，GitHub 官方发布只读检查 + Scoop 本地清单只读检查；无映射禁用/不请求；GitHub 资产/版本/仓库满足条件且宿主已就绪时，只提交 `upgrade-github --app-id --repo --tag --asset`。Scoop 无实际升级入口。
- `InstallUpgradeDialog`：两页签；已验证安装包（HTTPS URL/来源/SHA256、仅检验/预览/受保护安装）；Winget（任意已注册源、只读搜索、精确版本预览及多安装器/缺哈希/自定义源风险、受保护安装/卸载/显式升级）。所有真实动作只经 `HostLaunchPolicy` 严格参数 + runas 宿主；缺宿主禁用，UAC 取消不重试。
- `HostCenterDialog`：宿主就绪状态、结果投影/历史、审计/备份显示副本；`host-audit`、`list-backups`、`restore-backup` 仅经严格宿主命令与宿主确认/核验。显示副本不是批准；旧结果不冒充本次结果。
- 父代理实际从最终原版菜单打开三个对话框并截图：更新（含 populated 样例）、安装/Winget 两页、宿主结果，在 200% DPI 下关键文字均完整显示。此前发现并修复：更新/结果对话框文本半行裁切（改用显式物理像素缩放和整行框高），安装/Winget 的分组内容因 `AutoSize` 容器内的 `Dock=Fill` 子布局塌陷（改为自动测量内容根），来源类型下拉截断（加宽）。
- 最终全套 **208 通过**；共同输出含 `BCUninstaller.exe` 与 CLI/GUI/Host。DSH 只读盘点仍为 398。
- 仍未验收/未完成：宿主未部署，全部宿主启动按钮禁用，真实 UAC/安装/卸载/升级/恢复未执行；Scoop 实际升级未实现；原版未新增独立残留清理入口——清理按既定边界仅在同一受保护宿主卸载会话内单独确认，由宿主自有审阅窗处理，原版“结果、审计与恢复”展示宿主清理结果；旧直接写代码仍在多层门控之后，最终应删除并与单一路径收敛。
