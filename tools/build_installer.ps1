# Baut Esp32 LogicAnalyzer (eigenstaendig, win-x64) und den Installer.
# Aufruf im Repo-Ordner:  powershell -ExecutionPolicy Bypass -File tools\build_installer.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

[xml]$proj = Get-Content 'pc\src\Esp32LogicAnalyzer\Esp32LogicAnalyzer.csproj'
$version = ($proj.Project.PropertyGroup | Where-Object { $_.Version } | Select-Object -First 1).Version

Write-Host "Tests ..."
dotnet test pc\tests\LogicAnalyzer.Tests -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Tests fehlgeschlagen.' }

Write-Host "Firmware (ohne WLAN-Zugangsdaten) ..."
& (Join-Path $PSScriptRoot 'build_firmware.ps1')
foreach ($c in 'esp32s3', 'esp32') {
    if (-not (Test-Path "artifacts\firmware\$c\firmware.bin")) { throw "Firmware $c fehlt." }
}

Write-Host "Veroeffentliche Esp32 LogicAnalyzer $version ..."
if (Test-Path artifacts\publish) { Remove-Item -Recurse -Force artifacts\publish }
dotnet publish pc\src\Esp32LogicAnalyzer -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -o artifacts\publish --nologo
if ($LASTEXITCODE -ne 0) { throw 'Veroeffentlichen fehlgeschlagen.' }
if (-not (Test-Path artifacts\publish\firmware\esp32s3\firmware.bin)) { throw 'Firmware fehlt in der Veroeffentlichung.' }

$iscc = @(
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $iscc) { throw 'Inno Setup 6 nicht gefunden (https://jrsoftware.org/isinfo.php).' }

& $iscc "/DAppVersion=$version" packaging\esp32logicanalyzer.iss
if ($LASTEXITCODE -ne 0) { throw 'Installer-Bau fehlgeschlagen.' }
Write-Host "Fertig: artifacts\installer\Esp32LogicAnalyzer-Setup-$version.exe"
