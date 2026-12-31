<#
    BCU Agent development-only uninstaller.
    Removes only this development installation identified by the admin-protected marker at
    %ProgramData%\BCU Agent\dev-install.json. By default it preserves audit logs, quarantine
    backups and the data directory; pass -RemoveData to remove the whole ProgramData data root.
    Removes only the test certificate thumbprint(s) recorded by this installer, after checking
    each certificate's Subject is exactly the expected development certificate subject.
#>
[CmdletBinding()]
param(
    [switch]$RemoveData
)
$ErrorActionPreference = 'Stop'

$DevSubject = 'CN=BCU Agent Development Test'
$SidType = [System.Security.Principal.SecurityIdentifier]

function Write-Step([string]$Message) { Write-Host ("[BCU Agent Dev Uninstaller] " + $Message) -ForegroundColor Cyan }
function Write-Ok([string]$Message) { Write-Host ("  OK: " + $Message) -ForegroundColor Green }
function Fail([string]$Message) { throw $Message }

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Get-RequiredFolder([Environment+SpecialFolder]$Folder, [string]$Label) {
    $path = [Environment]::GetFolderPath($Folder)
    if ([string]::IsNullOrWhiteSpace($path) -or -not [IO.Path]::IsPathRooted($path)) { Fail "$Label 路径为空或无效：'$path'" }
    return [IO.Path]::GetFullPath($path)
}

function Assert-NoReparsePoints([string]$FullPath, [string]$Label) {
    $normalized = [IO.Path]::GetFullPath($FullPath)
    $root = [IO.Path]::GetPathRoot($normalized)
    $current = $root
    $segments = $normalized.Substring($root.Length).Split([char[]]@('\','/'), [StringSplitOptions]::RemoveEmptyEntries)
    foreach ($segment in $segments) {
        $current = [IO.Path]::Combine($current, $segment)
        if (Test-Path -LiteralPath $current) {
            $attrs = [IO.File]::GetAttributes($current)
            if (($attrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Fail "$Label 路径包含重解析点/junction，拒绝继续：$current" }
        }
    }
}

function Get-TreeObjectsNoReparse([string]$Root) {
    $list = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $Root)) { return $list.ToArray() }
    $rootAttrs = [IO.File]::GetAttributes($Root)
    if (($rootAttrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Fail "路径是重解析点/junction，拒绝继续：$Root" }
    $stack = New-Object System.Collections.Generic.Stack[string]
    $stack.Push($Root)
    while ($stack.Count -gt 0) {
        $current = $stack.Pop()
        $list.Add($current)
        $attrs = [IO.File]::GetAttributes($current)
        if (($attrs -band [IO.FileAttributes]::Directory) -ne 0) {
            $children = $null
            try { $children = [IO.Directory]::GetFileSystemEntries($current) }
            catch { Fail "无法枚举目录（可能权限异常或对象消失）：$current（$($_.Exception.Message)）" }
            foreach ($child in $children) {
                $childAttrs = [IO.File]::GetAttributes($child)
                if (($childAttrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Fail "目录树中发现重解析点/junction，拒绝继续：$child" }
                if (($childAttrs -band [IO.FileAttributes]::Directory) -ne 0) { $stack.Push($child) }
                else { $list.Add($child) }
            }
        }
    }
    return $list.ToArray()
}

function Stop-InstalledProcesses([string]$AppRoot, [string]$HostRoot) {
    $prefixes = @($AppRoot.TrimEnd('\') + '\', $HostRoot.TrimEnd('\') + '\')
    foreach ($name in @('BCUninstaller', 'UniGetUI', 'uniget', 'pinget', 'bcu-agent-host')) {
        foreach ($proc in @(Get-Process -Name $name -ErrorAction SilentlyContinue)) {
            $path = $null
            try { $path = $proc.Path } catch { $path = $null }
            if ($path -and ($prefixes | Where-Object { $path.StartsWith($_, [System.StringComparison]::OrdinalIgnoreCase) })) {
                Write-Step "停止已安装实例 $name (PID $($proc.Id))：$path"
                try { Stop-Process -Id $proc.Id -Force -ErrorAction Stop } catch { Fail "无法停止 $name (PID $($proc.Id))：$($_.Exception.Message)" }
            }
        }
    }
}

function Remove-UninstallRegistryEntry {
    $parentPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'
    $child = 'BCUAgentDevelopment'
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $parent = $base.OpenSubKey($parentPath, $true)
        if ($parent) {
            try {
                $existing = $parent.OpenSubKey($child, $false)
                if ($existing) {
                    $existing.Dispose()
                    $parent.DeleteSubKeyTree($child, $false)
                    Write-Ok '已移除开发版卸载注册项'
                }
            } finally { $parent.Dispose() }
        }
    } finally { $base.Dispose() }
}

function Get-CertificateStorePath([string]$Store, [string]$Thumbprint) {
    return 'Cert:\LocalMachine\' + $Store + '\' + $Thumbprint.ToUpperInvariant()
}

function Assert-OwnCertificatesRemovable([string]$PrimaryThumb, [string[]]$PendingThumbs) {
    # Read-only preflight. Every matching certificate in every store must have the exact expected
    # development Subject and the same thumbprint. If any store holds a mismatching certificate,
    # refuse BEFORE any file is removed (marker may have been tampered with).
    $allThumbs = @($PrimaryThumb) + @($PendingThumbs) | Select-Object -Unique
    foreach ($thumb in $allThumbs) {
        if ($thumb -notmatch '^[0-9A-Fa-f]{40}$') { Fail "证书指纹格式无效：'$thumb'；未删除任何内容。" }
        foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
            $certPath = Get-CertificateStorePath $store $thumb
            if (Test-Path -LiteralPath $certPath) {
                $cert = Get-Item -LiteralPath $certPath
                if ($cert.Thumbprint.ToUpperInvariant() -ne $thumb.ToUpperInvariant() -or [string]$cert.Subject -cne $DevSubject) {
                    Fail "拒绝删除证书：LocalMachine\$store 中指纹 $thumb 的证书主体/指纹与本产品开发证书不一致（实际 subject=$($cert.Subject)，thumb=$($cert.Thumbprint)）；未删除任何证书/文件。"
                }
            }
        }
    }
}

function Remove-OwnCertificates([string]$PrimaryThumb, [string[]]$PendingThumbs) {
    Assert-OwnCertificatesRemovable $PrimaryThumb $PendingThumbs
    $allThumbs = @($PrimaryThumb) + @($PendingThumbs) | Select-Object -Unique
    $failures = New-Object System.Collections.Generic.List[string]
    foreach ($thumb in $allThumbs) {
        # Re-validate each store immediately before deleting that store's certificate.
        foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
            $certPath = Get-CertificateStorePath $store $thumb
            if (-not (Test-Path -LiteralPath $certPath)) { continue }
            try {
                $cert = Get-Item -LiteralPath $certPath
                if ($cert.Thumbprint.ToUpperInvariant() -ne $thumb.ToUpperInvariant() -or [string]$cert.Subject -cne $DevSubject) {
                    Fail "拒绝删除证书：LocalMachine\$store 中的证书不再是预期开发证书（$thumb）；未继续删除该证书/文件。"
                }
                Remove-Item -LiteralPath $certPath -Force -ErrorAction Stop
                Write-Ok "已从 LocalMachine\$store 移除开发测试证书 $thumb"
            } catch {
                $failures.Add("$store/$thumb：$($_.Exception.Message)")
            }
        }
    }
    # Verify absence after every deletion; never swallow errors.
    foreach ($thumb in $allThumbs) {
        foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
            $certPath = Get-CertificateStorePath $store $thumb
            if (Test-Path -LiteralPath $certPath) { $failures.Add("$store/$thumb 删除后证书仍存在") }
        }
    }
    if ($failures.Count -gt 0) {
        Fail ("未能完全移除开发测试证书：" + ($failures -join '; ') + "。安装标记与数据已保留，可在修复后重试；请检查受保护卸载脚本仍存在时重新运行，或由管理员手工清理上述开发测试证书。")
    }
    Write-Ok '所有记录在案的开发测试证书已从 Root/TrustedPublisher/My 移除并复验。'
}

function Remove-ExpectedProductDirectory([string]$Path, [string]$Label, [System.Collections.Generic.List[string]]$Problems) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $item = Get-Item -LiteralPath $Path -Force
    if ($item.PSIsContainer -ne $true) { $Problems.Add("$Label 不是目录，未删除：$Path"); return }
    try { [void](Get-TreeObjectsNoReparse $Path) }
    catch { $Problems.Add("$Label 含重解析点/无法安全枚举，未删除：$Path（$($_.Exception.Message)）"); return }
    try {
        Remove-Item -LiteralPath $Path -Recurse -Force -ErrorAction Stop
        Write-Ok "已移除${Label}：$Path"
    } catch {
        $Problems.Add("$Label 删除失败：$Path（$($_.Exception.Message)）")
    }
}

function Remove-ProductBackupDirs([string]$Parent, [string]$Pattern, [string]$Label, [System.Collections.Generic.List[string]]$Problems) {
    if (-not (Test-Path -LiteralPath $Parent -PathType Container)) { return }
    foreach ($child in @(Get-ChildItem -LiteralPath $Parent -Force)) {
        if ($child.Name -notmatch $Pattern) { continue }
        if ($child.PSIsContainer -ne $true) { $Problems.Add("$Label 残留 $($child.Name) 不是目录，未删除：$($child.FullName)"); continue }
        try { [void](Get-TreeObjectsNoReparse $child.FullName) }
        catch { $Problems.Add("$Label 残留含重解析点/无法枚举，未删除：$($child.FullName)（$($_.Exception.Message)）"); continue }
        try {
            Remove-Item -LiteralPath $child.FullName -Recurse -Force -ErrorAction Stop
            Write-Ok "已安全清理本产品升级残留：$($child.FullName)"
        } catch {
            $Problems.Add("$Label 升级残留删除失败：$($child.FullName)（$($_.Exception.Message)）")
        }
    }
}

# -------------------- Validation (read-only) --------------------
if (-not (Test-IsAdministrator)) {
    Write-Host '需要管理员权限：请右键“以管理员身份运行”64 位 Windows PowerShell，再执行卸载脚本。' -ForegroundColor Red
    Write-Host '本脚本不会自动提权；也可以从“应用和功能”的 BCU Agent（开发测试版）卸载项启动（其 UninstallString 会请求 UAC）。' -ForegroundColor Red
    exit 1
}
if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) {
    Write-Host '请使用 64 位 Windows PowerShell 运行卸载脚本。' -ForegroundColor Red
    Write-Host '32 位 PowerShell 会把 Program Files 解析为 Program Files (x86)，无法定位受保护宿主/卸载脚本；请使用 64 位 Windows PowerShell。' -ForegroundColor Red
    exit 1
}

$programFiles = Get-RequiredFolder ([Environment+SpecialFolder]::ProgramFiles) 'ProgramFiles'
$commonData = Get-RequiredFolder ([Environment+SpecialFolder]::CommonApplicationData) 'ProgramData'
$localAppData = Get-RequiredFolder ([Environment+SpecialFolder]::LocalApplicationData) 'LocalApplicationData'
$programsDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
$desktopDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)

# Fixed expected paths derived from the current (elevated) user's profile, never suffix-only matches.
$expectedLocalRoot = [IO.Path]::GetFullPath((Join-Path $localAppData 'Programs\BCU Agent'))
$expectedAppRoot = [IO.Path]::GetFullPath((Join-Path $expectedLocalRoot 'app'))
$expectedHostParent = [IO.Path]::GetFullPath((Join-Path $programFiles 'BCU Agent'))
$expectedHostRoot = [IO.Path]::GetFullPath((Join-Path $expectedHostParent 'host'))
$expectedProtectedUninstaller = [IO.Path]::GetFullPath((Join-Path $expectedHostParent 'uninstall.ps1'))
$expectedDataRoot = [IO.Path]::GetFullPath((Join-Path $commonData 'BCU Agent'))
$markerPath = Join-Path $expectedDataRoot 'dev-install.json'

$dataRoot = $expectedDataRoot
$appRoot = $expectedAppRoot
$installRoot = $expectedLocalRoot
$hostRoot = $expectedHostRoot

foreach ($pair in @(
    @($appRoot, '应用目录'), @($installRoot, '安装根'), @($hostRoot, '宿主目录'), @($expectedHostParent, '宿主父目录'),
    @($dataRoot, '数据目录'), @($markerPath, '安装 marker'), @($expectedProtectedUninstaller, '受保护卸载脚本')
)) { Assert-NoReparsePoints $pair[0] $pair[1] }

if (-not (Test-Path -LiteralPath $markerPath -PathType Leaf)) {
    Write-Host "未找到受保护的安装标记：$markerPath" -ForegroundColor Red
    Write-Host '未删除任何应用、文件或证书。可能尚未安装开发版，或该目录已被手工删除；请先核对安装位置。' -ForegroundColor Red
    exit 1
}
try {
    $marker = Get-Content -LiteralPath $markerPath -Raw -Encoding UTF8 | ConvertFrom-Json
} catch {
    Write-Host "安装标记无法读取或格式无效：$($_.Exception.Message)" -ForegroundColor Red
    Write-Host '为避免误删，未执行卸载。' -ForegroundColor Red
    exit 1
}

# Strict marker validation before any mutation. Marker shortcut paths are intentionally ignored.
if ($null -eq $marker -or -not ($marker.DevSelfSigned -is [bool]) -or -not $marker.DevSelfSigned -or [string]$marker.Product -cne 'BCU Agent Development' -or
    [string]$marker.CertificateSubject -cne $DevSubject -or [string]$marker.CertificateThumbprint -notmatch '^[0-9A-Fa-f]{40}$') {
    Fail '安装标记的产品/自签标志/证书主体/指纹校验失败；未删除任何内容。'
}
if ([string]::IsNullOrWhiteSpace([string]$marker.AppInstallRoot) -or [string]::IsNullOrWhiteSpace([string]$marker.InstallRoot) -or
    [string]::IsNullOrWhiteSpace([string]$marker.HostInstallRoot) -or [string]::IsNullOrWhiteSpace([string]$marker.DataRoot) -or
    [string]::IsNullOrWhiteSpace([string]$marker.UninstallScript)) {
    Fail '安装标记缺少必要的路径字段；未删除任何内容。'
}
$markerAppRoot = [IO.Path]::GetFullPath([string]$marker.AppInstallRoot)
$markerInstallRoot = [IO.Path]::GetFullPath([string]$marker.InstallRoot)
$markerHostRoot = [IO.Path]::GetFullPath([string]$marker.HostInstallRoot)
$markerDataRoot = [IO.Path]::GetFullPath([string]$marker.DataRoot)
$markerUninstaller = [IO.Path]::GetFullPath([string]$marker.UninstallScript)
if (-not [string]::Equals($markerAppRoot, $expectedAppRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的 AppInstallRoot 不是当前用户 LocalAppData\Programs\BCU Agent\app：$markerAppRoot；未删除任何内容。"
}
if (-not [string]::Equals($markerInstallRoot, $expectedLocalRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的 InstallRoot 不是当前用户的 Programs\BCU Agent：$markerInstallRoot；未删除任何内容。"
}
if (-not [string]::Equals($markerHostRoot, $expectedHostRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的宿主路径不是预期目录：$markerHostRoot；未删除任何内容。"
}
if (-not [string]::Equals($markerDataRoot, $expectedDataRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的数据目录不是预期目录：$markerDataRoot；未删除任何内容。"
}
if (-not [string]::Equals($markerUninstaller, $expectedProtectedUninstaller, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的卸载脚本路径不在管理员受保护目录（应为 $expectedProtectedUninstaller）：$markerUninstaller；未删除任何内容。"
}
$primaryThumb = ([string]$marker.CertificateThumbprint).ToUpperInvariant()
$pendingThumbs = @()
if ($marker.PendingUninstallCertificateThumbprints) {
    foreach ($pendingValue in @($marker.PendingUninstallCertificateThumbprints)) {
        if ([string]$pendingValue -notmatch '^[0-9A-Fa-f]{40}$') { Fail "安装标记中的待清理证书指纹格式无效：'$pendingValue'；未删除任何内容。" }
        $pendingThumbs += ([string]$pendingValue).ToUpperInvariant()
    }
    $pendingThumbs = @($pendingThumbs | Select-Object -Unique)
}
# Refuse early if any matching store certificate has an unexpected Subject (tampered marker defense).
Assert-OwnCertificatesRemovable $primaryThumb $pendingThumbs

Write-Step '停止该安装路径下的 BCU/UniGetUI/宿主进程（不停止其他位置同名进程）'
Stop-InstalledProcesses $appRoot $hostRoot

$cleanupProblems = New-Object System.Collections.Generic.List[string]

Write-Step '移除固定预期路径的快捷方式与开发版卸载注册项'
$fixedShortcuts = @()
if (-not [string]::IsNullOrWhiteSpace($programsDir)) { $fixedShortcuts += [IO.Path]::GetFullPath((Join-Path $programsDir 'BCU Agent 开发版.lnk')) }
if (-not [string]::IsNullOrWhiteSpace($desktopDir)) { $fixedShortcuts += [IO.Path]::GetFullPath((Join-Path $desktopDir 'BCU Agent 开发版.lnk')) }
foreach ($shortcut in @($fixedShortcuts | Select-Object -Unique)) {
    if (-not (Test-Path -LiteralPath $shortcut)) { continue }
    $shortcutAttrs = [IO.File]::GetAttributes($shortcut)
    if (($shortcutAttrs -band [IO.FileAttributes]::Directory) -ne 0) { $cleanupProblems.Add("快捷方式路径是目录，未删除：$shortcut"); continue }
    try {
        Remove-Item -LiteralPath $shortcut -Force -ErrorAction Stop
        Write-Ok "已移除快捷方式：$shortcut"
    } catch { $cleanupProblems.Add("移除快捷方式失败：$shortcut（$($_.Exception.Message)）") }
    if (Test-Path -LiteralPath $shortcut) { $cleanupProblems.Add("快捷方式删除后仍存在：$shortcut") }
}
Remove-UninstallRegistryEntry

Write-Step '移除 app、宿主以及本产品升级残留（host.old-*/app.old-*）'
Remove-ExpectedProductDirectory $appRoot '应用目录' $cleanupProblems

if (Test-Path -LiteralPath $installRoot) {
    if (-not (Test-Path -LiteralPath $installRoot -PathType Container)) {
        $cleanupProblems.Add("安装根不是目录，未删除：$installRoot")
    } else {
        $legacyUninstaller = Join-Path $installRoot 'uninstall.ps1'
        if (Test-Path -LiteralPath $legacyUninstaller) {
            $legacyItem = Get-Item -LiteralPath $legacyUninstaller -Force
            if ($legacyItem.PSIsContainer -or (($legacyItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
                $cleanupProblems.Add("旧版 LocalAppData 卸载脚本路径异常（未删除）：$legacyUninstaller")
            } else {
                try { Remove-Item -LiteralPath $legacyUninstaller -Force -ErrorAction Stop; Write-Ok "已移除旧版非受保护卸载脚本副本：$legacyUninstaller" }
                catch { $cleanupProblems.Add("旧版卸载脚本副本删除失败：$legacyUninstaller（$($_.Exception.Message)）") }
            }
        }
        Remove-ProductBackupDirs $installRoot '^app\.old-[0-9a-fA-F]{32}$' 'InstallRoot' $cleanupProblems
        $remainingInstall = @(Get-ChildItem -LiteralPath $installRoot -Force -ErrorAction Stop)
        if ($remainingInstall.Count -eq 0) {
            try { Remove-Item -LiteralPath $installRoot -Force -ErrorAction Stop; Write-Ok "已移除空的安装根目录：$installRoot" }
            catch { $cleanupProblems.Add("移除空安装根目录失败：$installRoot（$($_.Exception.Message)）") }
        } else {
            foreach ($remaining in $remainingInstall) { $cleanupProblems.Add("LocalAppData 安装根存在非本产品/未清理残留（未删除）：$($remaining.FullName)") }
        }
    }
}

Remove-ExpectedProductDirectory $hostRoot '宿主目录' $cleanupProblems
if (Test-Path -LiteralPath $expectedHostParent) {
    if (-not (Test-Path -LiteralPath $expectedHostParent -PathType Container)) {
        $cleanupProblems.Add("宿主父目录路径不是目录，未处理：$expectedHostParent")
    } else {
        Remove-ProductBackupDirs $expectedHostParent '^host\.old-[0-9a-fA-F]{32}$' 'HostParent' $cleanupProblems
        foreach ($remaining in @(Get-ChildItem -LiteralPath $expectedHostParent -Force -ErrorAction Stop)) {
            if ($remaining.Name -eq 'uninstall.ps1') {
                if ($remaining.PSIsContainer -or (($remaining.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
                    $cleanupProblems.Add("受保护卸载脚本位置异常（不是普通文件，未删除）：$($remaining.FullName)")
                }
                continue
            }
            $cleanupProblems.Add("Program Files\BCU Agent 存在非本产品/未清理残留（未删除）：$($remaining.FullName)")
        }
    }
}

Write-Step '仅按安装标记移除本机开发测试证书信任（Root / TrustedPublisher / My）'
Remove-OwnCertificates $primaryThumb $pendingThumbs

if ($cleanupProblems.Count -gt 0) {
    Write-Host ''
    Write-Host '卸载未完全成功：检测到非本产品残留或清理失败。为安全起见，受保护卸载脚本、marker 与数据均已保留，未将其静默当作成功。' -ForegroundColor Yellow
    foreach ($problem in $cleanupProblems) { Write-Host ("  - " + $problem) -ForegroundColor Yellow }
    Write-Host '  请先处理以上项（不要删除未知残留，除非你确认其来源），然后重新运行受保护的卸载脚本（或 bundle 根 uninstall.ps1）完成清理。' -ForegroundColor Yellow
    exit 1
}

Write-Step '最后清理受保护卸载脚本与空的宿主父目录'
$runningScriptFull = $null
if (-not [string]::IsNullOrWhiteSpace($PSCommandPath)) {
    try { $runningScriptFull = [IO.Path]::GetFullPath($PSCommandPath) } catch { $runningScriptFull = $null }
}
$runningFromProtectedInstalledCopy = ($null -ne $runningScriptFull) -and [string]::Equals($runningScriptFull, $expectedProtectedUninstaller, [System.StringComparison]::OrdinalIgnoreCase)
$finalProblems = New-Object System.Collections.Generic.List[string]
if (Test-Path -LiteralPath $expectedProtectedUninstaller) {
    $scriptItem = Get-Item -LiteralPath $expectedProtectedUninstaller -Force
    if ($scriptItem.PSIsContainer -or (($scriptItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0)) {
        $finalProblems.Add("受保护卸载脚本不是普通文件，未删除：$expectedProtectedUninstaller")
    } else {
        try {
            Remove-Item -LiteralPath $expectedProtectedUninstaller -Force -ErrorAction Stop
            if (Test-Path -LiteralPath $expectedProtectedUninstaller) { $finalProblems.Add("受保护卸载脚本删除后仍存在：$expectedProtectedUninstaller") }
            elseif ($runningFromProtectedInstalledCopy) { Write-Ok "已自删正在运行的受保护卸载脚本：$expectedProtectedUninstaller" }
            else { Write-Ok "已移除安装目录中的受保护卸载脚本：$expectedProtectedUninstaller" }
        } catch { $finalProblems.Add("未能移除受保护卸载脚本：$expectedProtectedUninstaller（$($_.Exception.Message)）") }
    }
}
if (-not $runningFromProtectedInstalledCopy -and $runningScriptFull) {
    Write-Step "当前运行的是外部脚本副本（$runningScriptFull）；未删除正在运行的 bundle 根/外部脚本，仅处理安装目录内的受保护副本（若存在）。"
}
if ($finalProblems.Count -eq 0 -and -not (Test-Path -LiteralPath $expectedProtectedUninstaller)) {
    if (Test-Path -LiteralPath $expectedHostParent) {
        if (-not (Test-Path -LiteralPath $expectedHostParent -PathType Container)) {
            $finalProblems.Add("宿主父目录路径不是目录：$expectedHostParent")
        } else {
            $remainingHostParent = @(Get-ChildItem -LiteralPath $expectedHostParent -Force -ErrorAction Stop)
            if ($remainingHostParent.Count -eq 0) {
                try {
                    Remove-Item -LiteralPath $expectedHostParent -Force -ErrorAction Stop
                    if (Test-Path -LiteralPath $expectedHostParent) { $finalProblems.Add("宿主父目录删除后仍存在：$expectedHostParent") }
                    else { Write-Ok "已移除空的宿主父目录：$expectedHostParent" }
                } catch { $finalProblems.Add("未能移除空的宿主父目录：$expectedHostParent（$($_.Exception.Message)）") }
            } else {
                foreach ($remaining in $remainingHostParent) { $finalProblems.Add("宿主父目录仍有残留，未移除父目录：$($remaining.FullName)") }
            }
        }
    }
}
if ($finalProblems.Count -gt 0) {
    Write-Host ''
    Write-Host '卸载未完全成功：受保护卸载脚本或空宿主父目录未能清理。marker 与数据仍保留，修复后可重试。' -ForegroundColor Yellow
    foreach ($problem in $finalProblems) { Write-Host ("  - " + $problem) -ForegroundColor Yellow }
    exit 1
}

Write-Step '受保护脚本与父目录已清理；现在移除 marker / 按 -RemoveData 清理数据'
if ($RemoveData) {
    try { Remove-Item -LiteralPath $dataRoot -Recurse -Force -ErrorAction Stop }
    catch { Fail "受保护卸载脚本已移除，但删除数据目录失败：$dataRoot（$($_.Exception.Message)）。可用 bundle 根 uninstall.ps1 重试。" }
    if (Test-Path -LiteralPath $dataRoot) { Fail "受保护卸载脚本已移除，但数据目录仍存在：$dataRoot。可用 bundle 根 uninstall.ps1 重试。" }
    Write-Ok "已按 -RemoveData 删除整个数据目录（含审计、隔离备份与 marker）：$dataRoot"
    Write-Host ''
    Write-Host 'BCU Agent 开发测试版已卸载，并按 -RemoveData 删除了 ProgramData 数据目录。' -ForegroundColor Green
} else {
    if (Test-Path -LiteralPath $markerPath) {
        try { Remove-Item -LiteralPath $markerPath -Force -ErrorAction Stop }
        catch { Fail "受保护卸载脚本已移除，但移除 marker 失败：$markerPath（$($_.Exception.Message)）。可用 bundle 根 uninstall.ps1 重试。" }
    }
    if (Test-Path -LiteralPath $markerPath) { Fail "受保护卸载脚本已移除，但 marker 仍存在：$markerPath。可用 bundle 根 uninstall.ps1 重试。" }
    Write-Ok "已移除安装 marker（保留数据目录）：$markerPath"
    Write-Host ''
    Write-Host 'BCU Agent 开发测试版已卸载（应用、宿主、快捷方式、卸载项、受保护卸载脚本和本安装测试证书）。' -ForegroundColor Green
    Write-Host "  默认保留的审计/隔离备份位于：$dataRoot"
    Write-Host '  如以后不再需要这些保留数据，可在确认后手工删除该目录；保留数据但未重新安装时，可直接删除该目录（需管理员权限）。'
}
Write-Host '未删除用户真实软件或其他应用数据；也未改动标记之外的证书。'
exit 0
