# Installiert das Setup, prüft die installierte App und deinstalliert sie wieder.
param([string]$Setup, [string]$Out)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$exe = "$env:LOCALAPPDATA\Programs\Blitztext\Blitztext.exe"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Check($name, $ok) { if ($ok) { "OK      $name" } else { throw "FEHLER  $name" } }

Start-Process $Setup '/VERYSILENT /SUPPRESSMSGBOXES /TASKS=autostart' -Wait
Check 'App ist installiert' (Test-Path $exe)
Check 'Autostart ist eingetragen' ((Get-ItemProperty $run).Blitztext -eq "`"$exe`"")

$test = Start-Process $exe "--selftest `"$Out`"" -PassThru
if (-not $test.WaitForExit(60000)) { $test.Kill(); Get-Content "$Out\ergebnis.txt"; throw 'Selbsttest hängt' }
Get-Content "$Out\ergebnis.txt" -Encoding utf8
Check 'Selbsttest bestanden' ($test.ExitCode -eq 0)

$app = Start-Process $exe -PassThru
Start-Sleep 4
$app.Refresh()
Check 'App läuft nach dem Start' (-not $app.HasExited)
Check 'Ohne Key öffnet sich das Fenster' ($app.MainWindowTitle -eq 'Blitztext')
$second = Start-Process $exe -PassThru
Check 'Zweiter Start beendet sich' ($second.WaitForExit(10000))
"INFO    Arbeitsspeicher: $([math]::Round($app.WorkingSet64 / 1MB)) MB, EXE: $([math]::Round((Get-Item $exe).Length / 1MB)) MB"
$app.Kill(); $app.WaitForExit()

Start-Process "$env:LOCALAPPDATA\Programs\Blitztext\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES' -Wait
Start-Sleep 3
Check 'App ist deinstalliert' (-not (Test-Path $exe))
Check 'Autostart ist entfernt' ($null -eq (Get-ItemProperty $run).Blitztext)
