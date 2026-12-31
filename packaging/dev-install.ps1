<#
    BCU Agent development-only integrated installer.
    TEST USE ONLY on a disposable VM or an explicitly authorised computer.
    This script creates and trusts a self-signed code-signing certificate in the local
    machine certificate stores, installs the self-contained host into Program Files and
    deploys the app to the current user's LocalAppData. It does not start BCU or make
    any software changes. Do not run on a production machine.

    SECURITY: The uninstaller exposed through HKLM UninstallString is copied into the
    administrator-protected %ProgramFiles%\BCU Agent directory, never into LocalAppData.
    Marker/directory prechecks, fresh DACLs, certificate identity checks and atomic marker
    updates are intentionally conservative because this script runs elevated.
#>
[CmdletBinding()]
param(
    [switch]$DesktopShortcut
)
$ErrorActionPreference = 'Stop'

# ---- Security constants (well-known SIDs avoid locale-specific account names) ----
$SidType = [System.Security.Principal.SecurityIdentifier]
$SidSystem = 'S-1-5-18'
$SidAdmin = 'S-1-5-32-544'
$SidUsers = 'S-1-5-32-545'
$SidCreatorOwner = 'S-1-3-0'
$SidTrustedInstaller = 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464'
$TrustedOwnerSids = @($SidSystem, $SidAdmin, $SidTrustedInstaller)
$TrustedWriterSids = @($SidSystem, $SidAdmin, $SidTrustedInstaller)
# Use atomic write-like bits only. Composite values such as Modify/FullControl contain read and
# Synchronize bits too; OR-ing them into a mask would misclassify ReadAndExecute as write.
$WriteLikeMask = [int]([System.Security.AccessControl.FileSystemRights]::WriteData -bor
    [System.Security.AccessControl.FileSystemRights]::AppendData -bor
    [System.Security.AccessControl.FileSystemRights]::WriteAttributes -bor
    [System.Security.AccessControl.FileSystemRights]::WriteExtendedAttributes -bor
    [System.Security.AccessControl.FileSystemRights]::Delete -bor
    [System.Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor
    [System.Security.AccessControl.FileSystemRights]::ChangePermissions -bor
    [System.Security.AccessControl.FileSystemRights]::TakeOwnership)
$DevSubject = 'CN=BCU Agent Development Test'
$CodeSigningOid = '1.3.6.1.5.5.7.3.3'
$ReuseRemainingDays = 30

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
        Fail "$Label 路径无效或为空：'$Path'。请以目标用户会话运行 64 位 Windows PowerShell 5.1 并检查 LOCALAPPDATA/ProgramFiles/ProgramData 环境。"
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
                Fail "$Label 路径包含重解析点/junction，拒绝继续：$current"
            }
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

function Get-UnexpectedWriterSids([object]$Acl, [string[]]$AllowedWriterSids) {
    $bad = New-Object System.Collections.Generic.List[string]
    foreach ($rule in @($Acl.GetAccessRules($true, $true, $SidType))) {
        if ($rule.AccessControlType -ne [System.Security.AccessControl.AccessControlType]::Allow) { continue }
        if (([int]$rule.FileSystemRights -band $WriteLikeMask) -eq 0) { continue }
        $sidValue = $rule.IdentityReference.Value
        if ($AllowedWriterSids -notcontains $sidValue) {
            if (-not $bad.Contains($sidValue)) { $bad.Add($sidValue) }
        }
    }
    return $bad.ToArray()
}

function Assert-ExistingTrustedTree([string]$Root, [string]$Label) {
    if (-not (Test-Path -LiteralPath $Root)) { return }
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) { Fail "$Label 已存在但不是目录：$Root；拒绝安装，未做任何证书/文件改动。" }
    $objects = @(Get-TreeObjectsNoReparse $Root)
    foreach ($obj in $objects) {
        $acl = Get-Acl -LiteralPath $obj
        $owner = $acl.GetOwner($SidType)
        if ($TrustedOwnerSids -notcontains $owner.Value) {
            Fail "$Label 现有对象 owner 不是 SYSTEM/Administrators/TrustedInstaller：$obj（owner=$($owner.Value)）。可能存在普通用户预植/不受保护目录；拒绝安装，未做任何证书/文件改动。"
        }
        $bad = @(Get-UnexpectedWriterSids $acl $TrustedWriterSids)
        if ($bad.Count -gt 0) {
            Fail "$Label 现有对象存在非受信主体显式/继承写权限：$obj（$($bad -join ', ')）。拒绝安装，未做任何证书/文件改动。"
        }
    }
    Write-Ok "$Label 既有内容通过 owner/DACL/reparse 预检（$($objects.Count) 个对象）"
}

function Assert-ExistingUserTree([string]$Root, [string]$Label, [string[]]$AllowedOwnerSids, [string[]]$AllowedWriterSids) {
    if (-not (Test-Path -LiteralPath $Root)) { return }
    if (-not (Test-Path -LiteralPath $Root -PathType Container)) { Fail "$Label 已存在但不是目录：$Root；拒绝安装，未做任何证书/文件改动。" }
    $objects = @(Get-TreeObjectsNoReparse $Root)
    foreach ($obj in $objects) {
        $acl = Get-Acl -LiteralPath $obj
        $owner = $acl.GetOwner($SidType)
        if ($AllowedOwnerSids -notcontains $owner.Value) {
            Fail "$Label 现有对象 owner 不属于当前用户/受信主体：$obj（owner=$($owner.Value)）。拒绝安装，未做任何证书/文件改动。"
        }
        $bad = @(Get-UnexpectedWriterSids $acl $AllowedWriterSids)
        if ($bad.Count -gt 0) {
            Fail "$Label 现有对象存在超出当前用户可写范围的写权限：$obj（$($bad -join ', ')）。拒绝安装，未做任何证书/文件改动。"
        }
    }
    Write-Ok "$Label 既有内容通过 owner/DACL/reparse 预检（$($objects.Count) 个对象）"
}

function Assert-ProtectedTreeAcl([string]$Root, [bool]$AllowUsersReadExecute, [string]$Label) {
    $objects = @(Get-TreeObjectsNoReparse $Root)
    $allowedSids = @($SidSystem, $SidAdmin)
    if ($AllowUsersReadExecute) { $allowedSids += $SidUsers }
    foreach ($obj in $objects) {
        $acl = Get-Acl -LiteralPath $obj
        if (-not $acl.AreAccessRulesProtected) { Fail "$Label 读回校验失败：对象仍允许继承 ACL：$obj" }
        $owner = $acl.GetOwner($SidType)
        if ($TrustedOwnerSids -notcontains $owner.Value) { Fail "$Label 读回校验失败：对象 owner 不可信：$obj（$($owner.Value)）" }
        foreach ($rule in @($acl.GetAccessRules($true, $true, $SidType))) {
            if ($rule.AccessControlType -ne [System.Security.AccessControl.AccessControlType]::Allow) { continue }
            $sidValue = $rule.IdentityReference.Value
            if ($allowedSids -notcontains $sidValue) { Fail "$Label 读回校验失败：对象存在预期之外的 Allow SID $sidValue：$obj" }
            if (($sidValue -eq $SidUsers) -and (([int]$rule.FileSystemRights -band $WriteLikeMask) -ne 0)) {
                Fail "$Label 读回校验失败：Users 仍具有写类权限：$obj（$($rule.FileSystemRights)）"
            }
        }
    }
    Write-Ok "$Label 最终 DACL/owner 读回校验通过（$($objects.Count) 个对象，均为全新受保护 ACL）"
}

function Set-ProtectedDirectoryAcl([string]$Path, [string]$Label, [bool]$AllowUsersReadExecute) {
    if (-not (Test-Path -LiteralPath $Path -PathType Container)) { Fail "$Label 目录不存在：$Path" }
    $objects = @(Get-TreeObjectsNoReparse $Path)
    $systemSid = New-Object System.Security.Principal.SecurityIdentifier($SidSystem)
    $adminSid = New-Object System.Security.Principal.SecurityIdentifier($SidAdmin)
    $usersSid = New-Object System.Security.Principal.SecurityIdentifier($SidUsers)
    $noneInheritance = [System.Security.AccessControl.InheritanceFlags]::None
    $nonePropagation = [System.Security.AccessControl.PropagationFlags]::None
    $allowType = [System.Security.AccessControl.AccessControlType]::Allow
    foreach ($obj in $objects) {
        $isDirectory = (([IO.File]::GetAttributes($obj) -band [IO.FileAttributes]::Directory) -ne 0)
        if ($isDirectory) {
            $security = New-Object System.Security.AccessControl.DirectorySecurity
            $inheritance = [System.Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [System.Security.AccessControl.InheritanceFlags]::ObjectInherit
        } else {
            $security = New-Object System.Security.AccessControl.FileSecurity
            $inheritance = $noneInheritance
        }
        # Start from a completely new protected DACL: no inherited rules, no pre-existing explicit ACEs.
        $security.SetAccessRuleProtection($true, $false)
        $security.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($systemSid, [System.Security.AccessControl.FileSystemRights]::FullControl, $inheritance, $nonePropagation, $allowType)))
        $security.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($adminSid, [System.Security.AccessControl.FileSystemRights]::FullControl, $inheritance, $nonePropagation, $allowType)))
        if ($AllowUsersReadExecute) {
            $security.AddAccessRule((New-Object System.Security.AccessControl.FileSystemAccessRule($usersSid, [System.Security.AccessControl.FileSystemRights]::ReadAndExecute, $inheritance, $nonePropagation, $allowType)))
        }
        $security.SetOwner($adminSid)
        try { Set-Acl -LiteralPath $obj -AclObject $security -ErrorAction Stop }
        catch { Fail "$Label 设置全新 DACL/owner 失败：$obj（$($_.Exception.Message)）" }
    }
    Assert-ProtectedTreeAcl $Path $AllowUsersReadExecute $Label
}

function Find-SignTool {
    # Never search PATH: a standard user can plant signtool.exe in a user-writable PATH entry.
    # Only inspect Windows Kits x64 under the runtime-program-files locations and require a
    # valid Authenticode signature from Microsoft Corporation.
    $roots = @()
    foreach ($folder in @([Environment+SpecialFolder]::ProgramFiles, [Environment+SpecialFolder]::ProgramFilesX86)) {
        $value = [Environment]::GetFolderPath($folder)
        if (-not [string]::IsNullOrWhiteSpace($value) -and [IO.Path]::IsPathRooted($value)) {
            $full = [IO.Path]::GetFullPath($value)
            if ($roots -notcontains $full) { $roots += $full }
        }
    }
    if ($roots.Count -eq 0) { Fail '无法解析 Program Files / Program Files (x86)，不能定位 Windows SDK signtool.exe。' }
    $candidates = @()
    foreach ($root in $roots) {
        $kitsRoot = Join-Path $root 'Windows Kits\10\bin'
        if (Test-Path -LiteralPath $kitsRoot -PathType Container) {
            $dirs = @(Get-ChildItem -LiteralPath $kitsRoot -Directory -ErrorAction Stop | Sort-Object Name -Descending)
            foreach ($dir in $dirs) {
                $candidate = Join-Path $dir.FullName 'x64\signtool.exe'
                if (Test-Path -LiteralPath $candidate -PathType Leaf) { $candidates += [IO.Path]::GetFullPath($candidate) }
            }
        }
    }
    if ($candidates.Count -eq 0) {
        Fail '未在受保护的 Program Files\Windows Kits\10\bin\*\x64\signtool.exe 找到 Microsoft 签名工具；请安装 Windows SDK Signing Tools。不会从 PATH 或用户可写目录执行 signtool。'
    }
    $failures = @()
    foreach ($candidate in $candidates) {
        $trustedLocation = $false
        foreach ($root in $roots) {
            if ($candidate.StartsWith($root.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase)) { $trustedLocation = $true }
        }
        if (-not $trustedLocation) { $failures += "$candidate（不在受保护 Program Files 根下）"; continue }
        try { Assert-NoReparsePoints $candidate 'signtool' } catch { $failures += "$candidate（$($_.Exception.Message)）"; continue }
        $sig = Get-AuthenticodeSignature -FilePath $candidate
        if ($sig.Status -ne 'Valid' -or -not $sig.SignerCertificate) { $failures += "$candidate（Authenticode Status=$($sig.Status)）"; continue }
        if ($sig.SignerCertificate.Subject -cnotmatch '(^|,\s*)CN=Microsoft Corporation(,|$)') {
            $failures += "$candidate（签名主体不是 Microsoft Corporation：$($sig.SignerCertificate.Subject)）"; continue
        }
        Write-Ok "已校验 signtool（Microsoft 有效签名）：$candidate"
        return $candidate
    }
    Fail ("没有通过受保护路径/Authenticode/Microsoft 主体校验的 signtool.exe：" + ($failures -join '; ') + "。请安装 Windows SDK Signing Tools。")
}

function Get-CertificateStoreItem([string]$Store, [string]$Thumbprint) {
    if ($Thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { return $null }
    $path = 'Cert:\LocalMachine\' + $Store + '\' + $Thumbprint.ToUpperInvariant()
    if (-not (Test-Path -LiteralPath $path)) { return $null }
    return Get-Item -LiteralPath $path
}

function Test-IsDevSigningCertificate([object]$Cert, [string]$Thumbprint, [bool]$RequireReuseWindow) {
    if ($null -eq $Cert -or $Thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { return $false }
    try {
        if ($Cert.Thumbprint.ToUpperInvariant() -ne $Thumbprint.ToUpperInvariant()) { return $false }
        if ([string]$Cert.Subject -cne $DevSubject) { return $false }
        if (-not $Cert.HasPrivateKey) { return $false }
        $eku = @($Cert.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.37' }) | Select-Object -First 1
        if (-not $eku) { return $false }
        $hasCodeSigning = $false
        foreach ($oid in @($eku.EnhancedKeyUsage)) {
            if ($oid.Value -eq $CodeSigningOid) { $hasCodeSigning = $true }
        }
        if (-not $hasCodeSigning) { return $false }
        if ($RequireReuseWindow) {
            if ($Cert.NotAfter -le (Get-Date).AddDays($ReuseRemainingDays)) { return $false }
            if ($Cert.NotBefore -gt (Get-Date).AddMinutes(5)) { return $false }
        }
        return $true
    } catch { return $false }
}

function Remove-CertificateStoresStrict([string]$Thumbprint, [bool]$KeepPrivateKeyOnTrustFailure, [string]$ExpectedSubject) {
    # Deletes in Root -> TrustedPublisher -> My order and verifies absence after each delete.
    # Deletion errors are always captured and verified; they are never suppressed. Returns failure messages.
    if ($Thumbprint -notmatch '^[0-9A-Fa-f]{40}$') { return @('指纹格式无效，拒绝删除证书') }
    $failures = New-Object System.Collections.Generic.List[string]
    if ($ExpectedSubject) {
        # Identity preflight for every store before deleting any certificate for this thumbprint.
        foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
            $certPath = 'Cert:\LocalMachine\' + $store + '\' + $Thumbprint.ToUpperInvariant()
            if (Test-Path -LiteralPath $certPath) {
                $certItem = Get-Item -LiteralPath $certPath
                if ($certItem.Thumbprint.ToUpperInvariant() -ne $Thumbprint.ToUpperInvariant() -or [string]$certItem.Subject -cne $ExpectedSubject) {
                    $failures.Add("$store 中指纹/主体不是预期开发证书（subject=$($certItem.Subject)），拒绝删除")
                }
            }
        }
        if ($failures.Count -gt 0) { return $failures.ToArray() }
    }
    $trustFailed = $false
    foreach ($store in @('Root', 'TrustedPublisher', 'My')) {
        if ($store -eq 'My' -and $KeepPrivateKeyOnTrustFailure -and $trustFailed) { break }
        $certPath = 'Cert:\LocalMachine\' + $store + '\' + $Thumbprint.ToUpperInvariant()
        if (Test-Path -LiteralPath $certPath) {
            try { Remove-Item -LiteralPath $certPath -Force -ErrorAction Stop }
            catch {
                $failures.Add("$store 删除失败：$($_.Exception.Message)")
                if ($store -ne 'My') { $trustFailed = $true }
                continue
            }
        }
        if (Test-Path -LiteralPath $certPath) {
            $failures.Add("$store 删除后证书仍存在")
            if ($store -ne 'My') { $trustFailed = $true }
        }
    }
    return $failures.ToArray()
}

function Write-ResidualCertificateWarning([string]$Thumbprint, [string[]]$Failures) {
    Write-Host ''
    Write-Host ("警告：仍有测试证书残留，必须管理员手工清理！thumbprint=$Thumbprint") -ForegroundColor Red
    foreach ($failure in @($Failures)) { Write-Host ("  - " + $failure) -ForegroundColor Red }
    Write-Host '  手工清理命令（逐条执行；只针对上述 thumbprint）：' -ForegroundColor Yellow
    Write-Host ("    certutil -delstore Root $Thumbprint") -ForegroundColor Yellow
    Write-Host ("    certutil -delstore TrustedPublisher $Thumbprint") -ForegroundColor Yellow
    Write-Host ("    certutil -delstore My $Thumbprint") -ForegroundColor Yellow
    Write-Host ("  或：Remove-Item -LiteralPath 'Cert:\LocalMachine\Root\$Thumbprint','Cert:\LocalMachine\TrustedPublisher\$Thumbprint','Cert:\LocalMachine\My\$Thumbprint' -Force -ErrorAction Stop") -ForegroundColor Yellow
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

function ConvertTo-SingleQuotedLiteral([string]$Value) {
    return "'" + $Value.Replace("'", "''") + "'"
}

function Get-DevUninstallCommandLine([string]$UninstallScript, [string]$SystemRoot) {
    # Windows ARP may start UninstallString without elevation. The outer Windows PowerShell
    # self-elevates a second Windows PowerShell 5.1 process via -Verb RunAs. The inner -File
    # argument is built as one string containing quoted paths using [char]34 at runtime; this
    # avoids unreliable Start-Process array quoting for paths with spaces and keeps the outer
    # -Command payload free of literal embedded double quotes.
    if ([string]::IsNullOrWhiteSpace($SystemRoot)) { throw 'SystemRoot 为空，无法构造卸载命令。' }
    $outerPs = Join-Path $SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
    $quotedPathExpr = "('-NoProfile -ExecutionPolicy Bypass -File ' + [char]34 + " + (ConvertTo-SingleQuotedLiteral $UninstallScript) + " + [char]34)"
    $startProcess = 'Start-Process -FilePath ' + (ConvertTo-SingleQuotedLiteral $outerPs) + ' -Verb RunAs -ArgumentList ' + $quotedPathExpr
    return '"' + $outerPs + '" -NoProfile -ExecutionPolicy Bypass -Command "' + $startProcess + '"'
}

function Write-UninstallRegistryEntry([string]$InstallRoot, [string]$AppRoot, [string]$UninstallScript) {
    $keyPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment'
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    $key = $base.CreateSubKey($keyPath)
    try {
        $uninstallCommand = Get-DevUninstallCommandLine $UninstallScript $env:SystemRoot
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

function Get-UninstallRegistrySnapshot {
    # Read-only snapshot of the previous development uninstall entry so a failed upgrade can
    # restore it instead of merely deleting the (possibly pre-existing) key.
    $keyPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment'
    $values = New-Object System.Collections.Generic.List[object]
    $existed = $false
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $key = $base.OpenSubKey($keyPath, $false)
        if ($key) {
            try {
                $existed = $true
                foreach ($name in @($key.GetValueNames())) {
                    $kind = $key.GetValueKind($name)
                    $value = $key.GetValue($name, $null, [Microsoft.Win32.RegistryValueOptions]::DoNotExpandEnvironmentNames)
                    $values.Add([pscustomobject]@{ Name = [string]$name; Kind = $kind; Value = $value })
                }
            } finally { $key.Dispose() }
        }
    } finally { $base.Dispose() }
    return [pscustomobject]@{ Existed = $existed; Values = $values.ToArray() }
}

function Restore-UninstallRegistrySnapshot([object]$Snapshot) {
    $keyPath = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\BCUAgentDevelopment'
    Remove-UninstallRegistryEntry
    if ($null -eq $Snapshot -or -not $Snapshot.Existed) { return }
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $key = $base.CreateSubKey($keyPath)
        try {
            foreach ($entry in @($Snapshot.Values)) {
                $key.SetValue([string]$entry.Name, $entry.Value, [Microsoft.Win32.RegistryValueKind]$entry.Kind)
            }
        } finally { $key.Dispose() }
    } finally { $base.Dispose() }
}

function New-DevShortcut([string]$ShortcutPath, [string]$TargetPath, [string]$WorkingDirectory) {
    $shell = New-Object -ComObject WScript.Shell
    try {
        $shortcut = $shell.CreateShortcut($ShortcutPath)
        $shortcut.TargetPath = $TargetPath
        $shortcut.WorkingDirectory = $WorkingDirectory
        $shortcut.Description = 'BCU Agent 开发测试版（自签名，仅测试）'
        $shortcut.IconLocation = $TargetPath + ',0'
        $shortcut.Save()
    } finally {
        [void][Runtime.InteropServices.Marshal]::ReleaseComObject($shell)
    }
}

function Write-AtomicBytesFile([string]$Path, [byte[]]$Bytes) {
    $directory = Split-Path -Parent $Path
    $leaf = Split-Path -Leaf $Path
    if (-not (Test-Path -LiteralPath $directory -PathType Container)) { Fail "原子写入目标目录不存在：$directory" }
    $tempPath = Join-Path $directory ('.' + $leaf + '.tmp-' + [Guid]::NewGuid().ToString('N'))
    try {
        [IO.File]::WriteAllBytes($tempPath, $Bytes)
        if (Test-Path -LiteralPath $Path -PathType Leaf) { [IO.File]::Replace($tempPath, $Path, [NullString]::Value) }
        else { [IO.File]::Move($tempPath, $Path) }
    } finally {
        if (Test-Path -LiteralPath $tempPath -PathType Leaf) { Remove-Item -LiteralPath $tempPath -Force -ErrorAction SilentlyContinue }
    }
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

# -------------------- Initial validation (read-only) --------------------
if (-not (Test-IsAdministrator)) {
    Write-Host '需要管理员权限：请右键“以管理员身份运行”64 位 Windows PowerShell，再执行 install.ps1。' -ForegroundColor Red
    Write-Host '本脚本仅用于一次性 VM 或已授权的测试机；不会在当前普通权限会话继续，也不会自动提权。' -ForegroundColor Red
    exit 1
}
if (-not [Environment]::Is64BitOperatingSystem -or -not [Environment]::Is64BitProcess) {
    Write-Host '请使用 64 位 Windows PowerShell 运行安装脚本。' -ForegroundColor Red
    Write-Host '32 位 PowerShell 会把 Program Files 解析为 Program Files (x86)，导致宿主路径与守卫不一致；请从开始菜单打开 64 位 Windows PowerShell 并右键“以管理员身份运行”。' -ForegroundColor Red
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
$outerPowerShell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
if (-not (Test-Path -LiteralPath $outerPowerShell -PathType Leaf)) { Fail "缺少 64 位 Windows PowerShell：$outerPowerShell" }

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
$StartMenuShortcut = [IO.Path]::GetFullPath((Join-Path $StartMenuPrograms 'BCU Agent 开发版.lnk'))
$desktopDir = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
$DesktopShortcutPath = $null
if (-not [string]::IsNullOrWhiteSpace($desktopDir)) {
    $DesktopShortcutPath = [IO.Path]::GetFullPath((Join-Path $desktopDir 'BCU Agent 开发版.lnk'))
}

foreach ($pair in @(
    @($AppRoot, '安装 app'), @($HostRoot, '安装 host'), @($DataRoot, '数据目录'), @($InstallRoot, '安装根'), @($HostParent, '宿主父目录')
)) { Assert-NoReparsePoints $pair[0] $pair[1] }

Test-PayloadFiles $ScriptRoot $ManifestPath
foreach ($required in @('BCUninstaller.exe','BCUninstaller.dll','BCUninstaller.deps.json','BCUninstaller.runtimeconfig.json','Octokit.dll','unigetui\UniGetUI.exe','unigetui\uniget.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $AppPayload $required) -PathType Leaf)) { Fail "payload\app 缺少 $required" }
}
if (-not (Test-Path -LiteralPath (Join-Path $HostPayload 'bcu-agent-host.exe') -PathType Leaf)) { Fail 'payload\host 缺少 bcu-agent-host.exe' }
if (-not (Test-Path -LiteralPath (Join-Path $HostPayload 'bcu-agent-host.runtimeconfig.json') -PathType Leaf)) { Fail 'payload\host 不是完整的自包含发布。' }

# ---- Pre-existing directory security checks happen BEFORE reading marker or modifying anything ----
$currentIdentity = [Security.Principal.WindowsIdentity]::GetCurrent()
$currentUserSidValue = $currentIdentity.User.Value
$userDataParent = Join-Path $LocalAppData 'Programs'
if (-not (Test-Path -LiteralPath $userDataParent -PathType Container)) { $userDataParent = $LocalAppData }
$baselineAcl = Get-Acl -LiteralPath $userDataParent
$baselineWriterSids = @()
foreach ($rule in @($baselineAcl.GetAccessRules($true, $true, $SidType))) {
    if ($rule.AccessControlType -eq [System.Security.AccessControl.AccessControlType]::Allow -and (([int]$rule.FileSystemRights -band $WriteLikeMask) -ne 0)) {
        $sidValue = $rule.IdentityReference.Value
        if ($baselineWriterSids -notcontains $sidValue) { $baselineWriterSids += $sidValue }
    }
}
$AllowedAppOwnerSids = @($currentUserSidValue) + $TrustedOwnerSids | Select-Object -Unique
$AllowedAppWriterSids = @($currentUserSidValue, $SidCreatorOwner) + $TrustedWriterSids + $baselineWriterSids | Select-Object -Unique

if (Test-Path -LiteralPath $DataRoot) { Assert-ExistingTrustedTree $DataRoot '数据目录 ProgramData\BCU Agent' }
if (Test-Path -LiteralPath $HostParent) { Assert-ExistingTrustedTree $HostParent '宿主父目录 Program Files\BCU Agent' }
if (Test-Path -LiteralPath $HostRoot) { Assert-ExistingTrustedTree $HostRoot '宿主目录 Program Files\BCU Agent\host' }
if (Test-Path -LiteralPath $InstallRoot) { Assert-ExistingUserTree $InstallRoot '用户安装根 LocalAppData\Programs\BCU Agent' $AllowedAppOwnerSids $AllowedAppWriterSids }
if (Test-Path -LiteralPath $AppRoot) { Assert-ExistingUserTree $AppRoot '应用目录 app' $AllowedAppOwnerSids $AllowedAppWriterSids }
if (Test-Path -LiteralPath $StartMenuShortcut -PathType Container) { Fail "开始菜单快捷方式路径已存在但不是 .lnk 文件：$StartMenuShortcut" }
if ($DesktopShortcutPath -and (Test-Path -LiteralPath $DesktopShortcutPath -PathType Container)) { Fail "桌面快捷方式路径已存在但不是 .lnk 文件：$DesktopShortcutPath" }

# ---- Read and validate the previous marker only after DataRoot passed the protected-tree precheck ----
$oldMarkerExisted = $false
$oldMarkerBytes = $null
$previousMarker = $null
$previousThumb = $null
$pendingThumbs = @()
if (Test-Path -LiteralPath $MarkerPath -PathType Leaf) {
    try { $oldMarkerBytes = [IO.File]::ReadAllBytes($MarkerPath); $oldMarkerExisted = $true }
    catch { Fail "无法读取既有开发安装 marker（未做任何改动）：$($_.Exception.Message)" }
    try {
        $markerText = [Text.Encoding]::UTF8.GetString($oldMarkerBytes)
        $previousMarker = $markerText | ConvertFrom-Json
    } catch { Fail "既有开发安装 marker 无法解析，拒绝安装（未做任何改动）：$($_.Exception.Message)" }
    if ($null -eq $previousMarker -or -not ($previousMarker.DevSelfSigned -is [bool]) -or -not $previousMarker.DevSelfSigned -or [string]$previousMarker.Product -cne 'BCU Agent Development' -or
        [string]$previousMarker.CertificateSubject -cne $DevSubject -or [string]$previousMarker.CertificateThumbprint -notmatch '^[0-9A-Fa-f]{40}$') {
        Fail '既有开发安装 marker 的产品/自签标志/证书主体/指纹校验失败，拒绝安装（未做任何改动）。'
    }
    $previousThumb = ([string]$previousMarker.CertificateThumbprint).ToUpperInvariant()
    if ($previousMarker.PendingUninstallCertificateThumbprints) {
        foreach ($pendingValue in @($previousMarker.PendingUninstallCertificateThumbprints)) {
            if ([string]$pendingValue -notmatch '^[0-9A-Fa-f]{40}$') { Fail '既有 marker 中的待清理证书指纹格式无效，拒绝安装（未做任何改动）。' }
            $pendingThumbs += ([string]$pendingValue).ToUpperInvariant()
        }
        $pendingThumbs = @($pendingThumbs | Select-Object -Unique)
    }
} elseif (Test-Path -LiteralPath $MarkerPath) {
    Fail "既有安装 marker 路径不是普通文件：$MarkerPath；拒绝安装（未做任何改动）。"
}

$previousThumbIsOwnDevCert = $false
if ($previousThumb) {
    $oldCert = Get-CertificateStoreItem 'My' $previousThumb
    $previousThumbIsOwnDevCert = Test-IsDevSigningCertificate $oldCert $previousThumb $false
}

$Signtool = Find-SignTool
foreach ($cmd in @('New-SelfSignedCertificate', 'Export-Certificate', 'Import-Certificate')) {
    if (-not (Get-Command $cmd -ErrorAction SilentlyContinue)) { Fail "缺少 PowerShell PKI 命令 $cmd；请用 64 位 Windows PowerShell 5.1（管理员）运行。" }
}

$script:Thumbprint = $null
$reuseCert = $false
if ($previousThumb -and $previousThumbIsOwnDevCert) {
    if (Test-IsDevSigningCertificate $oldCert $previousThumb $true) {
        $script:Thumbprint = $previousThumb
        $reuseCert = $true
        Write-Step ("检测到上次开发安装的测试证书为可验证开发证书且剩余有效期超过 {0} 天，将复用：{1}" -f $ReuseRemainingDays, $previousThumb)
    } else {
        Write-Step "旧开发证书剩余有效期不足 $ReuseRemainingDays 天或尚未生效；将创建新开发证书，并在成功后清理旧证书。"
    }
} elseif ($previousThumb) {
    Write-Warning "旧 marker 记录的指纹未在 LocalMachine\My 中验证为具备私钥/开发主体/代码签名 EKU 的本产品开发证书；不复用，也不会删除任何其他证书。"
}

$appExisted = Test-Path -LiteralPath $AppRoot
$hostExisted = Test-Path -LiteralPath $HostRoot
$installRootExisted = Test-Path -LiteralPath $InstallRoot
$dataExisted = Test-Path -LiteralPath $DataRoot
$hostParentExisted = Test-Path -LiteralPath $HostParent
$startMenuExisted = Test-Path -LiteralPath $StartMenuShortcut -PathType Leaf
$desktopExisted = [bool]($DesktopShortcutPath -and (Test-Path -LiteralPath $DesktopShortcutPath -PathType Leaf))

$protectedUninstallerExisted = Test-Path -LiteralPath $UninstallScriptInstalled -PathType Leaf
$previousProtectedUninstallerBytes = $null
if ($protectedUninstallerExisted) {
    $uninstallerAttrs = [IO.File]::GetAttributes($UninstallScriptInstalled)
    if (($uninstallerAttrs -band [IO.FileAttributes]::ReparsePoint) -ne 0) { Fail "受保护卸载脚本路径是重解析点，拒绝继续：$UninstallScriptInstalled" }
    try { $previousProtectedUninstallerBytes = [IO.File]::ReadAllBytes($UninstallScriptInstalled) }
    catch { Fail "无法读取现有受保护卸载脚本以准备回滚：$($_.Exception.Message)" }
}
$oldRegistrySnapshot = Get-UninstallRegistrySnapshot

$createdCert = $false
$createdCertThumb = $null
$addedTrustStores = New-Object System.Collections.Generic.List[string]
$appBackupPath = $null
$appBackupMoved = $false
$hostBackupPath = $null
$hostBackupMoved = $false
$shortcutCreated = $false
$desktopCreated = $false
$registryWritten = $false
$markerWasWritten = $false
$tempCer = $null
$completed = $false

try {
    # ---- Create/secure the data root immediately; marker was already read from a pre-validated tree ----
    Write-Step '检查/准备受保护数据目录并立即收紧 ACL'
    if (-not $dataExisted) { New-Item -Path $DataRoot -ItemType Directory -Force | Out-Null }
    if (-not (Test-Path -LiteralPath $AuditRoot -PathType Container)) { New-Item -Path $AuditRoot -ItemType Directory -Force | Out-Null }
    Set-ProtectedDirectoryAcl $DataRoot '数据目录' $false

    Write-Step '停止已安装的 BCU/UniGetUI/宿主实例（仅匹配安装路径下的进程）'
    Stop-InstalledProcesses $AppRoot $HostRoot

    # ---- App: move old tree to a same-directory rollback backup, then deploy fresh files ----
    Write-Step '部署普通权限应用与官方 UniGetUI 便携后端到当前用户 LocalAppData'
    if ($appExisted) {
        $appBackupPath = Join-Path $InstallRoot ('app.old-' + [Guid]::NewGuid().ToString('N'))
        try { Move-Item -LiteralPath $AppRoot -Destination $appBackupPath -Force -ErrorAction Stop; $appBackupMoved = $true }
        catch { Fail "无法将既有 app 目录移动到回滚备份，已中止升级（未删除旧 app）：$($_.Exception.Message)" }
        Write-Step "旧应用目录已移至回滚备份：$appBackupPath"
    }
    if (-not (Test-Path -LiteralPath $InstallRoot -PathType Container)) { New-Item -Path $InstallRoot -ItemType Directory -Force | Out-Null }
    New-Item -Path $AppRoot -ItemType Directory -Force | Out-Null
    Copy-Item -Path (Join-Path $AppPayload '*') -Destination $AppRoot -Recurse -Force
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
    if ($appMissing.Count -gt 0) { Fail ("应用复制不完整或发生嵌套：" + (($appMissing | Select-Object -First 5) -join ', ')) }
    if (-not (Test-Path -LiteralPath (Join-Path $AppRoot 'unigetui\uniget.exe'))) { Fail '应用复制后缺少 unigetui\uniget.exe' }
    if ($appBackupMoved -and $appBackupPath) {
        $oldSettings = Join-Path $appBackupPath 'BCUninstaller.settings'
        if (Test-Path -LiteralPath $oldSettings -PathType Leaf) {
            try { Copy-Item -LiteralPath $oldSettings -Destination (Join-Path $AppRoot 'BCUninstaller.settings') -Force; Write-Step '已保留旧 app 中的 BCUninstaller.settings' }
            catch { Write-Warning "未能保留旧 BCUninstaller.settings：$($_.Exception.Message)" }
        }
    }
    Write-Ok "应用已部署：$AppRoot"

    # ---- Host + protected uninstaller ----
    Write-Step '部署自包含 x64 宿主到 Program Files\BCU Agent\host'
    if (-not (Test-Path -LiteralPath $HostParent -PathType Container)) { New-Item -Path $HostParent -ItemType Directory -Force | Out-Null }
    Write-Step '将卸载脚本复制到受保护的 Program Files\BCU Agent（随后统一重建全新 DACL）'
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

    # ---- Self-signed dev certificate ----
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
        if (-not (Test-IsDevSigningCertificate $cert $script:Thumbprint $true)) { Fail '待复用的开发证书校验失败；请重新运行安装或先清理旧开发安装。' }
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

    # ---- Fresh DACLs on the complete host parent tree (including uninstaller), host tree and data root ----
    Write-Step '重建宿主/数据目录全新受保护 DACL（不复用既有显式/继承 ACE）'
    Set-ProtectedDirectoryAcl $HostParent '宿主父目录' $true
    Set-ProtectedDirectoryAcl $HostRoot '宿主目录' $true
    Set-ProtectedDirectoryAcl $DataRoot '数据目录' $false

    $sigHost = Get-AuthenticodeSignature -FilePath (Join-Path $HostRoot 'bcu-agent-host.exe')
    if ($sigHost.Status -ne 'Valid') { Fail "最终宿主签名无效：Status=$($sigHost.Status)" }
    if ([string]::IsNullOrWhiteSpace($sigHost.SignerCertificate.Subject)) { Fail '最终宿主签名主体为空。' }
    if (-not (Test-Path -LiteralPath $AuditRoot -PathType Container)) { Fail 'audit 目录不存在。' }
    if (-not (Test-Path -LiteralPath $UninstallScriptInstalled -PathType Leaf)) { Fail '受保护卸载脚本不存在。' }

    # ---- Shortcuts: preserve existing files; rollback only removes shortcuts created by this run ----
    Write-Step '创建开始菜单快捷方式与开发卸载项'
    $targetExe = Join-Path $AppRoot 'BCUninstaller.exe'
    $workspace = $AppRoot
    if (-not $startMenuExisted) {
        New-Item -Path (Split-Path -Parent $StartMenuShortcut) -ItemType Directory -Force | Out-Null
        $shortcutCreated = $true
        New-DevShortcut $StartMenuShortcut $targetExe $workspace
        Write-Ok "开始菜单快捷方式：$StartMenuShortcut"
    } else {
        Write-Step "开始菜单快捷方式原已存在；保留现有快捷方式：$StartMenuShortcut"
    }
    if ($DesktopShortcut) {
        if ($DesktopShortcutPath -and (Test-Path -LiteralPath (Split-Path -Parent $DesktopShortcutPath) -PathType Container)) {
            if (-not $desktopExisted) {
                $desktopCreated = $true
                New-DevShortcut $DesktopShortcutPath $targetExe $workspace
                Write-Ok "桌面快捷方式：$DesktopShortcutPath"
            } else {
                Write-Step "桌面快捷方式原已存在；保留现有快捷方式：$DesktopShortcutPath"
            }
        } else { Write-Warning '桌面目录不可用，跳过桌面快捷方式。' }
    }
    $registryWritten = $true
    Write-UninstallRegistryEntry $InstallRoot $AppRoot $UninstallScriptInstalled

    # ---- Marker: validated old bytes were kept in memory; write atomically after DataRoot is protected ----
    $pendingThumbs = @($pendingThumbs | Where-Object { $_ -ne $script:Thumbprint } | Select-Object -Unique)
    $desktopMarker = $null
    if ($DesktopShortcutPath -and (Test-Path -LiteralPath $DesktopShortcutPath -PathType Leaf)) { $desktopMarker = $DesktopShortcutPath }
    $installedAt = (Get-Date).ToUniversalTime().ToString('o')
    $marker = [ordered]@{
        Product = 'BCU Agent Development'
        DevSelfSigned = $true
        CertificateThumbprint = $script:Thumbprint
        CertificateSubject = $DevSubject
        PendingUninstallCertificateThumbprints = @($pendingThumbs)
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
    $markerJson = $marker | ConvertTo-Json -Depth 5
    Write-AtomicBytesFile $MarkerPath ([Text.Encoding]::UTF8.GetBytes($markerJson))
    $markerWasWritten = $true
    Set-ProtectedDirectoryAcl $DataRoot '数据目录（含 marker）' $false
    $readBackMarker = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($MarkerPath)) | ConvertFrom-Json
    if ([string]$readBackMarker.CertificateThumbprint -ne $script:Thumbprint -or -not [string]::Equals([string]$readBackMarker.UninstallScript, $UninstallScriptInstalled, [System.StringComparison]::OrdinalIgnoreCase) -or [string]$readBackMarker.CertificateSubject -cne $DevSubject) {
        Fail 'marker 写入后读回校验失败。'
    }
    $completed = $true

    # ---- Success-only cleanup; failures here are loud warnings, never a false clean result ----
    $legacyUninstaller = Join-Path $InstallRoot 'uninstall.ps1'
    if (Test-Path -LiteralPath $legacyUninstaller -PathType Leaf) {
        try { Remove-Item -LiteralPath $legacyUninstaller -Force -ErrorAction Stop; Write-Step "已移除旧版位于 LocalAppData 的非受保护卸载脚本副本：$legacyUninstaller" }
        catch { Write-Warning "安装已完成，但旧版 LocalAppData 卸载脚本未能删除，请手工清理：$legacyUninstaller（$($_.Exception.Message)）" }
    }
    if ($previousThumb -and $previousThumb -ne $script:Thumbprint) {
        if ($previousThumbIsOwnDevCert) {
            try { $oldFailures = @(Remove-CertificateStoresStrict $previousThumb $true $DevSubject) }
            catch { $oldFailures = @("清理旧证书时出现异常：$($_.Exception.Message)") }
            if ($oldFailures.Count -gt 0) {
                Write-Warning ("升级安装已完成，但旧开发证书 {0} 未能完全清理：{1}" -f $previousThumb, ($oldFailures -join '; '))
                if ($pendingThumbs -notcontains $previousThumb) { $pendingThumbs += $previousThumb }
                $pendingThumbs = @($pendingThumbs | Select-Object -Unique)
                $marker['PendingUninstallCertificateThumbprints'] = @($pendingThumbs)
                try {
                    Write-AtomicBytesFile $MarkerPath ([Text.Encoding]::UTF8.GetBytes(($marker | ConvertTo-Json -Depth 5)))
                    Set-ProtectedDirectoryAcl $DataRoot '数据目录（记录待清理旧证书）' $false
                } catch { Write-Warning "未能把待清理旧证书指纹写入 marker：$($_.Exception.Message)" }
                Write-Host "警告：请管理员重新运行安装/卸载以重试清理旧开发证书 $previousThumb，或手工执行 certutil -delstore Root/TrustedPublisher/My $previousThumb。" -ForegroundColor Yellow
            } else { Write-Ok "已清理旧开发证书：$previousThumb" }
        } else {
            Write-Warning "旧 marker 指纹 $previousThumb 未验证为本产品开发证书，已忽略且未删除任何证书。"
        }
    }
    if ($appBackupMoved -and $appBackupPath -and (Test-Path -LiteralPath $appBackupPath)) {
        try { Remove-Item -LiteralPath $appBackupPath -Recurse -Force -ErrorAction Stop; $appBackupMoved = $false; Write-Step "已清理旧 app 回滚备份：$appBackupPath" }
        catch { Write-Warning "升级安装已完成，但旧 app 回滚备份未能删除：$appBackupPath（$($_.Exception.Message)）。请手工清理或运行卸载器（会识别 app.old-*）。" }
    }
    if ($hostBackupMoved -and $hostBackupPath -and (Test-Path -LiteralPath $hostBackupPath)) {
        try { Remove-Item -LiteralPath $hostBackupPath -Recurse -Force -ErrorAction Stop; $hostBackupMoved = $false; Write-Step "已清理旧宿主回滚备份：$hostBackupPath" }
        catch { Write-Warning "升级安装已完成，但旧宿主回滚备份未能删除：$hostBackupPath（$($_.Exception.Message)）。请手工清理或运行卸载器（会识别 host.old-*）。" }
    }

    Write-Host ''
    Write-Host 'BCU Agent 开发测试版安装完成。' -ForegroundColor Green
    Write-Host "  主程序：$targetExe"
    Write-Host "  开始菜单：BCU Agent 开发版"
    Write-Host "  受保护宿主：$(Join-Path $HostRoot 'bcu-agent-host.exe')（自签测试证书：$($script:Thumbprint)）"
    Write-Host "  受保护卸载脚本：$UninstallScriptInstalled（Windows 应用列表卸载项通过 -Verb RunAs 自提权调用它）"
    Write-Host '  警告：本机已信任 BCU Agent 开发测试根证书；仅用于一次性 VM/授权测试机，不得在生产机静默安装。'
    Write-Host '  本脚本未启动 BCU，也未卸载或更改任何现有软件。请从开始菜单启动；真实受保护动作仍会请求 UAC 与宿主确认。'
} catch {
    $err = $_
    Write-Host ''
    Write-Host ("安装失败：" + $err.Exception.Message) -ForegroundColor Red
    if (-not $completed) {
        Write-Host '正在尽力回滚本次安装产生的证书、快捷方式、卸载项、受保护卸载脚本、app/host 与 marker。' -ForegroundColor Yellow
        if ($registryWritten) {
            try {
                Restore-UninstallRegistrySnapshot $oldRegistrySnapshot
                if ($oldRegistrySnapshot -and $oldRegistrySnapshot.Existed) { Write-Warning '已恢复旧版卸载注册项。' }
            } catch { Write-Warning "回滚卸载注册项失败：$($_.Exception.Message)" }
        }
        if ($shortcutCreated -and (Test-Path -LiteralPath $StartMenuShortcut -PathType Leaf)) { try { Remove-Item -LiteralPath $StartMenuShortcut -Force -ErrorAction Stop } catch { Write-Warning "移除本次新建开始菜单快捷方式失败：$($_.Exception.Message)" } }
        if ($desktopCreated -and $DesktopShortcutPath -and (Test-Path -LiteralPath $DesktopShortcutPath -PathType Leaf)) { try { Remove-Item -LiteralPath $DesktopShortcutPath -Force -ErrorAction Stop } catch { Write-Warning "移除本次新建桌面快捷方式失败：$($_.Exception.Message)" } }

        $residualCertFails = @()
        $residualCertThumb = $null
        if ($createdCert -and $createdCertThumb) {
            $residualCertThumb = $createdCertThumb
            try { $residualCertFails = @(Remove-CertificateStoresStrict $createdCertThumb $false $DevSubject) }
            catch { $residualCertFails = @("回滚新建证书时出现异常：$($_.Exception.Message)") }
        } elseif ($addedTrustStores.Count -gt 0) {
            $residualCertThumb = $script:Thumbprint
            foreach ($store in $addedTrustStores) {
                $certPath = 'Cert:\LocalMachine\' + $store + '\' + $script:Thumbprint
                if (Test-Path -LiteralPath $certPath) {
                    try { Remove-Item -LiteralPath $certPath -Force -ErrorAction Stop }
                    catch { $residualCertFails += "$store 回滚删除失败：$($_.Exception.Message)" }
                }
                if (Test-Path -LiteralPath $certPath) { $residualCertFails += "$store 回滚后证书仍存在" }
            }
        }

        if ($hostExisted) {
            if ($hostBackupMoved -and $hostBackupPath -and (Test-Path -LiteralPath $hostBackupPath)) {
                if (Test-Path -LiteralPath $HostRoot) { try { Remove-Item -LiteralPath $HostRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚新宿主目录失败：$($_.Exception.Message)" } }
                if (-not (Test-Path -LiteralPath $HostRoot)) {
                    try { Move-Item -LiteralPath $hostBackupPath -Destination $HostRoot -Force -ErrorAction Stop; $hostBackupMoved = $false; Write-Warning "已恢复旧宿主目录：$HostRoot" }
                    catch { Write-Warning "恢复旧宿主目录失败，旧版本保留在：$hostBackupPath（$($_.Exception.Message)）" }
                }
            }
        } elseif (Test-Path -LiteralPath $HostRoot) {
            try { Remove-Item -LiteralPath $HostRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚宿主目录失败：$($_.Exception.Message)" }
        }

        if ($protectedUninstallerExisted -and $null -ne $previousProtectedUninstallerBytes) {
            if (Test-Path -LiteralPath $HostParent -PathType Container) {
                try { [IO.File]::WriteAllBytes($UninstallScriptInstalled, $previousProtectedUninstallerBytes); Write-Warning "已恢复旧的受保护卸载脚本：$UninstallScriptInstalled" }
                catch { Write-Warning "恢复旧受保护卸载脚本失败：$($_.Exception.Message)" }
            }
        } elseif (Test-Path -LiteralPath $UninstallScriptInstalled -PathType Leaf) {
            try { Remove-Item -LiteralPath $UninstallScriptInstalled -Force -ErrorAction Stop; Write-Step "已回滚新复制的受保护卸载脚本：$UninstallScriptInstalled" }
            catch { Write-Warning "回滚受保护卸载脚本失败：$($_.Exception.Message)" }
        }

        if ($appBackupMoved -and $appBackupPath -and (Test-Path -LiteralPath $appBackupPath)) {
            if (Test-Path -LiteralPath $AppRoot) { try { Remove-Item -LiteralPath $AppRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚新 app 目录失败：$($_.Exception.Message)" } }
            if (-not (Test-Path -LiteralPath $AppRoot)) {
                try { Move-Item -LiteralPath $appBackupPath -Destination $AppRoot -Force -ErrorAction Stop; $appBackupMoved = $false; Write-Warning "已恢复旧应用目录：$AppRoot" }
                catch { Write-Warning "恢复旧应用目录失败，旧版本保留在：$appBackupPath（$($_.Exception.Message)）" }
            }
        } elseif (-not $appExisted -and (Test-Path -LiteralPath $AppRoot)) {
            try { Remove-Item -LiteralPath $AppRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚应用目录失败：$($_.Exception.Message)" }
        }
        if (-not $installRootExisted -and (Test-Path -LiteralPath $InstallRoot)) {
            try { Remove-Item -LiteralPath $InstallRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚安装根失败：$($_.Exception.Message)" }
        }
        if (-not $hostParentExisted -and (Test-Path -LiteralPath $HostParent)) {
            try { Remove-Item -LiteralPath $HostParent -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚宿主父目录失败：$($_.Exception.Message)" }
        }

        # Marker rollback: restore old bytes atomically if a validated old marker existed, otherwise remove any new/partial marker.
        try {
            if ($oldMarkerExisted -and $null -ne $oldMarkerBytes) {
                Write-AtomicBytesFile $MarkerPath $oldMarkerBytes
                if ($dataExisted) { Write-Warning "已恢复旧 marker 内容：$MarkerPath" }
            } elseif (Test-Path -LiteralPath $MarkerPath -PathType Leaf) {
                Remove-Item -LiteralPath $MarkerPath -Force -ErrorAction Stop
                Write-Step '已移除本次失败安装写入的新 marker。'
            }
        } catch { Write-Warning "回滚 marker 失败：$($_.Exception.Message)。旧 marker 位置：$MarkerPath" }
        if (-not $dataExisted -and (Test-Path -LiteralPath $DataRoot)) {
            try { Remove-Item -LiteralPath $DataRoot -Recurse -Force -ErrorAction Stop } catch { Write-Warning "回滚数据目录失败：$($_.Exception.Message)" }
        }

        if ($residualCertFails.Count -gt 0 -and $residualCertThumb) { Write-ResidualCertificateWarning $residualCertThumb $residualCertFails }
    }
    exit 1
} finally {
    if ($tempCer -and (Test-Path -LiteralPath $tempCer)) { Remove-Item -LiteralPath $tempCer -Force -ErrorAction SilentlyContinue }
}
exit 0
