#requires -Version 7.4
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [switch]$Nvidia,
    [switch]$LocalAssets,
    [ValidateSet('amd','intel')][string[]]$TestDevice = @()
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$work = Join-Path $repo ('artifacts\test-three-gpu-' + [guid]::NewGuid().ToString('N'))
$packagePath = (Resolve-Path -LiteralPath $Package).Path
& "$PSScriptRoot\verify-three-gpu.ps1" -Package $packagePath
$old = @{}
foreach ($key in 'DLSS5_DATA_DIR','DLSS5_RUNTIME_DIR','DLSS5_EXPERIMENTAL_NR_DIR','DLSS5_NR_ASSET_DIR','TEMP','TMP') {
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
    $bundled = "$app\runtime\experimental-nr"
    $env:TEMP = $env:TMP = $work
    $env:DLSS5_DATA_DIR = "$work\data"
    $env:DLSS5_RUNTIME_DIR = "$app\runtime"
    [Environment]::SetEnvironmentVariable('DLSS5_EXPERIMENTAL_NR_DIR', $null)

    # 1. Verify bundled Intel model passes native topology check without any external setup.
    try {
        $env:DLSS5_NR_ASSET_DIR = "$bundled\intel"
        & "$bundled\intel\nr-worker.exe" --check-model
        if ($LASTEXITCODE) { throw "Bundled Intel model check failed ($LASTEXITCODE)" }
        Write-Host '[pass] bundled Intel model --check-model'
    } finally {
        [Environment]::SetEnvironmentVariable('DLSS5_NR_ASSET_DIR', $null)
    }

    # 2. Verify importer still rejects invalid archives in an isolated target directory.
    $importer = "$PSScriptRoot\import-nr-assets.ps1"
    $params = @{ BinaryDirectory = $bundled; AssetDirectory = "$work\import-test" }
    Set-Content -LiteralPath "$work\invalid.zip" -Value 'Not an archive'
    Assert-Rejected { & $importer @params -AmdAssets "$work\invalid.zip" } 'matching lmxxf'
    Assert-Rejected { & $importer @params -IntelAssets "$work\invalid.zip" } 'Intel logical network A validation failed'
    if ((Test-Path "$work\import-test") -and (Get-ChildItem "$work\import-test" -Force)) { throw 'Rejected imports left files' }

    & "$app\ffmpeg.exe" -v error -f lavfi -i 'testsrc2=s=640x360:r=30:d=1' -f lavfi -i 'sine=d=1:r=48000' -c:v libx264 -c:a aac -shortest "$work\source.mp4"
    if ($LASTEXITCODE) { throw 'Could not generate test media' }

    # 3. Out-of-the-box tests with bundled models (no DLSS5_EXPERIMENTAL_NR_DIR, empty DLSS5_DATA_DIR).
    $modes = @('cpu','amd','intel')
    if ($Nvidia) { $modes += 'nvidia','preset-a','preset-b' }
    foreach ($mode in $modes) {
        $options = @('--autorun','source.mp4',"$mode.mp4",'--frames','6')
        if ($mode -eq 'cpu') { $options += '--cpu','1' }
        elseif ($mode -eq 'nvidia') { $options += '--nr','1','--nr-backend','nvidia','--interpolate','1','--interpolation-multiplier','2' }
        elseif ($mode.StartsWith('preset-')) { $options += '--nr','1','--nr-backend','nvidia','--nr-preset',$mode.Substring(7) }
        else { $options += '--nr-backend',$mode }
        $result = Start-Process "$app\Dlss5VideoEnc.exe" -WorkingDirectory $work -ArgumentList $options -Wait -PassThru -WindowStyle Hidden -RedirectStandardError "$work\$mode.err"
        $file = "$work\$mode.mp4"
        if ($mode -in 'amd','intel' -and $result.ExitCode -and $mode -notin $TestDevice) {
            $detail = Get-Content -Raw -LiteralPath "$work\$mode.err"
            if ((Test-Path $file) -or $detail -match 'HIP/SHA256SUMS|dlssnr-logical\.safetensors') {
                throw "Unexpected missing-model error for bundled $mode : $detail"
            }
            if ($detail -notmatch 'RDNA4|XMX|Vulkan|no suitable|no compatible|No Intel|no physical|cooperative matrix|not found|not selected') {
                throw "Unexpected $mode failure: $detail"
            }
            Write-Host "[skip] $mode bundled models loaded; hardware not available. No output or fallback. $detail"
            continue
        }
        if ($result.ExitCode) { throw "Failed $mode transcoding: $(Get-Content -Raw -LiteralPath "$work\$mode.err")" }
        $streams = (& "$app\ffprobe.exe" -v error -show_entries stream=codec_type,nb_frames,avg_frame_rate -of json $file | ConvertFrom-Json).streams
        $expected = if ($mode -eq 'nvidia') { 12 } else { 6 }
        if ($streams[0].nb_frames -ne $expected -or $streams[1].codec_type -ne 'audio') { throw "Bad $mode output" }
        Write-Host "[pass] $mode $expected frames with audio"
    }

    # 4. Explicit DLSS5_EXPERIMENTAL_NR_DIR pointing to an empty directory must reject without falling back to bundled models.
    New-Item -ItemType Directory -Path "$work\empty-external" -Force | Out-Null
    $env:DLSS5_EXPERIMENTAL_NR_DIR = "$work\empty-external"
    foreach ($mode in 'amd','intel') {
        $options = @('--autorun','source.mp4',"$mode-missing.mp4",'--frames','6','--nr-backend',$mode)
        $result = Start-Process "$app\Dlss5VideoEnc.exe" -WorkingDirectory $work -ArgumentList $options -Wait -PassThru -WindowStyle Hidden -RedirectStandardError "$work\$mode-missing.err"
        $file = "$work\$mode-missing.mp4"
        $required = if ($mode -eq 'amd') { 'HIP/SHA256SUMS' } else { 'dlssnr-logical.safetensors' }
        if (!$result.ExitCode -or (Test-Path $file) -or !(Select-String -LiteralPath "$work\$mode-missing.err" -SimpleMatch $required)) {
            throw "Unexpected $mode explicit-override missing-model behavior"
        }
        Write-Host "[pass] $mode explicit empty DLSS5_EXPERIMENTAL_NR_DIR rejected, no fallback"
    }
} finally {
    foreach ($key in $old.Keys) { [Environment]::SetEnvironmentVariable($key,$old[$key]) }
    if ((Split-Path $work -Parent) -eq (Join-Path $repo 'artifacts') -and (Split-Path $work -Leaf) -match '^test-three-gpu-[0-9a-f]{32}$') {
        [IO.Directory]::Delete($work,$true)
    }
}
