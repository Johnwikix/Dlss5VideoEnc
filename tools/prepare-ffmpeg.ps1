[CmdletBinding()]
param([string]$ArchivePath = '', [string]$DestinationDirectory = '', [string]$CacheDirectory = '')

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$name = 'ffmpeg-N-129980-g60a52807d7-win64-gpl-shared'
$hash = 'c36a5fefc790060f2d9379b1f75ec14cf71af26825d8187bd37fb38660bd9720'
$url = "https://github.com/BtbN/FFmpeg-Builds/releases/download/autobuild-2026-12-14-12-45/$name.zip"
$cache = if ($CacheDirectory) { $CacheDirectory } else { Join-Path $repo '.qa\ffmpeg-dependency' }
New-Item -ItemType Directory -Path $cache -Force | Out-Null
if ([string]::IsNullOrWhiteSpace($ArchivePath)) {
    $ArchivePath = Join-Path $cache ($name + '.zip')
    if (-not (Test-Path -LiteralPath $ArchivePath -PathType Leaf)) {
        Invoke-WebRequest $url -OutFile $ArchivePath
    }
}
if ((Get-FileHash -LiteralPath $ArchivePath -Algorithm SHA256).Hash.ToLowerInvariant() -ne $hash) {
    throw "FFmpeg SHA256 不匹配：$ArchivePath"
}
Expand-Archive -LiteralPath $ArchivePath -DestinationPath $cache -Force
$source = Join-Path $cache $name
$destination = if ($DestinationDirectory) { $DestinationDirectory } else { Join-Path $repo 'runtime' }
New-Item -ItemType Directory -Path $destination -Force | Out-Null
foreach ($file in @('ffmpeg.exe', 'ffprobe.exe', '*.dll')) {
    Get-ChildItem -LiteralPath (Join-Path $source 'bin') -Filter $file -File |
        ForEach-Object {
            Copy-Item -LiteralPath $_.FullName -Destination $destination -Force
            (Get-Item -LiteralPath (Join-Path $destination $_.Name)).LastWriteTime = Get-Date
        }
}
Copy-Item -LiteralPath (Join-Path $source 'LICENSE.txt') -Destination $destination -Force
$filters = & (Join-Path $destination 'ffmpeg.exe') -hide_banner -filters 2>&1 | Out-String
if ($LASTEXITCODE -ne 0 -or $filters -notmatch '\bfruc_vulkan\b') { throw 'FFmpeg 缺少 fruc_vulkan。' }
& (Join-Path $destination 'ffmpeg.exe') -version | Set-Content (Join-Path $destination 'FFmpeg_VERSION.txt') -Encoding UTF8
@("Source: $url", "Archive SHA256: $hash") | Set-Content (Join-Path $destination 'SOURCE.txt') -Encoding UTF8
Write-Host "已准备支持 NVIDIA Vulkan 补帧的 FFmpeg：$destination"
