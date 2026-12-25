# Fetch the prebuilt WASM module from GitHub Releases and verify it.
# Windows counterpart of scripts/fetch-module.sh; requires PowerShell 7+
# (for System.IO.Compression.BrotliStream). See that script for the
# distribution design. Usage:
#   ./scripts/fetch-module.ps1 v0.1.0
#   (repo defaults to apras/MtlxWasmSharp; override with
#    $env:MTLX_WASM_SHARP_REPO = "owner/repo")
param([string]$Version = "v0.1.0")
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
$Out = if ($env:OUT) { $env:OUT } else { Join-Path $RepoRoot "out-full/mtlx.wasm" }

$Repo = if ($env:MTLX_WASM_SHARP_REPO) { $env:MTLX_WASM_SHARP_REPO } else { "apras/MtlxWasmSharp" }
if ($env:MTLX_WASM_SHARP_MODULE_URL) {
    $Url = $env:MTLX_WASM_SHARP_MODULE_URL
} else {
    $Url = "https://github.com/$Repo/releases/download/$Version/mtlx.wasm.br"
}
# Verify against the .sha256 asset published with the SAME release,
# not a hash committed in the repo: release assets are rebuilt in CI
# from the tagged tree and a rebuild is not guaranteed byte-identical
# to a local build.
if ($env:MTLX_WASM_SHARP_SHA256_URL) {
    $ShaUrl = $env:MTLX_WASM_SHARP_SHA256_URL
} elseif ($env:MTLX_WASM_SHARP_MODULE_URL) {
    if ($Url.EndsWith(".br")) { $ShaUrl = $Url.Substring(0, $Url.Length - 3) + ".sha256" } else { $ShaUrl = "$Url.sha256" }
} else {
    $ShaUrl = "https://github.com/$Repo/releases/download/$Version/mtlx.wasm.sha256"
}

$Tmp = Join-Path ([IO.Path]::GetTempPath()) ([IO.Path]::GetRandomFileName())
New-Item -ItemType Directory $Tmp | Out-Null
try {
    $Br = Join-Path $Tmp "mtlx.wasm.br"
    $Wasm = Join-Path $Tmp "mtlx.wasm"
    $ShaFile = Join-Path $Tmp "mtlx.wasm.sha256"
    Write-Host "downloading $Url"
    Invoke-WebRequest -Uri $Url -OutFile $Br
    Write-Host "downloading $ShaUrl"
    Invoke-WebRequest -Uri $ShaUrl -OutFile $ShaFile

    Write-Host "decompressing (brotli)"
    $in = [IO.File]::OpenRead($Br)
    $outStream = [IO.File]::Create($Wasm)
    $brotli = New-Object IO.Compression.BrotliStream($in, [IO.Compression.CompressionMode]::Decompress)
    $brotli.CopyTo($outStream)
    $brotli.Dispose(); $outStream.Dispose(); $in.Dispose()

    $Expected = (Get-Content $ShaFile).Split(" ")[0].Trim()
    $Actual = (Get-FileHash $Wasm -Algorithm SHA256).Hash.ToLower()
    if ($Actual -ne $Expected) {
        throw "sha256 mismatch: expected $Expected, actual $Actual -- refusing to install"
    }
    New-Item -ItemType Directory -Force (Split-Path -Parent $Out) | Out-Null
    Move-Item -Force $Wasm $Out
    Write-Host "installed $Out (sha256 verified: $Actual)"
} finally {
    Remove-Item -Recurse -Force $Tmp -ErrorAction SilentlyContinue
}
