#requires -Version 7.4
[CmdletBinding()]
param(
    [string]$Package,
    [string]$Source = (Join-Path $PSScriptRoot 'LocalAssets'),
    [string]$AssetDirectory,
    [switch]$VerifyOnly,
    [switch]$Install
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($Install -and ($VerifyOnly -or $AssetDirectory)) { throw 'Installation requires the default application paths.' }
if (!$Package) {
    $packages = @(Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'Dlss5VideoEnc_*_x64.msix' -File)
    if ($packages.Count -ne 1) { throw 'Specify one -Package or run from a local delivery folder.' }
    $Package = $packages[0].FullName
}
$Package = (Resolve-Path -LiteralPath $Package).Path
& "$PSScriptRoot\verify-three-gpu.ps1" -Package $Package
$lines = @(Get-Content -LiteralPath "$PSScriptRoot\nr-original.sha256")
$receipt = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes(($lines -join "`n"))))
if ($receipt -ne '0F5C63DDCFBF52EF31E10A37073A4D3593363A5BBDA5AAFAAC5C9CEFFAB5E1E9') { throw 'Unexpected local model manifest' }
function Test-Asset([string]$Path, [string]$Digest) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-FileHash -LiteralPath $Path).Hash -ne $Digest) {
        throw "Missing or different file: $Path. Existing files will not be overwritten."
    }
}
$Source = (Resolve-Path -LiteralPath $Source).Path
$files = foreach ($line in $lines) {
    $hash,$name = $line -split '  ',2
    Test-Asset (Join-Path $Source $name) $hash
    [pscustomobject]@{ Name = $name; Hash = $hash }
}
Write-Host '[verified] 187 AMD Original data files, 80 HIP modules and receipt, Intel logical A.'
if ($VerifyOnly) { return }
$default = !$AssetDirectory -and !$env:DLSS5_EXPERIMENTAL_NR_DIR -and !$env:DLSS5_DATA_DIR
if (!$AssetDirectory) { $AssetDirectory = $env:DLSS5_EXPERIMENTAL_NR_DIR }
if (!$AssetDirectory -and $env:DLSS5_DATA_DIR) { $AssetDirectory = Join-Path $env:DLSS5_DATA_DIR.Trim().Trim('"') 'experimental-nr' }
if (!$AssetDirectory) { $AssetDirectory = Join-Path $env:LOCALAPPDATA 'Dlss5VideoEnc\experimental-nr' }
$AssetDirectory = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($AssetDirectory)
$installed = $null
if ($default -or $Install) {
    $installed = Get-AppxPackage -Name Dlss5VideoEnc.Local | Sort-Object Version -Descending | Select-Object -First 1
    if ($installed) {
        Write-Host "[installed] $($installed.PackageFullName)"
        if ($default) {
            # MSIX merges pre-existing local files with the package's private AppData view.
            # Never replace a different copy shadowing those files in the package cache.
            $private = Join-Path $env:LOCALAPPDATA "Packages\$($installed.PackageFamilyName)\LocalCache\Local\Dlss5VideoEnc\experimental-nr"
            foreach ($entry in $files) {
                $path = Join-Path $private $entry.Name
                if (Test-Path -LiteralPath $path) { Test-Asset $path $entry.Hash }
            }
        }
    } else { Write-Host '[install] No package registered for the current user.' }
}
if ($Install) {
    $certificate = [Security.Cryptography.X509Certificates.X509Certificate2]::new([IO.Path]::ChangeExtension($Package,'.cer'))
    if (!(Test-Path -LiteralPath "Cert:\LocalMachine\TrustedPeople\$($certificate.Thumbprint)")) {
        throw "CER $($certificate.Thumbprint) not trusted in LocalMachine\TrustedPeople. Verify the fingerprint independently first. No trust changes were made."
    }
    $zip = [IO.Compression.ZipFile]::OpenRead($Package)
    try {
        $manifest = [xml]::new()
        $manifest.Load($zip.GetEntry('AppxManifest.xml').Open())
        $identity = $manifest.Package.Identity
        if ($identity.Name -ne 'Dlss5VideoEnc.Local' -or $identity.Publisher -ne $certificate.Subject) { throw 'Unexpected package identity' }
        if ($installed -and ($installed.Publisher -ne $identity.Publisher -or [version]$installed.Version -gt [version]$identity.Version)) {
            throw 'A newer version or different publisher is already installed. Review the existing installation manually.'
        }
    } finally { $zip.Dispose() }
}
# Validate both existing backends before copying anything. A missing backend is published
# with a same-volume rename only after every staged file matches its pinned digest.
foreach ($file in $files) {
    $vendor = $file.Name.Split('/')[0]
    if (Test-Path -LiteralPath "$AssetDirectory\$vendor") { Test-Asset (Join-Path $AssetDirectory $file.Name) $file.Hash }
}
foreach ($vendor in 'amd','intel') {
    $target = Join-Path $AssetDirectory $vendor
    if (Test-Path -LiteralPath $target) { continue }
    $stage = Join-Path $AssetDirectory ('.private-' + [guid]::NewGuid().ToString('N'))
    try {
        foreach ($entry in $files) {
            if (!$entry.Name.StartsWith("$vendor/")) { continue }
            $to = Join-Path $stage $entry.Name.Substring($vendor.Length + 1)
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($to)) | Out-Null
            [IO.File]::Copy((Join-Path $Source $entry.Name), $to, $false)
            Test-Asset $to $entry.Hash
        }
        [IO.Directory]::Move($stage, $target)
    } finally {
        if ((Split-Path $stage -Parent) -eq $AssetDirectory -and (Test-Path -LiteralPath $stage)) { [IO.Directory]::Delete($stage, $true) }
    }
}
Write-Host "[prepared] $AssetDirectory. GPU inference not tested."
if ($Install -and (!$installed -or [version]$installed.Version -lt [version]$identity.Version)) {
    Add-AppxPackage -Path $Package
}
