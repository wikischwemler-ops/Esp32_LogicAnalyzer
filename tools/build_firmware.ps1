# Baut die Firmware fuer die Auslieferung (ESP32-S3 und normaler ESP32) aus einem sauberen Git-Stand:
# ohne sdkconfig.secrets und ohne die erzeugten sdkconfig.<env>, also OHNE WLAN-Zugangsdaten.
# Ergebnis: artifacts\firmware\esp32s3\ und artifacts\firmware\esp32\ (firmware.bin, partitions.bin, bootloader.bin)
# Danach wird geprueft, dass die eigenen WLAN-Daten (aus sdkconfig.secrets) in keiner Datei stehen.
# Aufruf im Repo-Ordner:  powershell -ExecutionPolicy Bypass -File tools\build_firmware.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root

$pio = Join-Path $env:USERPROFILE '.platformio\penv\Scripts\pio.exe'
if (-not (Test-Path $pio)) { $pio = 'pio' }

# sauberer Stand aus Git (nur eingecheckte Dateien)
# Nicht im Temp-Ordner des Benutzers bauen: der Pfad (mit dem Benutzernamen) landet sonst in der Firmware
$work = Join-Path $env:PUBLIC 'Esp32LogicAnalyzer-fw'
if (Test-Path $work) { Remove-Item -Recurse -Force $work }
New-Item -ItemType Directory $work | Out-Null
$tar = Join-Path $work 'src.tar'
git archive --format=tar -o $tar HEAD firmware logic_analyzer
if ($LASTEXITCODE -ne 0) { throw 'git archive fehlgeschlagen.' }
# Windows-tar ausdruecklich: das tar aus Git Bash haelt "C:" fuer einen fremden Rechner
& (Join-Path $env:SystemRoot 'System32\tar.exe') -xf $tar -C $work
if ($LASTEXITCODE -ne 0) { throw 'Entpacken fehlgeschlagen.' }
Remove-Item $tar
if (Test-Path (Join-Path $work 'firmware\sdkconfig.secrets')) { throw 'sdkconfig.secrets im Git-Stand: abgebrochen.' }

$out = Join-Path $root 'artifacts\firmware'
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
foreach ($t in @(@{ Env = 'diymore-s3-n16r8'; Chip = 'esp32s3' }, @{ Env = 'esp32-4mb'; Chip = 'esp32' })) {
    Write-Host "Baue Firmware $($t.Env) ..."
    & $pio run -d (Join-Path $work 'firmware') -e $t.Env
    if ($LASTEXITCODE -ne 0) { throw "Firmware $($t.Env) fehlgeschlagen." }
    $dst = Join-Path $out $t.Chip
    New-Item -ItemType Directory -Force $dst | Out-Null
    foreach ($f in 'firmware.bin', 'partitions.bin', 'bootloader.bin') {
        Copy-Item (Join-Path $work "firmware\.pio\build\$($t.Env)\$f") $dst
    }
}

# Pruefung: weder Benutzerordner noch Benutzername duerfen in der Firmware stehen
foreach ($bin in Get-ChildItem $out -Recurse -Filter *.bin) {
    $text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($bin.FullName))
    foreach ($v in $env:USERPROFILE, $env:USERPROFILE.Replace('\', '/'), $env:USERNAME) {
        if ($v.Length -ge 4 -and $text.IndexOf($v, [StringComparison]::OrdinalIgnoreCase) -ge 0) {
            Remove-Item -Recurse -Force $out
            throw "Benutzername oder Benutzerordner in $($bin.Name) gefunden: Firmware verworfen."
        }
    }
}
Write-Host 'Pruefung: kein Benutzername in der Firmware.'

# Pruefung: die eigenen WLAN-Daten duerfen in keiner Datei stehen (Werte werden nie ausgegeben)
$secrets = Join-Path $root 'firmware\sdkconfig.secrets'
if (Test-Path $secrets) {
    $values = Get-Content $secrets | Where-Object { $_ -match '^CONFIG_ANALYZER_WIFI_(SSID|PASS)="(.+)"' } | ForEach-Object { $Matches[2] }
    foreach ($bin in Get-ChildItem $out -Recurse -Filter *.bin) {
        $bytes = [IO.File]::ReadAllBytes($bin.FullName)
        $text = [Text.Encoding]::GetEncoding(28591).GetString($bytes) # Bytes 1:1 als Zeichen
        foreach ($v in $values) {
            if ($v.Length -ge 4 -and $text.Contains($v)) {
                Remove-Item -Recurse -Force $out
                throw "WLAN-Zugangsdaten in $($bin.Name) gefunden: Firmware verworfen."
            }
        }
    }
    Write-Host 'Pruefung: keine WLAN-Zugangsdaten in der Firmware.'
}
Remove-Item -Recurse -Force $work
Write-Host "Fertig: $out"
