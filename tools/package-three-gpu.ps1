#requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Version = '1.1.2.0',
    [string]$OutputRoot,
    [string]$ArchiveDirectory,
    [string]$AmdAssets,
    [string]$IntelAssets,
    [string]$AssetDirectory,
    [switch]$FetchIntelHt,
    [switch]$LocalAssets,
    [switch]$RequireModels,
    [switch]$Offline,
    [switch]$KeepBuild
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($FetchIntelHt -and ($Offline -or $IntelAssets)) { throw '-FetchIntelHt conflicts with -Offline or -IntelAssets.' }
if ($LocalAssets -and ($AssetDirectory -or !$AmdAssets -or (!$IntelAssets -and !$FetchIntelHt))) {
    throw 'For a private offline copy, specify -AmdAssets and either -IntelAssets or -FetchIntelHt. Omit -AssetDirectory.'
}
$repo = Split-Path -Parent $PSScriptRoot
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
if ($Version -notmatch '^\d+\.\d+\.\d+\.\d+$') { throw 'Invalid package version' }
if (!$OutputRoot) { $OutputRoot = Join-Path $repo "dist\ThreeGPU-$Version-$stamp" }
$OutputRoot = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutputRoot)
if (Test-Path -LiteralPath $OutputRoot) { throw "Choose a new delivery directory: $OutputRoot" }
$work = Join-Path $repo ("artifacts\three-gpu-" + [guid]::NewGuid().ToString('N'))
if (!$ArchiveDirectory) { $ArchiveDirectory = Join-Path $work 'archives' }
$cache = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ArchiveDirectory)
$oldPath = $env:Path
$oldArtifacts = $env:ArtifactsPath
$oldInclude = $env:INCLUDE
$oldLib = $env:LIB

function Get-Archive([string]$File, [string]$Url, [string]$Hash) {
    $path = Join-Path $cache $File
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) {
        if ($Offline) { throw "Offline archive absent: $path" }
        Write-Host "[archive] $Url"
        $part = "$path.$([guid]::NewGuid().ToString('N')).partial"
        try {
            Invoke-WebRequest -Uri $Url -OutFile $part -MaximumRetryCount 2 -ConnectionTimeoutSeconds 60
            if ((Get-FileHash -LiteralPath $part).Hash -ne $Hash) { throw "SHA256 mismatch: $File" }
            [IO.File]::Move($part, $path)
        } finally { if (Test-Path -LiteralPath $part) { [IO.File]::Delete($part) } }
    }
    if ((Get-FileHash -LiteralPath $path).Hash -ne $Hash) { throw "SHA256 mismatch: $path" }
}

New-Item -ItemType Directory -Path $work | Out-Null
try {
    Write-Host "[build] $work"
    New-Item -ItemType Directory -Path $cache -Force | Out-Null
    $env:ArtifactsPath = "$work\build"
    $env:Path = "$env:SystemRoot\System32;$env:Path"
    if (!(Get-Command cmake.exe -ErrorAction Ignore)) {
        $vs = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
        $env:Path = "$vs\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin;$env:Path"
    }
    Get-Command cmake.exe, dotnet.exe, tar.exe -ErrorAction Stop | Out-Null
    # vcvars64 on some relocated installations finds MSVC but not the Windows SDK.
    $kits = (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows Kits\Installed Roots' -ErrorAction Ignore)?.KitsRoot10
    if ($kits -and (Test-Path "$kits\Include")) {
        $kit = Get-ChildItem "$kits\Include" -Directory | Where-Object { Test-Path "$($_.FullName)\um\Windows.h" } |
            Sort-Object Name -Descending | Select-Object -First 1
        if ($kit) {
            $inc = $kit.FullName
            $lib = "$kits\Lib\$($kit.Name)"
            $env:INCLUDE = "$inc\um;$inc\shared;$inc\ucrt;$inc\winrt;$env:INCLUDE"
            $env:LIB = "$lib\um\x64;$lib\ucrt\x64;$env:LIB"
        }
    }
    Get-Archive 'amd.zip' 'https://codeload.github.com/lmxxf/dlss5-on-amd-9070xt-porting/zip/6035309877105209af43a6c4f3003656bbfd45aa' 'DC718FF65A5F822E156C4A7FEF9A3A79A7073E0D1596D404C4E894814D118556'
    Get-Archive 'intel.zip' 'https://codeload.github.com/Uzbekunknown/dlss-nr-on-intel/zip/v0.0.8.1' '8592BA666814B901879EE666AC0DCAA6EBE6F486DD340BF2813F4D2BDF637052'
    Get-Archive 'win.zip' 'https://github.com/Uzbekunknown/dlss-nr-on-intel/releases/download/v0.0.8.1/dlss-nr-windows-0.0.8.1-x64.zip' '281350C107BA5F8EB47216A81C911DF6D1C6E109195568640C17ACDC18E45844'
    Get-Archive 'ffmpeg.zip' 'https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-12-14-12-45/ffmpeg-N-129980-g60a52807d7-win64-gpl-shared.zip' 'c36a5fefc790060f2d9379b1f75ec14cf71af26825d8187bd37fb38660bd9720'
    foreach ($backend in 'amd','intel') {
        & "$PSScriptRoot\build-experimental-nr.ps1" -Backend $backend -OutputRoot "$work\workers" -ArchiveDirectory $cache
    }
    if ($LocalAssets) { $AssetDirectory = "$work\LocalAssets"; $RequireModels = $true }
    $params = @{ BinaryDirectory = "$work\workers"; AmdAssets = $AmdAssets; IntelAssets = $IntelAssets; AssetDirectory = $AssetDirectory; RequireModels = $RequireModels; FetchIntelHt = $FetchIntelHt }
    if ($RequireModels -or $AmdAssets -or $IntelAssets -or $FetchIntelHt) {
        & "$PSScriptRoot\import-nr-assets.ps1" @params
    } else {
        Write-Warning 'External AMD and Intel assets were not supplied. Only engines will be included.'
    }
    & "$PSScriptRoot\prepare-ffmpeg.ps1" -ArchivePath "$cache\ffmpeg.zip" -DestinationDirectory "$work\ffmpeg" -CacheDirectory "$work\extract"
    & "$PSScriptRoot\package.ps1" -OutputRoot $work -OutputName payload -FfmpegDirectory "$work\ffmpeg" -NoZip
    $payload = "$work\payload"
    $plugin = "$payload\experimental-nr"
    New-Item -Type Directory $plugin | Out-Null
    foreach ($backend in 'amd','intel') { Copy-Item -LiteralPath "$work\workers\$backend" -Destination $plugin -Recurse }
    $helpers = @("$PSScriptRoot\import-nr-assets.ps1","$PSScriptRoot\convert-intel-nr.py","$repo\docs\experimental-nr.md")
    Copy-Item -LiteralPath $helpers -Destination $plugin
    $lines = foreach ($file in Get-ChildItem -LiteralPath $plugin -Recurse -File | Sort-Object FullName) {
        (Get-FileHash -LiteralPath $file.FullName).Hash.ToLowerInvariant() + '  ' + [IO.Path]::GetRelativePath($payload, $file.FullName).Replace('\','/')
    }
    Add-Content -LiteralPath "$payload\SHA256SUMS.txt" -Value $lines -Encoding utf8
    $delivery = "$work\delivery"
    & "$PSScriptRoot\package-msix.ps1" -SkipStage -PayloadDirectory $payload -StageDirectory "$work\msix" -OutputRoot $delivery -Version $Version -LocalSelfSign
    $msix = "$delivery\Dlss5VideoEnc_$($Version)_x64.msix"
    & "$PSScriptRoot\verify-three-gpu.ps1" -Package $msix
    Copy-Item -LiteralPath ($helpers + "$PSScriptRoot\verify-three-gpu.ps1") -Destination $delivery
    if ($LocalAssets) {
        Copy-Item -LiteralPath "$PSScriptRoot\prepare-three-gpu.ps1","$PSScriptRoot\nr-original.sha256" -Destination $delivery
        & "$delivery\prepare-three-gpu.ps1" -Source $AssetDirectory -VerifyOnly
    }
    @(
        'Local self-signed MSIX. Do not redistribute. No certificate has been installed.'
        'NVIDIA NR uses the local runtime. The two optional B weight deltas are for non-commercial use only.'
        'AMD and Intel workers are signed into the package. Their external models and AMD HIP modules are NOT included.'
        'Read experimental-nr.md to verify this package, import authorized assets and test your adapter.'
        '本机自用签名包，未安装证书。NVIDIA 使用本地运行库，两组附加 B 权重仅限非商用。'
        '包内含 AMD 和 Intel 工作进程，模型与 AMD HIP 内核需另行导入。安装与验证见 experimental-nr.md。'
    ) | Set-Content -LiteralPath "$delivery\README.txt" -Encoding utf8BOM
    if ($LocalAssets) {
        @(
            '仅供本机自用，禁止转发 LocalAssets。离线预置命令如下。'
            'Private local copy only. Do not redistribute. To verify and prepare before installation, run'
            'pwsh -File .\prepare-three-gpu.ps1'
            'After verifying and trusting the CER manually, add -Install to register the MSIX.'
        ) | Add-Content -LiteralPath "$delivery\README.txt" -Encoding utf8BOM
    }
    Get-ChildItem -LiteralPath $delivery -File | Sort-Object Name | ForEach-Object {
        (Get-FileHash $_.FullName).Hash + '  ' + $_.Name
    } | Set-Content -LiteralPath "$work\delivery.sha256" -Encoding ascii
    Copy-Item "$work\delivery.sha256" "$delivery\SHA256SUMS.txt"
    New-Item -ItemType Directory -Path $OutputRoot | Out-Null
    Get-ChildItem -LiteralPath $delivery -File | Copy-Item -Destination $OutputRoot
    if ($LocalAssets) { Copy-Item -LiteralPath $AssetDirectory -Destination $OutputRoot -Recurse }
    Write-Host "[done] $OutputRoot"
    Write-Warning 'Local use only. AMD and Intel models remain external. No certificate was trusted or installed.'
} finally {
    $env:Path = $oldPath
    $env:ArtifactsPath = $oldArtifacts
    $env:INCLUDE = $oldInclude
    $env:LIB = $oldLib
    if (!$KeepBuild -and (Split-Path $work -Parent) -eq (Join-Path $repo 'artifacts') -and (Split-Path $work -Leaf) -match '^three-gpu-[0-9a-f]{32}$') {
        [IO.Directory]::Delete($work, $true)
    }
}
