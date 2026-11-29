<#
  Downloads a pinned libmpv build (shinchiro/mpv-winbuild-cmake) into src/Winfin/libmpv.
  The build ships the D3D11 render API used by Winfin's SwapChainPanel renderer.
  Usage: pwsh build/fetch-libmpv.ps1 [-Force]
#>
param([switch]$Force)
$ErrorActionPreference = 'Stop'

$Version = '20261111-git-bcde6b93cc'
$Url = "https://github.com/shinchiro/mpv-winbuild-cmake/releases/download/20261111/mpv-dev-x86_64-v3-$Version.7z"
$Sha256 = '19D9BB4C5F8249F48C2413A0B7C473116552B8CF55404A67A5A568B2D8B09BCB'

$root = Split-Path $PSScriptRoot -Parent
$dest = Join-Path $root 'src/Winfin/libmpv'
$dll = Join-Path $dest 'libmpv-2.dll'
$stamp = Join-Path $dest 'VERSION'

if (-not $Force -and (Test-Path $dll) -and (Test-Path $stamp) -and ((Get-Content $stamp -Raw).Trim() -eq $Version)) {
  Write-Host "libmpv $Version already present."
  return
}

New-Item -ItemType Directory -Force $dest | Out-Null
$tmp = Join-Path ([IO.Path]::GetTempPath()) ("libmpv-" + [guid]::NewGuid())
New-Item -ItemType Directory $tmp | Out-Null
try {
  $archive = Join-Path $tmp 'mpv.7z'
  Write-Host "Downloading $Url"
  Invoke-WebRequest $Url -OutFile $archive -UseBasicParsing
  if ($Sha256) {
    $actual = (Get-FileHash $archive -Algorithm SHA256).Hash
    if ($actual -ne $Sha256) { throw "SHA256 mismatch: expected $Sha256, got $actual" }
  }
  $sevenZip = @('7z', "$env:ProgramFiles\7-Zip\7z.exe") | ForEach-Object { (Get-Command $_ -ErrorAction SilentlyContinue).Source } | Select-Object -First 1
  if (-not $sevenZip) { throw '7-Zip is required (winget install 7zip.7zip)' }
  & $sevenZip x $archive "-o$tmp\x" -y | Out-Null
  if ($LASTEXITCODE -ne 0) { throw '7z extraction failed' }
  Copy-Item "$tmp\x\libmpv-2.dll" $dll -Force
  Set-Content $stamp $Version
  Write-Host "libmpv $Version -> $dll"
}
finally {
  Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
}
