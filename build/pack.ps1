# Keep previous packages in artifacts/releases so Velopack can build a delta.
param([string]$Version = (Get-Content (Join-Path $PSScriptRoot '../version.txt') -Raw).Trim())

$ErrorActionPreference = 'Stop'
Push-Location (Split-Path $PSScriptRoot -Parent)
try {
    if (-not (Test-Path src/Winfin/libmpv/libmpv-2.dll)) { throw 'Run build/fetch-libmpv.ps1 before packaging.' }
    dotnet tool restore
    if ($LASTEXITCODE -ne 0) { throw 'Tool restore failed.' }

    $app = 'artifacts/app'
    if (Test-Path $app) {
        if ((Resolve-Path $app).Path -ne (Join-Path $PWD 'artifacts/app')) { throw 'Unexpected publish directory.' }
        Remove-Item -LiteralPath $app -Recurse -Force
    }
    dotnet publish src/Winfin -c Release -r win-x64 -p:Platform=x64 "-p:Version=$Version" -o $app
    if ($LASTEXITCODE -ne 0) { throw 'Publish failed.' }

    # Keep the application separate from settings in %LOCALAPPDATA%\Winfin.
    dotnet vpk pack --runtime win-x64 --packId McQuenji.Winfin --packVersion $Version --packDir $app --mainExe Winfin.exe `
        --packTitle Winfin --packAuthors McQuenji --icon src/Winfin/Assets/AppIcon.ico `
        --shortcuts StartMenuRoot --noPortable --outputDir artifacts/releases
    if ($LASTEXITCODE -ne 0) { throw 'Packaging failed.' }
}
finally {
    Pop-Location
}
