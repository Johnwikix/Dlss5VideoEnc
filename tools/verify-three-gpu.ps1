#requires -Version 7.4
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Package, [string]$Certificate, [switch]$AllowExternalModels)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$Package = (Resolve-Path -LiteralPath $Package).Path
if (!$Certificate) { $Certificate = [IO.Path]::ChangeExtension($Package,'.cer') }
$expected = [IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Certificate).Path)
$zip = [IO.Compression.ZipFile]::OpenRead($Package)
function Read-Entry([string]$Name) {
    $entry = $zip.GetEntry($Name)
    if (!$entry -or $entry.Length -gt 16777216) { throw "Missing or oversized $Name" }
    $bytes = [byte[]]::new($entry.Length)
    $stream = $entry.Open()
    try { $stream.ReadExactly($bytes) } finally { $stream.Dispose() }
    return ,$bytes
}
function Get-Digest([byte[]]$Bytes) {
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Bytes))
}
try {
    $bytes = Read-Entry 'AppxSignature.p7x'
    if ([Text.Encoding]::ASCII.GetString($bytes,0,4) -ne 'PKCX') { throw 'Not an AppX signature' }
    $cms = [Security.Cryptography.Pkcs.SignedCms]::new()
    $cms.Decode($bytes[4..($bytes.Length-1)])
    # Cryptographic verification only. The user separately decides whether to trust the CER.
    $cms.CheckSignature($true)
    $signer = $cms.SignerInfos[0].Certificate
    if ($cms.SignerInfos.Count -ne 1 -or (Get-Digest $signer.RawData) -ne (Get-Digest $expected)) { throw 'Signer does not match CER' }
    if ($signer.NotAfter -le (Get-Date) -or $signer.NotBefore -gt (Get-Date)) { throw 'Certificate outside validity period' }
    $content = [Convert]::ToHexString($cms.ContentInfo.Content)
    $parts = @{AXBM='AppxBlockMap.xml'; AXCT='[Content_Types].xml'; AXCI='AppxMetadata/CodeIntegrity.cat'}
    foreach ($id in $parts.Keys) {
        $marker = [Convert]::ToHexString([Text.Encoding]::ASCII.GetBytes($id))
        if (!$content.Contains($marker + (Get-Digest (Read-Entry $parts[$id])))) { throw "Signature digest mismatch: $id" }
    }
    [xml]$map = [Text.Encoding]::UTF8.GetString((Read-Entry 'AppxBlockMap.xml')).TrimStart([char]0xfeff)
    if ($map.BlockMap.HashMethod -ne 'http://www.w3.org/2001/04/xmlenc#sha256') { throw 'Expected SHA256 block map' }
    $hashes = @{}
    $buffer = [byte[]]::new(65536)
    $blockHash = [Security.Cryptography.SHA256]::Create()
    foreach ($file in $map.BlockMap.File) {
        $name = $file.GetAttribute('Name').Replace('\','/')
        $entry = $zip.GetEntry($name)
        if (!$entry -or $entry.Length -ne [long]$file.GetAttribute('Size') -or $hashes.ContainsKey($name)) { throw "Invalid entry $name" }
        $stream = $entry.Open()
        $digest = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
        try {
            $remain = $entry.Length
            foreach ($block in $file.SelectNodes('*[local-name()="Block"]')) {
                $size = [int][Math]::Min(65536L,$remain)
                $stream.ReadExactly($buffer,0,$size)
                $digest.AppendData($buffer,0,$size)
                $actual = [Convert]::ToBase64String($blockHash.ComputeHash($buffer,0,$size))
                if ($actual -cne $block.GetAttribute('Hash')) { throw "Block mismatch: $name" }
                $remain -= $size
            }
            if ($remain -or $stream.ReadByte() -ne -1) { throw "Block count mismatch: $name" }
            $hashes[$name] = [Convert]::ToHexString($digest.GetHashAndReset())
        } finally { $digest.Dispose(); $stream.Dispose() }
    }
    $blockHash.Dispose()
    $entries = @{}
    foreach ($entry in $zip.Entries) {
        $name = $entry.FullName
        if ($entries.ContainsKey($name) -or ($name -notin $parts.Values -and $name -ne 'AppxSignature.p7x' -and !$hashes.ContainsKey($name))) { throw "Unexpected entry: $name" }
        $entries[$name] = $true
        if ($name -match '\.(pfx|key)$|/(dxgi|d3d11|d3d12)\.dll$') { throw "Unexpected private or proxy file: $name" }
        if ($name -match '\.(safetensors|hsaco|f16|f32)$' -and !$name.StartsWith('Dlss5Demo.App/runtime/experimental-nr/')) {
            throw "Unexpected model or kernel outside bundled runtime: $name"
        }
    }
    [xml]$manifest = [Text.Encoding]::UTF8.GetString((Read-Entry 'AppxManifest.xml')).TrimStart([char]0xfeff)
    if ($manifest.Package.Identity.Publisher -ne $signer.Subject -or $manifest.Package.Identity.Name -ne 'Dlss5VideoEnc.Local') { throw 'Invalid identity or publisher' }
    $base = 'Dlss5Demo.App/'
    $plugins = $base + 'runtime/experimental-nr/'
    if (!($hashes.Keys -like "$($plugins)*") -and ($hashes.Keys -like "$($base)experimental-nr/*")) {
        $plugins = $base + 'experimental-nr/'
    }
    foreach ($file in 'amd/nr-worker.exe','amd/LmxxfNrRuntime.dll','amd/HIP-SHA256SUMS','amd/original-files.txt','amd/LICENSE',
        'amd/shaders/native_codec_encode.hlsl','amd/shaders/native_codec_decode.hlsl',
        'intel/nr-worker.exe','intel/libxmx.dll','intel/LICENSE','intel/NOTICE','intel/gemm_coopmat.spv') {
        if (!$hashes.ContainsKey($plugins + $file)) { throw "Missing component $file" }
    }
    if (@($hashes.Keys -like "$($plugins)intel/*.spv").Count -ne 34 -or !($hashes.Keys -match '/nvngx_dlssnr.*\.dll$')) { throw 'Missing NVIDIA/Intel assets' }
    if (!$AllowExternalModels) {
        $manifestFile = Join-Path $PSScriptRoot 'nr-original.sha256'
        if (!(Test-Path -LiteralPath $manifestFile -PathType Leaf)) { throw "Missing model manifest: $manifestFile" }
        $modelLines = @(Get-Content -LiteralPath $manifestFile)
        $receipt = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes(($modelLines -join "`n"))))
        if ($receipt -ne '0F5C63DDCFBF52EF31E10A37073A4D3593363A5BBDA5AAFAAC5C9CEFFAB5E1E9') { throw 'Unexpected bundled model manifest' }
        foreach ($line in $modelLines) {
            if (!$line) { continue }
            $expectedHash, $rel = $line -split '  ', 2
            $entryKey = $plugins + $rel
            if ($hashes[$entryKey] -ne $expectedHash) { throw "Bundled model mismatch: $rel" }
        }
    }
    foreach ($name in 'avcodec-63','avfilter-12','avformat-63','avutil-61','swresample-7','swscale-10') {
        if (!$hashes["$base$name.dll"] -or $hashes["$base$name.dll"] -ne $hashes["$($base)runtime/$name.dll"]) { throw "FFmpeg mismatch: $name" }
    }
    $checks = [Text.Encoding]::UTF8.GetString((Read-Entry "$($base)SHA256SUMS.txt")) -split '\r?\n'
    foreach ($line in $checks) {
        if (!$line) { continue }
        $hash,$file = $line -split '  ',2
        if ($hashes[$base+$file] -ne $hash) { throw "Payload mismatch: $file" }
    }
    if ($AllowExternalModels) {
        Write-Host "[verified] CMS and CER $($signer.Thumbprint), $($hashes.Count) block-mapped files, three NR engines (external models) and FFmpeg. Trust and GPU availability are separate."
    } else {
        Write-Host "[verified] CMS and CER $($signer.Thumbprint), $($hashes.Count) block-mapped files, three NR engines, 269 bundled AMD/Intel model/HIP files and FFmpeg. Trust and GPU availability are separate."
    }
} finally { $zip.Dispose() }
