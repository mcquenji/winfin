<#
  Rasterizes assets/icon.svg into every MSIX visual asset + AppIcon.ico using headless Microsoft Edge.
  Usage: pwsh build/generate-icons.ps1
#>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$svg = Join-Path $root 'assets/icon.svg'
$out = Join-Path $root 'src/Winfin/Assets'
New-Item -ItemType Directory -Force $out | Out-Null

$edge = @(
  "${env:ProgramFiles(x86)}\Microsoft\Edge\Application\msedge.exe",
  "$env:ProgramFiles\Microsoft\Edge\Application\msedge.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $edge) { throw 'Microsoft Edge not found' }

$tmp = Join-Path ([IO.Path]::GetTempPath()) ("winfin-icons-" + [guid]::NewGuid())
New-Item -ItemType Directory $tmp | Out-Null
$svgData = [Convert]::ToBase64String([IO.File]::ReadAllBytes($svg))

function Render([string]$name, [int]$w, [int]$h, [double]$iconFraction = 1.0) {
  $size = [math]::Round([math]::Min($w, $h) * $iconFraction)
  $html = @"
<!doctype html><html><head><style>
html,body{margin:0;padding:0;background:transparent;overflow:hidden;width:${w}px;height:${h}px}
body{display:flex;align-items:center;justify-content:center}
img{width:${size}px;height:${size}px;display:block}
</style></head><body><img src="data:image/svg+xml;base64,$svgData"></body></html>
"@
  $htmlPath = Join-Path $tmp "$name.html"
  Set-Content -Path $htmlPath -Value $html -Encoding UTF8
  $png = Join-Path $out "$name.png"
  $profileDir = Join-Path $tmp 'profile'
  Remove-Item $png -Force -ErrorAction SilentlyContinue
  $edgeArgs = @('--headless=new', '--disable-gpu', '--hide-scrollbars', '--force-device-scale-factor=1',
    '--default-background-color=00000000', "--user-data-dir=`"$profileDir`"",
    "--window-size=$w,$h", "--screenshot=`"$png`"", "file:///$($htmlPath -replace '\\','/')")
  Start-Process -FilePath $edge -ArgumentList $edgeArgs -Wait -WindowStyle Hidden
  $deadline = (Get-Date).AddSeconds(20)
  while (-not (Test-Path $png) -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 200 }
  Start-Sleep -Milliseconds 100
  if (-not (Test-Path $png)) { throw "Failed to render $name" }
  return $png
}

$scales = @{ 100 = 1.0; 125 = 1.25; 150 = 1.5; 200 = 2.0; 400 = 4.0 }
foreach ($s in $scales.Keys) {
  $f = $scales[$s]
  Render "Square44x44Logo.scale-$s" ([int](44 * $f)) ([int](44 * $f)) | Out-Null
  Render "Square150x150Logo.scale-$s" ([int](150 * $f)) ([int](150 * $f)) 0.66 | Out-Null
  Render "Wide310x150Logo.scale-$s" ([int](310 * $f)) ([int](150 * $f)) 0.66 | Out-Null
  Render "SmallTile.scale-$s" ([int](71 * $f)) ([int](71 * $f)) 0.8 | Out-Null
  Render "LargeTile.scale-$s" ([int](310 * $f)) ([int](310 * $f)) 0.6 | Out-Null
  Render "StoreLogo.scale-$s" ([int](50 * $f)) ([int](50 * $f)) | Out-Null
  Render "SplashScreen.scale-$s" ([int](620 * $f)) ([int](300 * $f)) 0.6 | Out-Null
}
$icoSizes = 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256
foreach ($t in $icoSizes) {
  $p = Render "Square44x44Logo.targetsize-$t" $t $t
  Copy-Item $p (Join-Path $out "Square44x44Logo.targetsize-${t}_altform-unplated.png") -Force
  Copy-Item $p (Join-Path $out "Square44x44Logo.targetsize-${t}_altform-lightunplated.png") -Force
}

# Build multi-resolution ICO (PNG-compressed entries).
$icoEntries = 16, 24, 32, 48, 64, 256 | ForEach-Object { ,[IO.File]::ReadAllBytes((Join-Path $out "Square44x44Logo.targetsize-$_.png")) }
$icoPath = Join-Path $out 'AppIcon.ico'
$ms = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter $ms
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$icoEntries.Count)
$offset = 6 + 16 * $icoEntries.Count
$dims = 16, 24, 32, 48, 64, 256
for ($i = 0; $i -lt $icoEntries.Count; $i++) {
  $d = $dims[$i]; $b = if ($d -ge 256) { 0 } else { $d }
  $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([uint16]1); $bw.Write([uint16]32)
  $bw.Write([uint32]$icoEntries[$i].Length); $bw.Write([uint32]$offset)
  $offset += $icoEntries[$i].Length
}
foreach ($e in $icoEntries) { $bw.Write($e) }
$bw.Flush()
[IO.File]::WriteAllBytes($icoPath, $ms.ToArray())

# README / preview icon
Copy-Item (Join-Path $out 'Square44x44Logo.targetsize-256.png') (Join-Path $root 'assets/icon-256.png') -Force
Remove-Item $tmp -Recurse -Force -ErrorAction SilentlyContinue
Write-Host "Icons written to $out"
