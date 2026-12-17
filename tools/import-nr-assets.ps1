#requires -Version 7.4
[CmdletBinding()]
param(
    [string]$BinaryDirectory,
    [string]$AssetDirectory,
    [string]$AmdAssets,
    [string]$IntelAssets,
    [switch]$RequireModels,
    [switch]$FetchIntelHt
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($FetchIntelHt -and $IntelAssets) { throw 'Choose either -FetchIntelHt or -IntelAssets.' }
if (!$BinaryDirectory) {
    $BinaryDirectory = $PSScriptRoot
    if (!(Test-Path "$BinaryDirectory\intel\nr-worker.exe")) {
        $installed = Get-AppxPackage -Name Dlss5VideoEnc.Local | Sort-Object Version -Descending | Select-Object -First 1
        if (!$installed) { throw 'Install the signed MSIX first or specify -BinaryDirectory.' }
        $BinaryDirectory = Join-Path $installed.InstallLocation 'Dlss5Demo.App\runtime\experimental-nr'
        if (!(Test-Path "$BinaryDirectory\intel\nr-worker.exe")) {
            $BinaryDirectory = Join-Path $installed.InstallLocation 'Dlss5Demo.App\experimental-nr'
        }
    }
}
if (!$AssetDirectory) { $AssetDirectory = $env:DLSS5_EXPERIMENTAL_NR_DIR }
if (!$AssetDirectory -and $env:DLSS5_DATA_DIR) { $AssetDirectory = Join-Path $env:DLSS5_DATA_DIR.Trim().Trim('"') 'experimental-nr' }
if (!$AssetDirectory) { $AssetDirectory = Join-Path $env:LOCALAPPDATA 'Dlss5VideoEnc\experimental-nr' }
$AssetDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AssetDirectory)
$BinaryDirectory = (Resolve-Path -LiteralPath $BinaryDirectory).Path
function Test-IntelFile([string]$Root) {
    $old = $env:DLSS5_NR_ASSET_DIR
    try {
        $env:DLSS5_NR_ASSET_DIR = $Root
        & "$BinaryDirectory\intel\nr-worker.exe" --check-model
        if ($LASTEXITCODE) { throw "Intel logical network A validation failed: $Root" }
    } finally { $env:DLSS5_NR_ASSET_DIR = $old }
}
function Convert-IntelHt([string]$Source, [string]$Target) {
    $model = Join-Path $Source 'model.safetensors'
    $reference = Join-Path $Source 'dlss5nr.safetensors'
    if ($FetchIntelHt) {
        # Public model files only. The converter checks both pinned SHA256 values before parsing.
        Invoke-WebRequest 'https://huggingface.co/bdsqlsz/DLSSNR3.19.16.0/resolve/c305bfc0db1bb94bcc8e25b074904b5158d7cbd8/weight_ht/model.safetensors' -OutFile $model
        Invoke-WebRequest 'https://huggingface.co/alpindale/open-dlss5-nr/resolve/7d70b9ec8b48ea09ea6c2717ab025b1279d0c985/dlss5nr.safetensors' -OutFile $reference
    }
    & python -I "$PSScriptRoot\convert-intel-nr.py" $model $reference "$Target\mlxw\dlssnr-logical.safetensors"
    if ($LASTEXITCODE) { throw 'Intel HT conversion failed. Check the source files, Python 3.11+ and NumPy.' }
    if ($FetchIntelHt) { [IO.File]::Delete($model); [IO.File]::Delete($reference) }
}
function Copy-Asset([string]$Source, [string]$Destination) {
    if (!(Test-Path -LiteralPath $Source -PathType Leaf)) { throw "Missing asset $Source" }
    if ($Source -eq $Destination) { return }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($Destination)) | Out-Null
    [IO.File]::Copy($Source, $Destination, $false)
    if ((Get-FileHash -LiteralPath $Source).Hash -ne (Get-FileHash -LiteralPath $Destination).Hash) { throw "Copy changed $Source" }
}
function Expand-VerifiedAmd([string]$Archive, [string]$Target) {
    # lmxxf 0.46 release receipts. Read the data entries only, never load a game DLL.
    $approved = @(
        'd99cd557a3470d5cc26dda08d9490d4069e33c8f38e4df70ac7146011f360fbe',
        'ead95c097b2e3f399bd39bfe5565e524e8cea2a0ca939a4a751910d94148de94',
        'd96108c350782ec1670fbf77031259987cccfeebdd55f2c1dd023befcc02dc2f'
    )
    if ((Get-FileHash -LiteralPath $Archive).Hash -notin $approved) { throw 'Expected a matching lmxxf 0.46 release ZIP' }
    $files = Get-Content -LiteralPath "$BinaryDirectory\amd\original-files.txt"
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        foreach ($entry in $zip.Entries) {
            # Windows-made 0.46 archives use backslashes. Keep the path whitelist after normalization.
            if ($entry.FullName.Replace('\','/') -cnotmatch '(?:^|/)native-game-tiled-assets/([A-Za-z0-9_-]+\.f(?:16|32)|HIP/gfx120[01]/[A-Za-z0-9_.-]+\.hsaco)$') { continue }
            $relative = $Matches[1]
            if (!$relative.StartsWith('HIP/') -and $relative -notin $files) { continue }
            $output = Join-Path $Target $relative
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $output, $false)
        }
    } finally { $zip.Dispose() }
    Copy-Asset "$BinaryDirectory\amd\HIP-SHA256SUMS" "$Target\HIP\SHA256SUMS"
}
function Test-AmdTree([string]$Source, [string]$Target) {
    $files = @(Get-Content -LiteralPath "$BinaryDirectory\amd\original-files.txt")
    if ($files.Count -ne 187) { throw 'AMD Original manifest incomplete' }
    foreach ($file in $files) {
        if ($file -cnotmatch '^[A-Za-z0-9_-]+\.f(16|32)$') { throw "Invalid AMD filename $file" }
        $stride = [int]$Matches[1] / 8
        $path = Join-Path $Source $file
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -and $stride -eq 2) {
            $file = [IO.Path]::ChangeExtension($file, '.f32')
            $path = Join-Path $Source $file
            $stride = 4
        }
        if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing AMD tensor: $path" }
        $bytes = (Get-Item -LiteralPath $path).Length
        if (!$bytes -or ($bytes % $stride)) { throw "Empty or truncated AMD tensor: $path" }
        Copy-Asset $path "$Target\$file"
    }
    $manifest = "$BinaryDirectory\amd\HIP-SHA256SUMS"
    $kernels = @(Get-Content -LiteralPath $manifest)
    if ($kernels.Count -ne 80) { throw 'AMD HIP manifest incomplete' }
    $count = 0
    foreach ($arch in 'gfx1200','gfx1201') {
        if (!(Test-Path -LiteralPath "$Source\HIP\$arch" -PathType Container)) { continue }
        foreach ($line in $kernels) {
            if ($line -cnotmatch '^([0-9a-f]{64})  (gfx120[01]/[A-Za-z0-9_.-]+\.hsaco)$') { throw 'Unexpected HIP entry' }
            $file = $Matches[2]
            $hash = $Matches[1]
            if (!$file.StartsWith("$arch/")) { continue }
            $path = "$Source\HIP\$file"
            if ((Get-FileHash -LiteralPath $path).Hash -ne $hash) { throw "AMD HIP mismatch $path" }
            Copy-Asset $path "$Target\HIP\$file"
            $count++
        }
    }
    if ($count -notin 40,80) { throw "Missing complete HIP/gfx1200 or HIP/gfx1201 in $Source" }
    if ($Source -ne $Target) { Copy-Asset $manifest "$Target\HIP\SHA256SUMS" }
    elseif (!(Test-Path -LiteralPath "$Target\HIP\SHA256SUMS" -PathType Leaf)) { throw 'Missing HIP/SHA256SUMS' }
}
foreach ($backend in 'amd','intel') {
    $supplied = if ($backend -eq 'amd') { $AmdAssets } else { $IntelAssets }
    $target = Join-Path $AssetDirectory $backend
    $source = $target
    if ($supplied) { $source = (Resolve-Path -LiteralPath $supplied).Path }
    $fetch = $backend -eq 'intel' -and $FetchIntelHt
    if (!$supplied -and !$fetch -and !(Test-Path -LiteralPath $source)) {
        if ($RequireModels) { throw "No external $backend assets under $source" }
        Write-Warning "$backend external assets absent: $source"
        continue
    }
    $stage = if (!$supplied -and !$fetch) { $target } else { Join-Path $AssetDirectory ('.import-' + [guid]::NewGuid().ToString('N')) }
    try {
        if ($backend -eq 'intel') {
            $name = 'dlssnr-logical.safetensors'
            $inputFile = @($source,"$source\mlxw\$name","$source\work\mlxw\$name","$source\$name") |
                Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
            if ($fetch) {
                [IO.Directory]::CreateDirectory($stage) | Out-Null
                Convert-IntelHt $stage $stage
            } elseif ($inputFile) {
                Copy-Asset $inputFile "$stage\mlxw\$name"
            } elseif ($supplied -and (Test-Path -LiteralPath "$source\model.safetensors")) {
                Convert-IntelHt $source $stage
            } else { throw "Missing Intel $name in $source" }
            Test-IntelFile $stage
        } else {
            $folder = 'native-game-tiled-assets'
            if (Test-Path -LiteralPath $source -PathType Leaf) {
                Expand-VerifiedAmd $source "$stage\$folder"
                $source = $stage
            }
            $tree = @("$source\$folder","$source\DLSS5-AMD\$folder",$source) |
                Where-Object { Test-Path -LiteralPath "$_\HIP" -PathType Container } | Select-Object -First 1
            if (!$tree) { throw "Missing AMD $folder\HIP in $source" }
            Test-AmdTree $tree "$stage\$folder"
        }
        if ($supplied -or $fetch) {
            if (Test-Path -LiteralPath $target) { throw "Will not overwrite $target. Choose a fresh -AssetDirectory." }
            [IO.Directory]::Move($stage, $target)
        }
        Write-Host "[assets] $backend files verified at $target. GPU inference not tested."
    } finally {
        if (($supplied -or $fetch) -and (Split-Path $stage -Leaf) -match '^\.import-[0-9a-f]{32}$' -and (Test-Path -LiteralPath $stage)) {
            [IO.Directory]::Delete($stage, $true)
        }
    }
}
