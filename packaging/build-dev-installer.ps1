<#
    Build the self-signed development integrated installer bundle for BCU Agent.
    Writes only under artifacts\installer (plus normal build outputs when -SkipBuild is not set).
    It never signs binaries, imports certificates, writes Program Files/ProgramData, creates
    shortcuts, or starts BCU. Running the produced install.ps1 is a separate VM/authorised-machine step.
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild
)
$ErrorActionPreference = 'Stop'

$RepoRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$BinRoot = Join-Path $RepoRoot 'bin\Release\AnyCPU'
$HostPublish = Join-Path $RepoRoot 'artifacts\dev-installer\host-publish'
$OutputRoot = Join-Path $RepoRoot 'artifacts\installer'
$BundleDir = Join-Path $OutputRoot 'BCU-Agent-Dev'
$ZipPath = Join-Path $OutputRoot 'BCU-Agent-Dev.zip'
$AppProject = Join-Path $RepoRoot 'source\BulkCrapUninstaller\BulkCrapUninstaller.csproj'
$HostProject = Join-Path $RepoRoot 'source\BCU-agent.Host\BCU-agent.Host.csproj'
$UniGetUiDir = Join-Path $BinRoot 'unigetui'

function Write-Step([string]$Message) { Write-Host ("[build-dev-installer] " + $Message) -ForegroundColor Cyan }
function Fail([string]$Message) { throw $Message }

function Invoke-Native([string]$FilePath, [string[]]$Arguments, [string]$Label) {
    Write-Step "$Label：$FilePath $($Arguments -join ' ')"
    & $FilePath @Arguments | Out-Host
    if ($LASTEXITCODE -ne 0) { Fail "$Label 失败（exit $LASTEXITCODE）。请先修复构建错误；不会生成不完整的安装包。" }
}

function Find-MSBuild {
    $vswhere = $null
    if ($env:ProgramFiles) {
        $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
        if ($programFilesX86) { $vswhere = Join-Path $programFilesX86 'Microsoft Visual Studio\Installer\vswhere.exe' }
    }
    if ($vswhere -and (Test-Path -LiteralPath $vswhere -PathType Leaf)) {
        $candidate = @(& $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' 2>$null) | Select-Object -First 1
        if ($candidate -and (Test-Path -LiteralPath $candidate -PathType Leaf)) { return $candidate }
    }
    $roots = @()
    if ($env:ProgramFiles) { $roots += (Join-Path $env:ProgramFiles 'Microsoft Visual Studio') }
    $programFilesX86 = [Environment]::GetEnvironmentVariable('ProgramFiles(x86)')
    if ($programFilesX86) { $roots += (Join-Path $programFilesX86 'Microsoft Visual Studio') }
    $found = @()
    foreach ($root in $roots) {
        if (Test-Path -LiteralPath $root -PathType Container) {
            $found += Get-ChildItem -LiteralPath $root -Filter MSBuild.exe -Recurse -File -ErrorAction SilentlyContinue |
                Where-Object { $_.FullName -like '*\MSBuild\Current\Bin\MSBuild.exe' -or $_.FullName -like '*\MSBuild\*\Bin\MSBuild.exe' } |
                Select-Object -ExpandProperty FullName
        }
    }
    $msbuild = $found | Sort-Object -Descending | Select-Object -First 1
    if (-not $msbuild) { Fail '未找到完整 Visual Studio MSBuild.exe。不能改用普通 dotnet build（UninstallTools 含有 COM 引用）；请安装 Visual Studio Build Tools 或使用 -SkipBuild。' }
    return $msbuild
}

function Build-Inputs {
    $msbuild = Find-MSBuild
    $dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue)
    if (-not $dotnet) { $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue) }
    if (-not $dotnet) { Fail '未找到 dotnet CLI，无法还原/发布宿主。' }
    if (-not (Test-Path -LiteralPath $AppProject -PathType Leaf)) { Fail "缺少应用项目：$AppProject" }
    if (-not (Test-Path -LiteralPath $HostProject -PathType Leaf)) { Fail "缺少宿主项目：$HostProject" }

    Write-Step '使用完整 Visual Studio MSBuild 构建原版 BCUninstaller（Release / AnyCPU）'
    Invoke-Native $dotnet.Source @('restore', $AppProject) '还原应用项目'
    Invoke-Native $msbuild @($AppProject, '/t:Build', '/p:Configuration=Release', '/p:Platform=AnyCPU', '/v:minimal', '/nologo') '构建应用项目'
    if (-not (Test-Path -LiteralPath (Join-Path $BinRoot 'BCUninstaller.exe') -PathType Leaf)) { Fail '应用构建完成但未生成 BCUninstaller.exe。' }

    Write-Step '生成自包含 x64 宿主发布（必须使用完整 VS MSBuild /t:Publish）'
    Invoke-Native $dotnet.Source @('restore', $HostProject, '-r', 'win-x64', '-p:SelfContained=true', '-p:Platform=x64') '还原宿主 x64 自包含运行时'
    if (Test-Path -LiteralPath $HostPublish) { Remove-Item -LiteralPath $HostPublish -Recurse -Force }
    New-Item -Path $HostPublish -ItemType Directory -Force | Out-Null
    $publishDir = $HostPublish.TrimEnd('\') + '\'
    Invoke-Native $msbuild @($HostProject, '/t:Publish', '/p:Configuration=Release', '/p:Platform=x64', '/p:RuntimeIdentifier=win-x64', '/p:SelfContained=true', "/p:PublishDir=$publishDir", '/v:minimal', '/nologo') '发布宿主 x64 自包含文件'
}

# -------------------- Optional source build --------------------
if ($SkipBuild) {
    Write-Step '已指定 -SkipBuild：读取现有 bin\Release\AnyCPU 与 artifacts\dev-installer\host-publish 输出。'
} else {
    Build-Inputs
}

# Always rebuild the bundled UniGetUI backend from the pinned official archive before packaging.
# Real headless runs write local caches, settings and session logs under bin\...\unigetui\Settings;
# those must never be copied into an installer bundle.
$fetchUniGetUi = Join-Path $PSScriptRoot 'fetch-unigetui.ps1'
if (-not (Test-Path -LiteralPath $fetchUniGetUi -PathType Leaf)) { Fail '缺少 packaging\fetch-unigetui.ps1，无法重建干净的 UniGetUI 便携后端。' }
Write-Step '从固定官方归档重建干净的 UniGetUI 便携后端（排除本机运行缓存/会话日志）'
Invoke-Native 'powershell.exe' @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $fetchUniGetUi) '重建干净的 UniGetUI 便携包'
$unigetUiFiles = @(Get-ChildItem -LiteralPath $UniGetUiDir -Recurse -File -Force)
if ((Test-Path -LiteralPath (Join-Path $UniGetUiDir 'Settings')) -or $unigetUiFiles.Count -ne 87) {
    Fail "UniGetUI 便携后端不是干净的固定官方归档（文件数=$($unigetUiFiles.Count)，期望 87；Settings=$(Test-Path -LiteralPath (Join-Path $UniGetUiDir 'Settings'))）。拒绝打包本机运行状态。"
}

# -------------------- Validate existing build outputs --------------------
if (-not (Test-Path -LiteralPath $BinRoot -PathType Container)) { Fail "缺少应用构建输出：$BinRoot。先构建原版应用，或去掉 -SkipBuild。" }
if (-not (Test-Path -LiteralPath $HostPublish -PathType Container)) { Fail "缺少宿主自包含发布：$HostPublish。先运行完整 VS MSBuild 发布，或去掉 -SkipBuild。" }
if (-not (Test-Path -LiteralPath (Join-Path $HostPublish 'bcu-agent-host.exe') -PathType Leaf)) { Fail '宿主发布目录缺少根下的 bcu-agent-host.exe。' }
foreach ($hostRequired in @('bcu-agent-host.exe', 'bcu-agent-host.dll', 'bcu-agent-host.deps.json', 'bcu-agent-host.runtimeconfig.json', 'coreclr.dll', 'hostfxr.dll', 'System.Private.CoreLib.dll')) {
    if (-not (Test-Path -LiteralPath (Join-Path $HostPublish $hostRequired) -PathType Leaf)) { Fail "宿主自包含发布不完整：缺少 $hostRequired" }
}
if (-not (Test-Path -LiteralPath (Join-Path $UniGetUiDir 'uniget.exe') -PathType Leaf) -or -not (Test-Path -LiteralPath (Join-Path $UniGetUiDir 'UniGetUI.exe') -PathType Leaf)) {
    Fail '缺少 bin\Release\AnyCPU\unigetui 便携后端。请先运行 packaging\fetch-unigetui.ps1 或去掉 -SkipBuild。'
}

# Explicit allowlist for BCUninstaller: no testhost, MSTest, Microsoft.Test*, bcu-agent exe/dll,
# BCUninstaller.settings/log, CertCache.xml/InfoCache.xml or coverage mappings.
$appFiles = @(
    'BCUninstaller.exe',
    'BCUninstaller.dll',
    'BCUninstaller.deps.json',
    'BCUninstaller.runtimeconfig.json',
    'BCU-agent.Shared.dll',
    'BCU-agent.Shared.deps.json',
    'Octokit.dll',
    'KlocTools.dll',
    'KlocTools.deps.json',
    'NBug.dll',
    'NBug.deps.json',
    'NetSettingBinder.dll',
    'NetSettingBinder.deps.json',
    'ObjectListView.dll',
    'ObjectListView.deps.json',
    'PortableSettingsProvider.dll',
    'PortableSettingsProvider.deps.json',
    'SimpleTreeMap.dll',
    'SimpleTreeMap.deps.json',
    'UninstallTools.dll',
    'UninstallTools.deps.json',
    'Interop.Scripting.dll',
    'Microsoft.Win32.TaskScheduler.dll',
    'Microsoft.Windows.SDK.NET.dll',
    'WinRT.Runtime.dll',
    'System.Diagnostics.EventLog.dll',
    'System.Management.dll',
    'BCU_manual.html',
    'CleanLogs.bat',
    'es.exe',
    'Licence.txt',
    'NBug_LICENSE.md',
    'NOTICE',
    'PrivacyPolicy.txt'
)
foreach ($file in $appFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $BinRoot $file) -PathType Leaf)) { Fail "应用构建输出缺少必需文件：$file" }
}

# Preserve upstream content/resources and localization satellites; only whitelist directories.
$appContentDirs = @('Resources', 'runtimes', 'ar', 'cs', 'de', 'el', 'es', 'fi-FI', 'fr', 'hr', 'hu', 'it', 'ja', 'ko', 'ko-KR', 'nl', 'pl', 'pt', 'pt-BR', 'ru', 'sl', 'sv', 'tr', 'uk', 'vi', 'zh-CN', 'zh-Hans', 'zh-Hant')
foreach ($dir in $appContentDirs) {
    if (-not (Test-Path -LiteralPath (Join-Path $BinRoot $dir) -PathType Container)) { Fail "应用构建输出缺少内容目录：$dir" }
}
foreach ($requiredUniGetUi in @('UniGetUI.exe', 'uniget.exe', 'LICENSE', 'THIRD-PARTY-NOTICES.txt')) {
    if (-not (Test-Path -LiteralPath (Join-Path $UniGetUiDir $requiredUniGetUi) -PathType Leaf)) { Fail "UniGetUI 便携后端缺少 $requiredUniGetUi（请重新运行 fetch-unigetui.ps1）。" }
}
foreach ($script in @('dev-install.ps1', 'dev-uninstall.ps1')) {
    if (-not (Test-Path -LiteralPath (Join-Path $PSScriptRoot $script) -PathType Leaf)) { Fail "缺少安装/卸载脚本：packaging\$script" }
}
$docPath = Join-Path $PSScriptRoot 'DEV_INSTALLER.md'
if (-not (Test-Path -LiteralPath $docPath -PathType Leaf)) { Fail '缺少 packaging\DEV_INSTALLER.md。' }

# -------------------- Assemble bundle directory --------------------
Write-Step "组装开发安装包目录：$BundleDir"
if (Test-Path -LiteralPath $OutputRoot) {
    if (Test-Path -LiteralPath $BundleDir) { Remove-Item -LiteralPath $BundleDir -Recurse -Force }
    if (Test-Path -LiteralPath $ZipPath) { Remove-Item -LiteralPath $ZipPath -Force }
} else {
    New-Item -Path $OutputRoot -ItemType Directory -Force | Out-Null
}
New-Item -Path (Join-Path $BundleDir 'payload\app') -ItemType Directory -Force | Out-Null
New-Item -Path (Join-Path $BundleDir 'payload\host') -ItemType Directory -Force | Out-Null

Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'dev-install.ps1') -Destination (Join-Path $BundleDir 'install.ps1') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'dev-uninstall.ps1') -Destination (Join-Path $BundleDir 'uninstall.ps1') -Force
Copy-Item -LiteralPath $docPath -Destination (Join-Path $BundleDir 'README.txt') -Force

Write-Step '复制原版 BCU 运行文件、上游资源/本地化目录与官方 UniGetUI 便携后端'
$appPayloadDir = Join-Path $BundleDir 'payload\app'
foreach ($file in $appFiles) {
    Copy-Item -LiteralPath (Join-Path $BinRoot $file) -Destination (Join-Path $appPayloadDir $file) -Force
}
foreach ($dir in $appContentDirs) {
    Copy-Item -LiteralPath (Join-Path $BinRoot $dir) -Destination (Join-Path $appPayloadDir $dir) -Recurse -Force
}
Copy-Item -LiteralPath $UniGetUiDir -Destination (Join-Path $appPayloadDir 'unigetui') -Recurse -Force

Write-Step '复制自包含 x64 宿主发布的全部文件'
$hostPayloadDir = Join-Path $BundleDir 'payload\host'
Copy-Item -Path (Join-Path $HostPublish '*') -Destination $hostPayloadDir -Recurse -Force
# Only add top-level items the wildcard skipped (for example hidden files). Never copy a directory
# whose destination already exists: PowerShell would nest it as dest\<name>\<name>.
Get-ChildItem -LiteralPath $HostPublish -Force | ForEach-Object {
    $dest = Join-Path $hostPayloadDir $_.Name
    if ($_.PSIsContainer) {
        if (-not (Test-Path -LiteralPath $dest)) { Copy-Item -LiteralPath $_.FullName -Destination $dest -Recurse -Force }
    } elseif (-not (Test-Path -LiteralPath $dest -PathType Leaf)) {
        Copy-Item -LiteralPath $_.FullName -Destination $dest -Force
    }
}
$hostSourceRelative = @(Get-ChildItem -LiteralPath $HostPublish -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($HostPublish.TrimEnd('\').Length + 1) } | Sort-Object)
$hostDestRelative = @(Get-ChildItem -LiteralPath $hostPayloadDir -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($hostPayloadDir.TrimEnd('\').Length + 1) } | Sort-Object)
if ($hostSourceRelative.Count -ne $hostDestRelative.Count) {
    Fail "payload\host 文件数与 host-publish 不一致：source=$($hostSourceRelative.Count) bundle=$($hostDestRelative.Count)。拒绝生成含重复或缺失文件的包。"
}
$hostDiff = @(Compare-Object -ReferenceObject $hostSourceRelative -DifferenceObject $hostDestRelative)
if ($hostDiff.Count -gt 0) {
    Fail ("payload\host 相对路径与 host-publish 不一致：" + (($hostDiff | Select-Object -First 5 | ForEach-Object { $_.InputObject }) -join ', '))
}
$hostNestedDirs = @(Get-ChildItem -LiteralPath $hostPayloadDir -Recurse -Directory -Force | Where-Object {
    $parent = Split-Path -Parent $_.FullName
    if (-not $parent -or $parent.Length -le $hostPayloadDir.Length) { return $false }
    return ($_.Name -eq (Split-Path -Leaf $parent))
})
if ($hostNestedDirs.Count -gt 0) { Fail ("payload\host 检测到嵌套目录：" + (($hostNestedDirs | Select-Object -First 5 | ForEach-Object { $_.FullName.Substring($hostPayloadDir.Length + 1) }) -join ', ')) }

# -------------------- Bundle verification and manifest --------------------
$requiredBundleFiles = @(
    'install.ps1', 'uninstall.ps1', 'README.txt',
    'payload\app\BCUninstaller.exe', 'payload\app\BCUninstaller.dll',
    'payload\app\BCUninstaller.deps.json', 'payload\app\BCUninstaller.runtimeconfig.json',
    'payload\app\Octokit.dll', 'payload\app\UninstallTools.dll', 'payload\app\BCU-agent.Shared.dll',
    'payload\app\Microsoft.Windows.SDK.NET.dll', 'payload\app\WinRT.Runtime.dll',
    'payload\app\Resources', 'payload\app\runtimes\win\lib\net8.0\System.Diagnostics.EventLog.dll',
    'payload\app\unigetui\UniGetUI.exe', 'payload\app\unigetui\uniget.exe',
    'payload\app\unigetui\LICENSE', 'payload\app\unigetui\THIRD-PARTY-NOTICES.txt',
    'payload\host\bcu-agent-host.exe', 'payload\host\bcu-agent-host.runtimeconfig.json'
)
foreach ($required in $requiredBundleFiles) {
    if (-not (Test-Path -LiteralPath (Join-Path $BundleDir $required))) { Fail "生成的安装包不完整：缺少 $required" }
}
$forbiddenPatterns = @('testhost*', 'MSTest*', 'Microsoft.Test*', 'Microsoft.VisualStudio*', 'bcu-agent.exe', 'bcu-agent.dll', 'bcu-agent-host.exe', 'bcu-agent-gui.exe', 'BCU-agent.Tests*', '*.pdb', '.msCoverageSourceRootsMapping_*')
$excludedFiles = @()
foreach ($pattern in $forbiddenPatterns) {
    $excludedFiles += Get-ChildItem -LiteralPath $appPayloadDir -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue
}
$excludedFiles = @($excludedFiles | Where-Object { $_.FullName.StartsWith($appPayloadDir.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase) } | Sort-Object -Property FullName -Unique)
# Satellite resource directories also contain test-framework resources; remove those copies.
foreach ($excluded in $excludedFiles) {
    Remove-Item -LiteralPath $excluded.FullName -Force
}
if ($excludedFiles.Count -gt 0) { Write-Step "已从 app payload 排除测试/运行时残留文件 $($excludedFiles.Count) 个（如 MSTest 卫星资源、testhost）。" }
$forbiddenInApp = @()
foreach ($pattern in $forbiddenPatterns) {
    $forbiddenInApp += Get-ChildItem -LiteralPath $appPayloadDir -Recurse -File -Filter $pattern -ErrorAction SilentlyContinue
}
# The host exe is expected only under payload\host, never inside the app payload.
$forbiddenInApp = @($forbiddenInApp | Where-Object { $_.FullName.StartsWith($appPayloadDir.TrimEnd('\') + '\', [System.StringComparison]::OrdinalIgnoreCase) } | Sort-Object -Property FullName -Unique)
if ($forbiddenInApp.Count -gt 0) { Fail ("应用 payload 混入禁止的测试/开发宿主文件：" + (($forbiddenInApp | ForEach-Object { $_.Name }) -join ', ')) }
foreach ($forbiddenName in @('BCUninstaller.settings', 'BCUninstaller.log', 'CertCache.xml', 'InfoCache.xml')) {
    if (Test-Path -LiteralPath (Join-Path $appPayloadDir $forbiddenName)) { Fail "应用 payload 混入运行时状态文件：$forbiddenName" }
}
$appNestedDirs = @(Get-ChildItem -LiteralPath $appPayloadDir -Recurse -Directory -Force | Where-Object {
    $parent = Split-Path -Parent $_.FullName
    if (-not $parent -or $parent.Length -le $appPayloadDir.Length) { return $false }
    return ($_.Name -eq (Split-Path -Leaf $parent))
})
if ($appNestedDirs.Count -gt 0) { Fail ("应用 payload 检测到嵌套目录：" + (($appNestedDirs | Select-Object -First 5 | ForEach-Object { $_.FullName.Substring($appPayloadDir.Length + 1) }) -join ', ')) }

Write-Step '计算 payload SHA256 清单（bundle-manifest.tsv）'
$payloadRoot = Join-Path $BundleDir 'payload'
$manifestLines = New-Object System.Collections.Generic.List[string]
foreach ($file in @(Get-ChildItem -LiteralPath $payloadRoot -Recurse -File | Sort-Object FullName)) {
    $relative = $file.FullName.Substring($BundleDir.Length + 1).Replace('\', '/')
    $hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $manifestLines.Add($hash + "`t" + $relative)
}
$manifestOut = Join-Path $BundleDir 'bundle-manifest.tsv'
[IO.File]::WriteAllLines($manifestOut, $manifestLines.ToArray(), (New-Object System.Text.UTF8Encoding($false)))
Write-Step "清单文件数：$($manifestLines.Count)"

Write-Step "压缩为 zip：$ZipPath"
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$bundlePrefixLength = $BundleDir.TrimEnd('\').Length + 1
$zipStream = [IO.File]::Open($ZipPath, [IO.FileMode]::Create, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
try {
    $archiveWriter = New-Object System.IO.Compression.ZipArchive($zipStream, [System.IO.Compression.ZipArchiveMode]::Create, $false, [System.Text.Encoding]::UTF8)
    try {
        foreach ($file in @(Get-ChildItem -LiteralPath $BundleDir -Recurse -File | Sort-Object FullName)) {
            $relative = $file.FullName.Substring($bundlePrefixLength).Replace('\', '/')
            $entry = $archiveWriter.CreateEntry($relative, [System.IO.Compression.CompressionLevel]::Optimal)
            $entry.LastWriteTime = $file.LastWriteTime
            $inStream = [IO.File]::OpenRead($file.FullName)
            try {
                $outStream = $entry.Open()
                try { $inStream.CopyTo($outStream) } finally { $outStream.Dispose() }
            } finally { $inStream.Dispose() }
        }
    } finally { $archiveWriter.Dispose() }
} finally { $zipStream.Dispose() }
if (-not (Test-Path -LiteralPath $ZipPath -PathType Leaf)) { Fail 'zip 文件未生成。' }

# Verify archive readable and required top-level entries exist.
$archive = [System.IO.Compression.ZipFile]::OpenRead($ZipPath)
try {
    $entryNames = @($archive.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
    if (@($archive.Entries | Where-Object { $_.FullName.Contains('\') }).Count -gt 0) { Fail 'zip 条目路径出现反斜杠，可能影响跨工具解压。' }
    foreach ($needed in @('install.ps1', 'uninstall.ps1', 'README.txt', 'bundle-manifest.tsv', 'payload/app/BCUninstaller.exe', 'payload/app/unigetui/uniget.exe', 'payload/host/bcu-agent-host.exe')) {
        $rawEntry = $archive.GetEntry($needed)
        if (-not $rawEntry) { Fail "zip 中缺少正向路径条目：$needed" }
        if ($entryNames -notcontains $needed) { Fail "zip 条目列表不一致：$needed" }
    }
    $entryCount = $entryNames.Count
} finally { $archive.Dispose() }

$zipHash = (Get-FileHash -LiteralPath $ZipPath -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath ($ZipPath + '.sha256') -Value ($zipHash + '  BCU-Agent-Dev.zip') -Encoding ASCII
$dirStat = Get-ChildItem -LiteralPath $BundleDir -Recurse -File | Measure-Object Length -Sum
$zipLength = (Get-Item -LiteralPath $ZipPath).Length

Write-Host ''
Write-Host '开发安装包生成完成：' -ForegroundColor Green
Write-Host "  目录：$BundleDir"
Write-Host "  ZIP ：$ZipPath"
Write-Host ("  文件：{0}（清单 {1} 项 payload），目录大小 {2:N1} MB，ZIP {3:N1} MB，ZIP 条目 {4}" -f $dirStat.Count, $manifestLines.Count, ($dirStat.Sum / 1MB), ($zipLength / 1MB), $entryCount)
Write-Host "  ZIP SHA256：$zipHash"
Write-Host '提醒：此脚本不执行签名、不导入证书、不写系统目录。请只在一次性 VM/授权测试机以管理员运行解压后的 install.ps1；详见 README.txt / packaging\DEV_INSTALLER.md。'
exit 0
