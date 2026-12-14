[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('amd','intel')][string]$Backend,
    [Parameter(Mandatory)][string]$OutputRoot,
    [Parameter(Mandatory)][string]$ArchiveDirectory
)
$ErrorActionPreference = 'Stop'
$build = Join-Path $PSScriptRoot '..\native\experimental_nr\build.cmd'
$archives = (Resolve-Path -LiteralPath $ArchiveDirectory).Path
$root = [IO.Path]::GetFullPath($OutputRoot)
$dest = Join-Path $root $Backend
$work = Join-Path $root "build-$Backend"
New-Item -ItemType Directory -Force $dest,$work | Out-Null

function Get-CheckedArchive([string]$Name, [string]$Hash) {
    $path = Join-Path $archives $Name
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Hash) { throw "Unexpected SHA256: $path" }
    return $path
}

if ($Backend -eq 'amd') {
    $source = Get-CheckedArchive 'amd.zip' 'DC718FF65A5F822E156C4A7FEF9A3A79A7073E0D1596D404C4E894814D118556'
} else {
    $source = Get-CheckedArchive 'intel.zip' '8592BA666814B901879EE666AC0DCAA6EBE6F486DD340BF2813F4D2BDF637052'
    $binary = Get-CheckedArchive 'win.zip' '281350C107BA5F8EB47216A81C911DF6D1C6E109195568640C17ACDC18E45844'
}
$src = Join-Path $work 'upstream'
New-Item -ItemType Directory -Force $src | Out-Null
tar.exe -xf $source --strip-components=1 -C $src
if ($LASTEXITCODE) { throw 'Source extraction failed' }
Push-Location $work
try {
    & $build $Backend $src
    if ($LASTEXITCODE) { throw "Could not build $Backend NR worker" }
    Copy-Item nr-worker.exe $dest
    Copy-Item "$src\LICENSE" $dest
    if ($Backend -eq 'intel') {
        Copy-Item "$src\NOTICE" $dest
        Copy-Item "$src\licenses" $dest -Recurse -Force
        tar.exe -xf $binary --strip-components=2 -C $dest 'dlss-nr-windows-0.0.8.1/work/libxmx.dll' 'dlss-nr-windows-0.0.8.1/work/*.spv'
        if ($LASTEXITCODE) { throw 'Intel runtime extraction failed' }
    } else {
        Copy-Item LmxxfNrRuntime.dll $dest
        Copy-Item "$src\shaders" $dest -Recurse -Force
        # 0.46 reuses the 0.45 model payload. Derive the list from the pinned upstream audit.
        $audit = Get-Content -LiteralPath "$src\Development\releases\0.45\evidence\independent-package-metadata.json" -Raw | ConvertFrom-Json
        $files = @($audit[0].entry_names | ForEach-Object {
            if ($_ -cmatch '/native-game-tiled-assets/([A-Za-z0-9_-]+\.f(?:16|32))$') { $Matches[1] }
        } | Sort-Object -Unique)
        if ($files.Count -ne 187) { throw "Unexpected AMD tensor list: $($files.Count)" }
        $files | Set-Content -LiteralPath "$dest\original-files.txt" -Encoding ascii
        Copy-Item -LiteralPath "$src\Development\releases\0.46\HIP-SHA256SUMS" -Destination $dest
    }
} finally { Pop-Location }
Write-Host "Worker: $dest (external weights and AMD HIP modules not included)"
