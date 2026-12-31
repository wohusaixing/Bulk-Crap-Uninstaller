<#
    BCU Agent development-only uninstaller.
    Removes only this development installation identified by the admin-protected marker at
    %ProgramData%\BCU Agent\dev-install.json. By default it preserves audit logs, quarantine
    backups and the data directory; pass -RemoveData to remove the whole ProgramData data root.
    Removes only the test certificate thumbprint recorded by this installer.
#>
[CmdletBinding()]
param(
    [switch]$RemoveData
)
$ErrorActionPreference = 'Stop'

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

function Remove-OwnCertificate([string]$Thumbprint) {
    if ($Thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { Fail "安装标记中的证书指纹格式无效：'$Thumbprint'；未删除任何证书。" }
    $normalized = $Thumbprint.ToUpperInvariant()
    $removedAny = $false
    foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
        $path = 'Cert:\LocalMachine\' + $store + '\' + $normalized
        if (Test-Path -LiteralPath $path) {
            try {
                Remove-Item -LiteralPath $path -Force -ErrorAction Stop
                $removedAny = $true
                Write-Ok "已从 LocalMachine\$store 移除开发测试证书 $normalized"
            } catch {
                Fail "从 LocalMachine\$store 移除证书失败：$($_.Exception.Message)。安装标记已保留，可在修复后重试卸载。"
            }
        }
    }
    if (-not $removedAny) { Write-Step "开发测试证书 $normalized 已不存在于受信任存储中。" }
    foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
        $path = 'Cert:\LocalMachine\' + $store + '\' + $normalized
        if (Test-Path -LiteralPath $path) { Fail "卸载后证书仍在 LocalMachine\$store：$normalized" }
    }
}

# -------------------- Validation --------------------
if (-not (Test-IsAdministrator)) {
    Write-Host '需要管理员权限：请右键“以管理员身份运行”Windows PowerShell，再执行 uninstall.ps1。' -ForegroundColor Red
    exit 1
}
$programFiles = Get-RequiredFolder ([Environment+SpecialFolder]::ProgramFiles) 'ProgramFiles'
$commonData = Get-RequiredFolder ([Environment+SpecialFolder]::CommonApplicationData) 'ProgramData'
$dataRoot = [IO.Path]::GetFullPath((Join-Path $commonData 'BCU Agent'))
$markerPath = Join-Path $dataRoot 'dev-install.json'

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

# Validate every path read from the marker before deleting anything.
$expectedDataRoot = $dataRoot
$expectedHostRoot = [IO.Path]::GetFullPath((Join-Path $programFiles 'BCU Agent\host'))
$expectedHostParent = [IO.Path]::GetFullPath((Join-Path $programFiles 'BCU Agent'))
$expectedProtectedUninstaller = [IO.Path]::GetFullPath((Join-Path $expectedHostParent 'uninstall.ps1'))
if ([string]::IsNullOrWhiteSpace([string]$marker.AppInstallRoot) -or [string]::IsNullOrWhiteSpace([string]$marker.InstallRoot) -or
    [string]::IsNullOrWhiteSpace([string]$marker.HostInstallRoot) -or [string]::IsNullOrWhiteSpace([string]$marker.DataRoot)) {
    Fail '安装标记缺少必要的路径字段；未删除任何内容。'
}
$appRoot = [IO.Path]::GetFullPath([string]$marker.AppInstallRoot)
$installRoot = [IO.Path]::GetFullPath([string]$marker.InstallRoot)
$hostRoot = [IO.Path]::GetFullPath([string]$marker.HostInstallRoot)
$markerDataRoot = [IO.Path]::GetFullPath([string]$marker.DataRoot)

if (-not $appRoot.EndsWith('\Programs\BCU Agent\app', [System.StringComparison]::OrdinalIgnoreCase) -or [string]::IsNullOrWhiteSpace([IO.Path]::GetPathRoot($appRoot))) {
    Fail "安装标记中的 app 路径不在允许的用户 Programs\BCU Agent\app 范围内：$appRoot；未删除任何内容。"
}
if (-not [string]::Equals($installRoot, (Split-Path -Parent $appRoot), [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的安装根路径不一致：$installRoot；未删除任何内容。"
}
if (-not [string]::Equals($hostRoot, $expectedHostRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的宿主路径不是预期目录：$hostRoot；未删除任何内容。"
}
if (-not [string]::Equals($markerDataRoot, $expectedDataRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的数据目录不是预期目录：$markerDataRoot；未删除任何内容。"
}
$thumb = [string]$marker.CertificateThumbprint
if ($thumb -notmatch '^[0-9A-Fa-f]{40}$') {
    Fail "安装标记中的证书指纹无效：'$thumb'；未删除任何内容。"
}
if ([string]::IsNullOrWhiteSpace([string]$marker.UninstallScript)) {
    Fail '安装标记缺少受保护卸载脚本路径；未删除任何内容。'
}
$markerUninstaller = [IO.Path]::GetFullPath([string]$marker.UninstallScript)
if (-not [string]::Equals($markerUninstaller, $expectedProtectedUninstaller, [System.StringComparison]::OrdinalIgnoreCase)) {
    Fail "安装标记中的卸载脚本路径不在管理员受保护目录：$markerUninstaller（应为 $expectedProtectedUninstaller）；未删除任何内容。"
}

Write-Step '停止该安装路径下的 BCU/UniGetUI/宿主进程（不停止其他位置同名进程）'
Stop-InstalledProcesses $appRoot $hostRoot

Write-Step '移除快捷方式与开发版卸载注册项'
$allowedShortcuts = New-Object System.Collections.Generic.List[string]
$programsDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
$desktopDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
$expectedStartShortcut = $null
$expectedDesktopShortcut = $null
if (-not [string]::IsNullOrWhiteSpace($programsDir)) { $expectedStartShortcut = [IO.Path]::GetFullPath((Join-Path $programsDir 'BCU Agent 开发版.lnk')) }
if (-not [string]::IsNullOrWhiteSpace($desktopDir)) { $expectedDesktopShortcut = [IO.Path]::GetFullPath((Join-Path $desktopDir 'BCU Agent 开发版.lnk')) }
$shortcutCandidates = @()
if ($marker.ShortcutPath) {
    $markerStartShortcut = [IO.Path]::GetFullPath([string]$marker.ShortcutPath)
    if ($markerStartShortcut.EndsWith('.lnk', [System.StringComparison]::OrdinalIgnoreCase)) { $allowedShortcuts.Add($markerStartShortcut); $shortcutCandidates += $markerStartShortcut }
}
if ($marker.DesktopShortcutPath) {
    $markerDesktopShortcut = [IO.Path]::GetFullPath([string]$marker.DesktopShortcutPath)
    if ($markerDesktopShortcut.EndsWith('.lnk', [System.StringComparison]::OrdinalIgnoreCase)) { $allowedShortcuts.Add($markerDesktopShortcut); $shortcutCandidates += $markerDesktopShortcut }
    if ($expectedDesktopShortcut) { $allowedShortcuts.Add($expectedDesktopShortcut); $shortcutCandidates += $expectedDesktopShortcut }
}
if ($expectedStartShortcut) { $allowedShortcuts.Add($expectedStartShortcut); $shortcutCandidates += $expectedStartShortcut }
foreach ($shortcut in @($shortcutCandidates | Select-Object -Unique)) {
    if (-not $allowedShortcuts.Contains($shortcut)) { continue }
    if (Test-Path -LiteralPath $shortcut -PathType Leaf) {
        Remove-Item -LiteralPath $shortcut -Force
        Write-Ok "已移除快捷方式：$shortcut"
    }
}
Remove-UninstallRegistryEntry

Write-Step '移除安装目录（默认保留 ProgramData 中的审计/隔离备份）'
if (Test-Path -LiteralPath $appRoot) {
    Remove-Item -LiteralPath $appRoot -Recurse -Force
    Write-Ok "已移除应用目录：$appRoot"
}
if (Test-Path -LiteralPath $installRoot) {
    Remove-Item -LiteralPath $installRoot -Recurse -Force
    Write-Ok "已移除安装根目录：$installRoot"
}
if (Test-Path -LiteralPath $hostRoot) {
    Remove-Item -LiteralPath $hostRoot -Recurse -Force
    Write-Ok "已移除宿主目录：$hostRoot"
}

Write-Step '仅按安装标记移除本机测试证书信任（Root / TrustedPublisher / My）'
Remove-OwnCertificate $thumb

if ($RemoveData) {
    Write-Step '按 -RemoveData 删除整个 ProgramData 数据目录（含审计、隔离备份）'
    Remove-Item -LiteralPath $dataRoot -Recurse -Force
    if (Test-Path -LiteralPath $dataRoot) { Fail "未能完全删除数据目录：$dataRoot" }
    Write-Ok "已删除数据目录：$dataRoot"
} else {
    if (Test-Path -LiteralPath $markerPath) { Remove-Item -LiteralPath $markerPath -Force }
    if (Test-Path -LiteralPath $markerPath) { Fail "未能移除安装标记：$markerPath" }
    Write-Host ''
    Write-Host 'BCU Agent 开发测试版已卸载（应用、宿主、快捷方式、卸载项和本安装测试证书）。' -ForegroundColor Green
    Write-Host "  默认保留的审计/隔离备份位于：$dataRoot"
    Write-Host '  如以后不再需要这些保留数据，可在确认后手工删除该目录，或重新安装后使用 -RemoveData 卸载。'
}

# Last step: remove the installed protected uninstaller and then an empty host parent.
# Only when the running script is exactly the installed protected copy do we delete that running
# script itself (Windows PowerShell 5.1 allows removing the currently executing script file).
# If invoked from the bundle root or another external copy, that running script is never deleted.
$runningScriptFull = $null
if (-not [string]::IsNullOrWhiteSpace($PSCommandPath)) {
    try { $runningScriptFull = [IO.Path]::GetFullPath($PSCommandPath) } catch { $runningScriptFull = $null }
}
$runningFromProtectedInstalledCopy = ($null -ne $runningScriptFull) -and [string]::Equals($runningScriptFull, $expectedProtectedUninstaller, [System.StringComparison]::OrdinalIgnoreCase)
$uninstallerCleanupFailed = $false
if (Test-Path -LiteralPath $expectedProtectedUninstaller -PathType Leaf) {
    try {
        Remove-Item -LiteralPath $expectedProtectedUninstaller -Force -ErrorAction Stop
        if ($runningFromProtectedInstalledCopy) { Write-Ok "已自删正在运行的受保护卸载脚本：$expectedProtectedUninstaller" }
        else { Write-Ok "已移除安装目录中的受保护卸载脚本：$expectedProtectedUninstaller" }
    } catch {
        $uninstallerCleanupFailed = $true
        Write-Warning "未能移除受保护卸载脚本：$expectedProtectedUninstaller（$($_.Exception.Message)）"
    }
}
if (-not $runningFromProtectedInstalledCopy -and $runningScriptFull) {
    Write-Step "当前运行的是外部脚本副本（$runningScriptFull）；未删除正在运行的 bundle 根/外部脚本，仅移除了安装目录内的受保护副本（若存在）。"
}
if (-not $uninstallerCleanupFailed -and -not (Test-Path -LiteralPath $expectedProtectedUninstaller)) {
    if ((Test-Path -LiteralPath $expectedHostParent -PathType Container) -and -not @(Get-ChildItem -LiteralPath $expectedHostParent -Force -ErrorAction SilentlyContinue).Count) {
        try {
            Remove-Item -LiteralPath $expectedHostParent -Force -ErrorAction Stop
            Write-Ok "已移除空的宿主父目录：$expectedHostParent"
        } catch {
            $uninstallerCleanupFailed = $true
            Write-Warning "未能移除空的宿主父目录：$expectedHostParent（$($_.Exception.Message)）"
        }
    }
}
if ($uninstallerCleanupFailed) {
    Write-Host '卸载的大部分内容已完成，但受保护卸载脚本/空宿主父目录清理未完全成功；请按上方路径检查。' -ForegroundColor Yellow
    exit 1
}

if ($RemoveData) {
    Write-Host ''
    Write-Host 'BCU Agent 开发测试版已卸载，并按 -RemoveData 删除了 ProgramData 数据目录。' -ForegroundColor Green
}
Write-Host '未删除用户真实软件或其他应用数据；也未改动标记之外的证书。'
exit 0
