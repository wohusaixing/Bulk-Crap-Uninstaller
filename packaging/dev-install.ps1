<#
    BCU Agent development-only integrated installer.
    TEST USE ONLY on a disposable VM or an explicitly authorised computer.
    This script creates and trusts a self-signed code-signing certificate in the local
    machine certificate stores, installs the self-contained host into Program Files and
    deploys the app to the current user's LocalAppData. It does not start BCU or make
    any software changes. Do not run on a production machine.
#>
[CmdletBinding()]
param(
    [switch]$DesktopShortcut
)
$ErrorActionPreference = 'Stop'

function Write-Step([string]$Message) { Write-Host ("[BCU Agent Dev Installer] " + $Message) -ForegroundColor Cyan }
function Write-Ok([string]$Message) { Write-Host ("  OK: " + $Message) -ForegroundColor Green }
function Fail([string]$Message) { throw $Message }

function Test-IsAdministrator {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Assert-AbsolutePath([string]$Path, [string]$Label) {
    if ([string]::IsNullOrWhiteSpace($Path) -or -not [IO.Path]::IsPathRooted($Path) -or [string]::IsNullOrWhiteSpace([IO.Path]::GetPathRoot($Path))) {
        Fail "$Label 路径无效或为空：'$Path'。请以目标用户会话运行 Windows PowerShell 5.1 并检查 LOCALAPPDATA/ProgramFiles/ProgramData 环境。"
    }
    $full = [IO.Path]::GetFullPath($Path)
    if (-not [IO.Path]::IsPathRooted($full)) { Fail "$Label 不是绝对路径：$full" }
    return $full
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
            if (($attrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                Fail "$Label 路径包含重解析点/junction，拒绝安装：$current"
            }
        }
    }
}

function Invoke-Icacls([string[]]$Arguments) {
    & icacls.exe @Arguments | Out-Null
    if ($LASTEXITCODE -ne 0) {
        Fail ("icacls 失败（exit " + $LASTEXITCODE + "）：icacls " + ($Arguments -join ' '))
    }
}

function Set-ProtectedDirectoryAcl([string]$Path, [string]$Label, [bool]$AllowUsersReadExecute) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { Fail "$Label 目录不存在：$Path" }
    $grantArgs = New-Object System.Collections.Generic.List[string]
    $grantArgs.Add($Path); $grantArgs.Add('/inheritance:r'); $grantArgs.Add('/grant:r')
    $grantArgs.Add('*S-1-5-18:(OI)(CI)F')
    $grantArgs.Add('*S-1-5-32-544:(OI)(CI)F')
    if ($AllowUsersReadExecute) { $grantArgs.Add('*S-1-5-32-545:(OI)(CI)RX') }
    $grantArgs.Add('/T'); $grantArgs.Add('/C'); $grantArgs.Add('/Q')
    Invoke-Icacls $grantArgs.ToArray()
    Invoke-Icacls @($Path, '/setowner', '*S-1-5-32-544', '/T', '/C', '/Q')
    # Fail if the resulting owner is not a trusted principal expected by the host guard.
    $owner = (Get-Acl -LiteralPath $Path).GetOwner([Security.Principal.SecurityIdentifier])
    $trusted = @('S-1-5-18', 'S-1-5-32-544', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
    if ($trusted -notcontains $owner.Value) { Fail "$Label 目录 owner 非 SYSTEM/Administrators/TrustedInstaller：$($owner.Value)" }
    Write-Ok "$Label ACL/owner 已收紧（$Path）"
}

function Find-SignTool {
    $roots = New-Object System.Collections.Generic.List[string]
    if ($env:ProgramFiles) { $roots.Add((Join-Path $env:ProgramFiles 'Windows Kits\10\bin')) }
    $x86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if ($x86) { $roots.Add((Join-Path $x86 'Windows Kits\10\bin')) }
    $found = @()
    foreach ($root in $roots) {
        if (Test-Path -LiteralPath $root -PathType Container) {
            $found += Get-ChildItem -LiteralPath $root -Directory | Where-Object { Test-Path -LiteralPath (Join-Path $_.FullName 'x64\signtool.exe') } | ForEach-Object { Join-Path $_.FullName 'x64\signtool.exe' }
        }
    }
    $candidate = $found | Sort-Object -Descending | Select-Object -First 1
    if (-not $candidate) {
        $cmd = Get-Command signtool.exe -ErrorAction SilentlyContinue
        if ($cmd) { $candidate = $cmd.Source }
    }
    if (-not $candidate) { Fail '未找到 Windows Kits x64 signtool.exe，无法签名开发宿主。请安装 Windows SDK Signing Tools。' }
    return $candidate
}

function Get-CertificateStoreItem([string]$Store, [string]$Thumbprint) {
    if ($Thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { return $null }
    $path = 'Cert:\LocalMachine\' + $Store + '\' + $Thumbprint.ToUpperInvariant()
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    return Get-Item -LiteralPath $path
}

function Remove-OwnCertificateTrust([string]$Thumbprint) {
    if ($Thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { return }
    foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
        $path = 'Cert:\LocalMachine\' + $store + '\' + $Thumbprint.ToUpperInvariant()
        if (Test-Path -LiteralPath $path) {
            Remove-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        }
    }
}

function Sign-AndVerifyExecutable([string]$SignTool, [string]$Thumbprint, [string]$FilePath, [string]$Label, [bool]$Mandatory) {
    $signArgs = @('sign', '/sm', '/sha1', $Thumbprint, '/fd', 'SHA256', '/d', 'BCU Agent Development Test (UNTRUSTED DEV)')
    $signArgs += $FilePath
    & $SignTool @signArgs | Out-Host
    if ($LASTEXITCODE -ne 0) {
        if ($Mandatory) { Fail "signtool 签名失败（exit $LASTEXITCODE）：$Label $FilePath" }
        Write-Warning "signtool 签名失败（exit $LASTEXITCODE）：$Label $FilePath"
        return
    }
    $sig = Get-AuthenticodeSignature -FilePath $FilePath
    if ($sig.Status -ne 'Valid') {
        if ($Mandatory) { Fail "$Label 签名验证失败：Status=$($sig.Status) $($sig.StatusMessage)" }
        Write-Warning "$Label 签名验证失败：Status=$($sig.Status)"
        return
    }
    Write-Ok "$Label Authenticode 有效（$FilePath）"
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

function Write-UninstallRegistryEntry([string]$InstallRoot, [string]$AppRoot, [string]$UninstallScript) {
    $keyPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment'
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    $key = $base.CreateSubKey($keyPath)
    try {
        $ps = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
        $uninstallCommand = '"' + $ps + '" -NoProfile -ExecutionPolicy Bypass -File "' + $UninstallScript + '"'
        $key.SetValue('DisplayName', 'BCU Agent（开发测试版 / 自签名）', [Microsoft.Win32.RegistryValueKind]::String)
        $key.SetValue('Publisher', 'BCU Agent Development Self-Signed (TEST ONLY)', [Microsoft.Win32.RegistryValueKind]::String)
        $key.SetValue('DisplayVersion', 'dev-1', [Microsoft.Win32.RegistryValueKind]::String)
        $key.SetValue('InstallLocation', $InstallRoot, [Microsoft.Win32.RegistryValueKind]::String)
        $key.SetValue('DisplayIcon', (Join-Path $AppRoot 'BCUninstaller.exe'), [Microsoft.Win32.RegistryValueKind]::String)
        $key.SetValue('UninstallString', $uninstallCommand, [Microsoft.Win32.RegistryValueKind]::String)
        $key.SetValue('NoModify', 1, [Microsoft.Win32.RegistryValueKind]::DWord)
        $key.SetValue('NoRepair', 1, [Microsoft.Win32.RegistryValueKind]::DWord)
        $key.SetValue('BCUDevMarkerThumbprint', $script:Thumbprint, [Microsoft.Win32.RegistryValueKind]::String)
    } finally {
        $key.Dispose(); $base.Dispose()
    }
}

function Remove-UninstallRegistryEntry {
    $parentPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall'
    $child = 'BCUAgentDevelopment'
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $parent = $base.OpenSubKey($parentPath, $true)
        if ($parent) {
            try { $parent.DeleteSubKeyTree($child, $false) } finally { $parent.Dispose() }
        }
    } finally { $base.Dispose() }
}

function New-DevShortcut([string]$ShortcutPath, [string]$TargetPath, [string]$WorkingDirectory) {
    $shell = New-Object -ComObject WScript.Shell
    $shortcut = $shell.CreateShortcut($ShortcutPath)
    $shortcut.TargetPath = $TargetPath
    $shortcut.WorkingDirectory = $WorkingDirectory
    $shortcut.Description = 'BCU Agent 开发测试版（自签名，仅测试）'
    $shortcut.IconLocation = $TargetPath + ',0'
    $shortcut.Save()
    [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
}

function Test-PayloadFiles([string]$BundleRoot, [string]$ManifestPath) {
    if (-not (Test-Path -LiteralPath $ManifestPath -PathType Leaf)) { Fail "安装包缺少完整性清单：$ManifestPath" }
    $payloadRoot = [IO.Path]::GetFullPath((Join-Path $BundleRoot 'payload'))
    if (-not $payloadRoot.StartsWith($BundleRoot.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) { Fail 'payload 路径越界。' }
    $checked = 0
    foreach ($line in [IO.File]::ReadAllLines($ManifestPath)) {
        if ([string]::IsNullOrWhiteSpace($line)) { continue }
        $tab = $line.IndexOf("`t")
        if ($tab -lt 1) { Fail 'bundle-manifest.tsv 格式无效。' }
        $expected = $line.Substring(0, $tab).ToLowerInvariant()
        $relative = $line.Substring($tab + 1).Replace('/', '\')
        if ([IO.Path]::IsPathRooted($relative) -or $relative.Contains('..')) { Fail "安装包清单包含非法路径：$relative" }
        $file = [IO.Path]::GetFullPath((Join-Path $BundleRoot $relative))
        if (-not $file.StartsWith($payloadRoot + '\', [System.StringComparison]::OrdinalIgnoreCase)) { Fail "安装包清单路径不在 payload 下：$relative" }
        if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { Fail "安装包文件缺失：$relative" }
        $actual = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
        if ($actual -ne $expected) { Fail "安装包文件校验失败：$relative" }
        $checked++
    }
    if ($checked -lt 100) { Fail "安装包完整性清单异常（只校验了 $checked 个文件）。" }
    Write-Ok "payload 完整性校验通过（$checked 个文件）"
}

# -------------------- Initial validation --------------------
if (-not (Test-IsAdministrator)) {
    Write-Host '需要管理员权限：请右键“以管理员身份运行”Windows PowerShell，再执行 install.ps1。' -ForegroundColor Red
    Write-Host '本脚本仅用于一次性 VM 或已授权的测试机；不会在当前普通权限会话继续。' -ForegroundColor Red
    exit 1
}
$ScriptRoot = [IO.Path]::GetFullPath($PSScriptRoot)
$PayloadRoot = Join-Path $ScriptRoot 'payload'
$AppPayload = Join-Path $PayloadRoot 'app'
$HostPayload = Join-Path $PayloadRoot 'host'
$ManifestPath = Join-Path $ScriptRoot 'bundle-manifest.tsv'

$LocalAppData = Assert-AbsolutePath ([Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)) 'LocalAppData'
$ProgramFiles = Assert-AbsolutePath ([Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)) 'ProgramFiles'
$CommonData = Assert-AbsolutePath ([Environment]::GetFolderPath([Environment+SpecialFolder]::CommonApplicationData)) 'ProgramData'
$StartMenuPrograms = Assert-AbsolutePath ([Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)) 'StartMenu Programs'
if ([string]::IsNullOrWhiteSpace($env:SystemRoot)) { Fail 'SystemRoot 环境变量为空。' }

# HostPaths in BCU-agent.Host use these exact roots. Keep app binaries in the user-writable profile.
$InstallRoot = [IO.Path]::GetFullPath((Join-Path $LocalAppData 'Programs\BCU Agent'))
$AppRoot = [IO.Path]::GetFullPath((Join-Path $InstallRoot 'app'))
$HostParent = [IO.Path]::GetFullPath((Join-Path $ProgramFiles 'BCU Agent'))
$HostRoot = [IO.Path]::GetFullPath((Join-Path $HostParent 'host'))
$DataRoot = [IO.Path]::GetFullPath((Join-Path $CommonData 'BCU Agent'))
$AuditRoot = [IO.Path]::GetFullPath((Join-Path $DataRoot 'audit'))
$MarkerPath = Join-Path $DataRoot 'dev-install.json'
# The uninstaller exposed through UAC/HKLM must be in the administrator-protected directory,
# never in the user-writable LocalAppData tree (otherwise a user could hijack its UAC elevation).
$UninstallScriptInstalled = [IO.Path]::GetFullPath((Join-Path $HostParent 'uninstall.ps1'))
$StartMenuShortcut = Join-Path $StartMenuPrograms 'BCU Agent 开发版.lnk'
$desktopDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
$DesktopShortcutPath = $null
if (-not [string]::IsNullOrWhiteSpace($desktopDir)) { $DesktopShortcutPath = Join-Path $desktopDir 'BCU Agent 开发版.lnk' }
$DevSubject = 'CN=BCU Agent Development Test'

foreach ($pair in @(
    @($AppRoot, '安装 app'), @($HostRoot, '安装 host'), @($DataRoot, '数据目录'), @($InstallRoot, '安装根'), @($HostParent, '宿主父目录')
)) { Assert-NoReparsePoints $pair[0] $pair[1] }

Test-PayloadFiles $ScriptRoot $ManifestPath
foreach ($required in @('BCUninstaller.exe','BCUninstaller.dll','BCUninstaller.deps.json','BCUninstaller.runtimeconfig.json','Octokit.dll','unigetui\UniGetUI.exe','unigetui\uniget.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $AppPayload $required) -PathType Leaf)) { Fail "payload\app 缺少 $required" }
}
if (-not (Test-Path -LiteralPath (Join-Path $HostPayload 'bcu-agent-host.exe') -PathType Leaf)) { Fail 'payload\host 缺少 bcu-agent-host.exe' }
if (-not (Test-Path -LiteralPath (Join-Path $HostPayload 'bcu-agent-host.runtimeconfig.json') -PathType Leaf)) { Fail 'payload\host 不是完整的自包含发布。' }

$Signtool = Find-SignTool
foreach ($cmd in @('icacls.exe', 'certutil.exe')) { if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) { Fail "缺少系统工具：$cmd" } }
foreach ($cmd in @('New-SelfSignedCertificate', 'Export-Certificate', 'Import-Certificate')) {
    if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) { Fail "缺少 PowerShell PKI 命令 $cmd；请用 Windows PowerShell 5.1（管理员）运行。" }
}

$script:Thumbprint = $null
$previousMarker = $null
if (Test-Path -LiteralPath $MarkerPath -PathType Leaf) {
    try { $previousMarker = Get-Content -LiteralPath $MarkerPath -Raw -Encoding UTF8 | ConvertFrom-Json } catch { $previousMarker = $null }
}
$previousThumb = $null
if ($previousMarker -and $previousMarker.CertificateThumbprint -and $previousMarker.CertificateThumbprint -match '^[0-9A-Fa-f]{40}$') {
    $previousThumb = $previousMarker.CertificateThumbprint.ToUpperInvariant()
}
$reuseCert = $false
if ($previousThumb) {
    $existingCert = Get-CertificateStoreItem 'My' $previousThumb
    if ($existingCert -and $existingCert.HasPrivateKey -and $existingCert.Subject -eq $DevSubject -and $existingCert.NotAfter -gt (Get-Date).AddDays(1)) {
        $script:Thumbprint = $previousThumb
        $reuseCert = $true
        Write-Step "检测到上次开发安装的测试证书仍有效，将复用：$previousThumb"
    }
}

$appExisted = Test-Path -LiteralPath $AppRoot
$hostExisted = Test-Path -LiteralPath $HostRoot
$installRootExisted = Test-Path -LiteralPath $InstallRoot
$dataExisted = Test-Path -LiteralPath $DataRoot
$hostParentExisted = Test-Path -LiteralPath $HostParent
$createdCert = $false
$createdCertThumb = $null
$addedTrustStores = New-Object System.Collections.Generic.List[string]
$hostBackupPath = $null
$hostBackupMoved = $false
$shortcutCreated = $false
$desktopCreated = $false
$registryWritten = $false
$tempCer = $null
$completed = $false

# Preserve a previous protected uninstaller (if this is an update from a fixed layout) so a
# failed upgrade can restore it; a newly copied uninstaller is always removed on rollback.
$protectedUninstallerExisted = Test-Path -LiteralPath $UninstallScriptInstalled -PathType Leaf
$previousProtectedUninstallerBytes = $null
if ($protectedUninstallerExisted) {
    $uninstallerAttrs = [IO.File]::GetAttributes($UninstallScriptInstalled)
    if (($uninstallerAttrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Fail "受保护卸载脚本路径是重解析点，拒绝继续：$UninstallScriptInstalled" }
    try { $previousProtectedUninstallerBytes = [IO.File]::ReadAllBytes($UninstallScriptInstalled) }
    catch { Fail "无法读取现有受保护卸载脚本以准备回滚：$($_.Exception.Message)" }
}

try {
    Write-Step '检查/准备受保护数据目录'
    if (-not $dataExisted) { New-Item -Path $DataRoot -ItemType Directory -Force | Out-Null }
    if (-not (Test-Path -LiteralPath $AuditRoot -PathType Container)) { New-Item -Path $AuditRoot -ItemType Directory -Force | Out-Null }

    Write-Step '停止已安装的 BCU/UniGetUI/宿主实例（仅匹配安装路径下的进程）'
    Stop-InstalledProcesses $AppRoot $HostRoot

    Write-Step '部署普通权限应用与官方 UniGetUI 便携后端到当前用户 LocalAppData'
    if (-not (Test-Path -LiteralPath $AppRoot -PathType Container)) { New-Item -Path $AppRoot -ItemType Directory -Force | Out-Null }
    Copy-Item -Path (Join-Path $AppPayload '*') -Destination $AppRoot -Recurse -Force
    # Only add top-level items the wildcard skipped (for example hidden files). Never recursively
    # copy a directory that already exists at the destination: Copy-Item would nest it as dest\<name>\<name>.
    Get-ChildItem -LiteralPath $AppPayload -Force | ForEach-Object {
        $dest = Join-Path $AppRoot $_.Name
        if ($_.PSIsContainer) {
            if (-not (Test-Path -LiteralPath $dest -PathType Container)) { Copy-Item -LiteralPath $_.FullName -Destination $dest -Recurse -Force }
        } elseif (-not (Test-Path -LiteralPath $dest -PathType Leaf)) {
            Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
        }
    }
    $appMissing = @()
    $appPayloadPrefixLength = $AppPayload.TrimEnd('\').Length + 1
    foreach ($srcFile in @(Get-ChildItem -LiteralPath $AppPayload -Recurse -File -Force)) {
        $relative = $srcFile.FullName.Substring($appPayloadPrefixLength)
        $dstFile = Join-Path $AppRoot $relative
        if (-not (Test-Path -LiteralPath $dstFile -PathType Leaf)) { $appMissing += $relative; continue }
        if ((Get-Item -LiteralPath $dstFile).Length -ne $srcFile.Length) { $appMissing += ($relative + ' (size mismatch)') }
    }
    if ($appMissing.Count -gt 0) {
        Fail ("应用复制不完整或发生嵌套：" + (($appMissing | Select-Object -First 5) -join ', '))
    }
    if (-not (Test-Path -LiteralPath (Join-Path $AppRoot 'unigetui\uniget.exe'))) { Fail '应用复制后缺少 unigetui\uniget.exe' }
    Write-Ok "应用已部署：$AppRoot"

    Write-Step '部署自包含 x64 宿主到 Program Files\BCU Agent\host'
    if (-not (Test-Path -LiteralPath $HostParent -PathType Container)) { New-Item -Path $HostParent -ItemType Directory -Force | Out-Null }
    Write-Step '将卸载脚本复制到受保护的 Program Files\BCU Agent（随后统一收紧 ACL）'
    Copy-Item -LiteralPath (Join-Path $ScriptRoot 'uninstall.ps1') -Destination $UninstallScriptInstalled -Force
    if (-not (Test-Path -LiteralPath $UninstallScriptInstalled -PathType Leaf)) { Fail "受保护卸载脚本复制失败：$UninstallScriptInstalled" }
    if (Test-Path -LiteralPath $HostRoot) {
        $hostBackupPath = Join-Path $HostParent ('host.old-' + [Guid]::NewGuid().ToString('N'))
        Move-Item -LiteralPath $HostRoot -Destination $hostBackupPath -Force
        $hostBackupMoved = $true
        Write-Step "旧宿主目录已移至回滚备份：$hostBackupPath"
    }
    New-Item -Path $HostRoot -ItemType Directory -Force | Out-Null
    Copy-Item -Path (Join-Path $HostPayload '*') -Destination $HostRoot -Recurse -Force
    if (-not (Test-Path -LiteralPath (Join-Path $HostRoot 'bcu-agent-host.exe') -PathType Leaf)) { Fail '宿主复制不完整：缺少 bcu-agent-host.exe' }
    $hostPayloadPrefixLength = $HostPayload.TrimEnd('\').Length + 1
    $hostSourceRelative = @(Get-ChildItem -LiteralPath $HostPayload -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($hostPayloadPrefixLength) } | Sort-Object)
    $hostDestRelative = @(Get-ChildItem -LiteralPath $HostRoot -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($HostRoot.TrimEnd('\').Length + 1) } | Sort-Object)
    if ($hostSourceRelative.Count -ne $hostDestRelative.Count) { Fail "宿主复制文件数不一致：source=$($hostSourceRelative.Count) installed=$($hostDestRelative.Count)" }
    if (@(Compare-Object -ReferenceObject $hostSourceRelative -DifferenceObject $hostDestRelative).Count -gt 0) { Fail '宿主复制后的相对路径与 payload\host 不一致。' }
    Write-Ok "宿主文件已复制：$HostRoot"

    Write-Step '准备开发测试代码签名证书（仅本地测试根）'
    if (-not $reuseCert) {
        $createdCert = $true
        $script:Thumbprint = $null
        $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $DevSubject -CertStoreLocation 'Cert:\LocalMachine\My' -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddDays(180) -FriendlyName 'BCU Agent Development Test (DO NOT USE IN PRODUCTION)'
        $script:Thumbprint = $cert.Thumbprint.ToUpperInvariant()
        $createdCertThumb = $script:Thumbprint
        Write-Ok "已生成自签开发证书：$($script:Thumbprint)（私钥不可导出）"

        $tempCer = Join-Path ([IO.Path]::GetTempPath()) ('BCUAgentDev-' + [Guid]::NewGuid().ToString('N') + '.cer')
        Export-Certificate -Cert $cert -FilePath $tempCer -Type CERT | Out-Null
    } else {
        $cert = Get-CertificateStoreItem 'My' $script:Thumbprint
        $tempCer = Join-Path ([IO.Path]::GetTempPath()) ('BCUAgentDev-' + [Guid]::NewGuid().ToString('N') + '.cer')
        Export-Certificate -Cert $cert -FilePath $tempCer -Type CERT | Out-Null
    }

    foreach ($store in @('Root', 'TrustedPublisher')) {
        if (-not (Get-CertificateStoreItem $store $script:Thumbprint)) {
            Import-Certificate -FilePath $tempCer -CertStoreLocation ('Cert:\LocalMachine\' + $store) | Out-Null
            $addedTrustStores.Add($store)
            Write-Ok "测试证书已加入 LocalMachine\$store（仅开发测试机）"
        }
    }

    Write-Step '签名宿主 exe 与主程序 exe（自签测试证书，无生产时间戳）'
    Sign-AndVerifyExecutable $Signtool $script:Thumbprint (Join-Path $HostRoot 'bcu-agent-host.exe') '宿主' $true
    Sign-AndVerifyExecutable $Signtool $script:Thumbprint (Join-Path $AppRoot 'BCUninstaller.exe') '主程序' $false

    Write-Step '收紧宿主/数据目录 ACL（禁用继承，仅测试机预期管理员可写）'
    Set-ProtectedDirectoryAcl $HostParent '宿主父目录' $true
    Set-ProtectedDirectoryAcl $HostRoot '宿主目录' $true
    Set-ProtectedDirectoryAcl $DataRoot '数据目录' $false

    $sigHost = Get-AuthenticodeSignature -FilePath (Join-Path $HostRoot 'bcu-agent-host.exe')
    if ($sigHost.Status -ne 'Valid') { Fail "最终宿主签名无效：Status=$($sigHost.Status)" }
    if ([string]::IsNullOrWhiteSpace($sigHost.SignerCertificate.Subject)) { Fail '最终宿主签名主体为空。' }
    if (-not (Test-Path -LiteralPath $AuditRoot -PathType Container)) { Fail 'audit 目录不存在。' }
    if (-not (Test-Path -LiteralPath $UninstallScriptInstalled -PathType Leaf)) { Fail '受保护卸载脚本不存在。' }

    Write-Step '创建开始菜单快捷方式与开发卸载项'
    $targetExe = Join-Path $AppRoot 'BCUninstaller.exe'
    $workspace = $AppRoot
    if (-not (Test-Path -LiteralPath $StartMenuShortcut)) {
        New-Item -Path (Split-Path -Parent $StartMenuShortcut) -ItemType Directory -Force | Out-Null
        New-DevShortcut $StartMenuShortcut $targetExe $workspace
        $shortcutCreated = $true
        Write-Ok "开始菜单快捷方式：$StartMenuShortcut"
    } else {
        Write-Step "开始菜单快捷方式已存在；保留现有快捷方式：$StartMenuShortcut"
    }
    if ($DesktopShortcut) {
        if ($DesktopShortcutPath -and (Test-Path -LiteralPath (Split-Path -Parent $DesktopShortcutPath))) {
            New-DevShortcut $DesktopShortcutPath $targetExe $workspace
            $desktopCreated = $true
            Write-Ok "桌面快捷方式：$DesktopShortcutPath"
        } else { Write-Warning '桌面目录不可用，跳过桌面快捷方式。' }
    }
    Write-UninstallRegistryEntry $InstallRoot $AppRoot $UninstallScriptInstalled
    $registryWritten = $true

    $installedAt = (Get-Date).ToUniversalTime().ToString('o')
    $desktopMarker = $null
    if ($DesktopShortcut) { $desktopMarker = $DesktopShortcutPath }
    $marker = [ordered]@{
        Product = 'BCU Agent Development'
        DevSelfSigned = $true
        CertificateThumbprint = $script:Thumbprint
        CertificateSubject = $DevSubject
        InstalledAtUtc = $installedAt
        AppInstallRoot = $AppRoot
        InstallRoot = $InstallRoot
        HostInstallRoot = $HostRoot
        DataRoot = $DataRoot
        ShortcutPath = $StartMenuShortcut
        DesktopShortcutPath = $desktopMarker
        UninstallScript = $UninstallScriptInstalled
        UninstallRegistryKey = 'HKLM\Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment'
    }
    $markerJson = $marker | ConvertTo-Json -Depth 4
    Set-Content -LiteralPath $MarkerPath -Value $markerJson -Encoding UTF8
    $completed = $true

    # Upgrade cleanup: older development bundles put an unprotected uninstaller in LocalAppData.
    # Only remove that legacy copy after the new protected marker and UninstallString are committed.
    $legacyUninstaller = Join-Path $InstallRoot 'uninstall.ps1'
    if (Test-Path -LiteralPath $legacyUninstaller -PathType Leaf) {
        try {
            Remove-Item -LiteralPath $legacyUninstaller -Force -ErrorAction Stop
            Write-Step "已移除旧版位于 LocalAppData 的非受保护卸载脚本副本：$legacyUninstaller"
        } catch { Write-Warning "安装已完成，但旧版 LocalAppData 卸载脚本未能删除，请手工清理：$legacyUninstaller（$($_.Exception.Message)）" }
    }
    if ($previousThumb -and $previousThumb -ne $script:Thumbprint) { Remove-OwnCertificateTrust $previousThumb }
    if ($hostBackupMoved -and $hostBackupPath -and (Test-Path -LiteralPath $hostBackupPath)) {
        try { Remove-Item -LiteralPath $hostBackupPath -Recurse -Force -ErrorAction Stop; $hostBackupMoved = $false }
        catch { Write-Warning "安装已完成，但旧宿主回滚备份未能删除，请手工确认后清理：$hostBackupPath（$($_.Exception.Message)）" }
    }

    Write-Host ''
    Write-Host 'BCU Agent 开发测试版安装完成。' -ForegroundColor Green
    Write-Host "  主程序：$targetExe"
    Write-Host "  开始菜单：BCU Agent 开发版"
    Write-Host "  受保护宿主：$(Join-Path $HostRoot 'bcu-agent-host.exe')（自签测试证书：$($script:Thumbprint)）"
    Write-Host "  卸载脚本：$UninstallScriptInstalled（或 Windows 应用列表中的“BCU Agent（开发测试版 / 自签名）”）"
    Write-Host '  警告：本机已信任 BCU Agent 开发测试根证书；仅用于一次性 VM/授权测试机，不得在生产机静默安装。'
    Write-Host '  本脚本未启动 BCU，也未卸载或更改任何现有软件。请从开始菜单启动；真实受保护动作仍会请求 UAC 与宿主确认。'
    Write-Host '  如宿主按钮仍未就绪，请确认签名状态与安装路径，并查看安装失败时的错误信息或文档中的手工验证命令。'
} catch {
    $err = $_
    Write-Host ''
    Write-Host ("安装失败：" + $err.Exception.Message) -ForegroundColor Red
    if (-not $completed) {
        Write-Host '正在尽力回滚本次安装产生的证书信任、快捷方式、卸载项和首次创建的文件。' -ForegroundColor Yellow
        if ($registryWritten) { try { Remove-UninstallRegistryEntry } catch { Write-Warning "移除注册表项失败：$($_.Exception.Message)" } }
        if ($shortcutCreated -and (Test-Path -LiteralPath $StartMenuShortcut)) { try { Remove-Item -LiteralPath $StartMenuShortcut -Force } catch { Write-Warning "移除开始菜单快捷方式失败：$($_.Exception.Message)" } }
        if ($desktopCreated -and $DesktopShortcutPath -and (Test-Path -LiteralPath $DesktopShortcutPath)) { try { Remove-Item -LiteralPath $DesktopShortcutPath -Force } catch { Write-Warning "移除桌面快捷方式失败：$($_.Exception.Message)" } }
        if ($createdCert -and $createdCertThumb) {
            try { Remove-OwnCertificateTrust $createdCertThumb } catch { Write-Warning "回滚测试证书失败：$($_.Exception.Message)" }
        } elseif ($addedTrustStores.Count -gt 0) {
            foreach ($store in $addedTrustStores) {
                $certPath = 'Cert:\LocalMachine\' + $store + '\' + $script:Thumbprint
                if (Test-Path -LiteralPath $certPath) { try { Remove-Item -LiteralPath $certPath -Force -ErrorAction SilentlyContinue } catch { Write-Warning "回滚 $store 信任失败：$($_.Exception.Message)" } }
            }
        }
        if ($hostExisted) {
            if ($hostBackupMoved -and $hostBackupPath -and (Test-Path -LiteralPath $hostBackupPath)) {
                if (Test-Path -LiteralPath $HostRoot) { try { Remove-Item -LiteralPath $HostRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚新宿主目录失败：$($_.Exception.Message)" } }
                if (-not (Test-Path -LiteralPath $HostRoot)) {
                    try {
                        Move-Item -LiteralPath $hostBackupPath -Destination $HostRoot -Force
                        $hostBackupMoved = $false
                        Write-Warning "已恢复旧宿主目录：$HostRoot"
                    } catch { Write-Warning "恢复旧宿主目录失败，旧版本保留在：$hostBackupPath（$($_.Exception.Message)）" }
                }
            }
        } elseif (Test-Path -LiteralPath $HostRoot) {
            try { Remove-Item -LiteralPath $HostRoot -Recurse -Force } catch { Write-Warning "回滚宿主目录失败：$($_.Exception.Message)" }
        }
        # Roll back the protected uninstaller copy. On an update, restore the previous protected
        # uninstaller if one existed; otherwise remove the newly copied file so it cannot remain
        # after a failed first install or an old-host restore.
        if ($protectedUninstallerExisted -and $null -ne $previousProtectedUninstallerBytes) {
            if (Test-Path -LiteralPath $HostParent -PathType Container) {
                try { [IO.File]::WriteAllBytes($UninstallScriptInstalled, $previousProtectedUninstallerBytes); Write-Warning "已恢复旧的受保护卸载脚本：$UninstallScriptInstalled" }
                catch { Write-Warning "恢复旧受保护卸载脚本失败：$($_.Exception.Message)" }
            }
        } elseif (Test-Path -LiteralPath $UninstallScriptInstalled -PathType Leaf) {
            try { Remove-Item -LiteralPath $UninstallScriptInstalled -Force -ErrorAction Stop; Write-Step "已回滚新复制的受保护卸载脚本：$UninstallScriptInstalled" }
            catch { Write-Warning "回滚受保护卸载脚本失败：$($_.Exception.Message)" }
        }
        if (-not $appExisted -and (Test-Path -LiteralPath $AppRoot)) { try { Remove-Item -LiteralPath $AppRoot -Recurse -Force } catch { Write-Warning "回滚应用目录失败：$($_.Exception.Message)" } }
        if (-not $installRootExisted -and (Test-Path -LiteralPath $InstallRoot)) { try { Remove-Item -LiteralPath $InstallRoot -Recurse -Force } catch { Write-Warning "回滚安装根失败：$($_.Exception.Message)" } }
        if (-not $hostParentExisted -and (Test-Path -LiteralPath $HostParent)) { try { Remove-Item -LiteralPath $HostParent -Recurse -Force } catch { Write-Warning "回滚宿主父目录失败：$($_.Exception.Message)" } }
        if (-not $dataExisted -and (Test-Path -LiteralPath $DataRoot)) { try { Remove-Item -LiteralPath $DataRoot -Recurse -Force } catch { Write-Warning "回滚数据目录失败：$($_.Exception.Message)" } }
    }
    exit 1
} finally {
    if ($tempCer -and (Test-Path -LiteralPath $tempCer)) { Remove-Item -LiteralPath $tempCer -Force -ErrorAction SilentlyContinue }
}
exit 0
