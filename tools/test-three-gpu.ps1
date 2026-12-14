#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [switch]$Nvidia,
    [switch]$LocalAssets,
    [ValidateSet('amd','intel')][string[]]$TestDevice = @()
)
if ($TestDevice -and !$LocalAssets) { throw '-TestDevice requires -LocalAssets.' }
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$work = Join-Path $repo ('artifacts\test-three-gpu-' + [guid]::NewGuid().ToString('N'))
$packagePath = (Resolve-Path -LiteralPath $Package).Path
& "$PSScriptRoot\verify-three-gpu.ps1" -Package $packagePath
$old = @{}
foreach ($key in 'DLSS5_DATA_DIR','DLSS5_RUNTIME_DIR','DLSS5_EXPERIMENTAL_NR_DIR','TEMP','TMP') {
    $old[$key] = [Environment]::GetEnvironmentVariable($key)
}
function Assert-Rejected([scriptblock]$Command, [string]$Expected) {
    try { & $Command }
    catch {
        if ($_.Exception.Message -notmatch $Expected) { throw }
        Write-Host "[pass] Rejected $Expected"
        return
    }
    throw "Unexpected success: $Expected"
}
New-Item -ItemType Directory -Path $work | Out-Null
try {
    [IO.Compression.ZipFile]::ExtractToDirectory($packagePath, "$work\unpacked")
    $app = "$work\unpacked\Dlss5Demo.App"
    $binary = "$app\experimental-nr"
    $env:TEMP = $env:TMP = $work
    $env:DLSS5_DATA_DIR = "$work\data"
    $env:DLSS5_RUNTIME_DIR = "$app\runtime"
    $env:DLSS5_EXPERIMENTAL_NR_DIR = "$work\external"
    $params = @{BinaryDirectory = $binary; AssetDirectory = "$work\external"}
    $importer = "$binary\import-nr-assets.ps1"
    Assert-Rejected { & $importer @params -RequireModels } 'No external amd'
    Set-Content -LiteralPath "$work\invalid.zip" -Value 'Not an archive'
    Assert-Rejected { & $importer @params -AmdAssets "$work\invalid.zip" } 'matching lmxxf'
    Assert-Rejected { & $importer @params -IntelAssets "$work\invalid.zip" } 'Intel logical network A validation failed'
    if (Get-ChildItem "$work\external" -Force) { throw 'Rejected imports left files' }
    & "$app\ffmpeg.exe" -v error -f lavfi -i 'testsrc2=s=640x360:r=30:d=1' -f lavfi -i 'sine=d=1:r=48000' -c:v libx264 -c:a aac -shortest "$work\source.mp4"
    if ($LASTEXITCODE) { throw 'Could not generate test media' }
    $modes = @('cpu','amd','intel')
    if ($Nvidia) { $modes += 'nvidia','preset-a','preset-b' }
    if ($LocalAssets) { $modes += 'ready-amd','ready-intel' }
    foreach ($mode in $modes) {
        if ($mode -eq 'ready-amd') {
            $prepare = Join-Path (Split-Path $packagePath -Parent) 'prepare-three-gpu.ps1'
            & $prepare -AssetDirectory "$work\external"
            & $prepare -AssetDirectory "$work\external"
            & $importer @params -RequireModels
        }
        $options = @('--autorun','source.mp4',"$mode.mp4",'--frames','6')
        if ($mode -eq 'cpu') { $options += '--cpu','1' }
        elseif ($mode -eq 'nvidia') { $options += '--nr','1','--nr-backend','nvidia','--interpolate','1','--interpolation-multiplier','2' }
        elseif ($mode.StartsWith('preset-')) { $options += '--nr','1','--nr-backend','nvidia','--nr-preset',$mode.Substring(7) }
        elseif ($mode.StartsWith('ready-')) { $options += '--nr-backend',$mode.Substring(6) }
        else { $options += '--nr-backend',$mode }
        $result = Start-Process "$app\Dlss5VideoEnc.exe" -WorkingDirectory $work -ArgumentList $options -Wait -PassThru -WindowStyle Hidden -RedirectStandardError "$work\$mode.err"
        $file = "$work\$mode.mp4"
        if ($mode -in 'amd','intel') {
            $required = if ($mode -eq 'amd') { 'HIP/SHA256SUMS' } else { 'dlssnr-logical.safetensors' }
            if (!$result.ExitCode -or (Test-Path $file) -or !(Select-String -LiteralPath "$work\$mode.err" -SimpleMatch $required)) {
                throw "Unexpected $mode missing-model behavior"
            }
            Write-Host "[pass] $mode missing assets rejected, no fallback"
            continue
        }
        if ($mode.StartsWith('ready-') -and $result.ExitCode -and $mode.Substring(6) -notin $TestDevice) {
            $detail = Get-Content -Raw -LiteralPath "$work\$mode.err"
            if ((Test-Path $file) -or $detail -notmatch 'RDNA4|XMX|Vulkan|no suitable|no compatible|No Intel|no physical|cooperative matrix') {
                throw "Unexpected $mode failure: $detail"
            }
            Write-Host "[skip] $mode hardware not available. No output or fallback. $detail"
            continue
        }
        if ($result.ExitCode) { throw "Failed $mode transcoding: $(Get-Content -Raw -LiteralPath "$work\$mode.err")" }
        $streams = (& "$app\ffprobe.exe" -v error -show_entries stream=codec_type,nb_frames,avg_frame_rate -of json $file | ConvertFrom-Json).streams
        $expected = if ($mode -eq 'nvidia') { 12 } else { 6 }
        if ($streams[0].nb_frames -ne $expected -or $streams[1].codec_type -ne 'audio') { throw "Bad $mode output" }
        Write-Host "[pass] $mode $expected frames with audio"
    }
} finally {
    foreach ($key in $old.Keys) { [Environment]::SetEnvironmentVariable($key,$old[$key]) }
    if ((Split-Path $work -Parent) -eq (Join-Path $repo 'artifacts') -and (Split-Path $work -Leaf) -match '^test-three-gpu-[0-9a-f]{32}$') {
        [IO.Directory]::Delete($work,$true)
    }
}
