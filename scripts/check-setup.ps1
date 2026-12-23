# Installs, starts, updates and removes MatBu for real and looks at what is there afterwards. For the CI: on a computer with an installed MatBu it would remove that one.
param([Parameter(Mandatory)][string]$Setup)
$ErrorActionPreference = 'Stop'
$folder = "$env:LOCALAPPDATA\Programs\MatBu"; $exe = "$folder\MatBu.exe"
$link = [Environment]::GetFolderPath('Programs') + '\MatBu.lnk'; $desktop = [Environment]::GetFolderPath('DesktopDirectory') + '\MatBu.lnk'
$entry = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\MatBu'; $run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
function Assert($what, $isSo) { if (-not $isSo) { Get-Content "$env:LOCALAPPDATA\MatBu\logs\*" -ErrorAction SilentlyContinue | Out-Host; throw "Not so: $what" }; "ok  $what" }
function Invoke-MatBu($file, [string[]]$with) { $p = Start-Process $file $with -PassThru; $null = $p.Handle; if (-not $p.WaitForExit(90000)) { throw "$with does not end" }; Assert "$with ends with 0" ($p.ExitCode -eq 0) }
function Get-MatBu { Get-Process MatBu -ErrorAction SilentlyContinue | Where-Object Path -eq $exe }
Assert 'no MatBu is installed' (-not (Test-Path $folder))

Invoke-MatBu $Setup '--quiet', '--start'
Assert 'the program is there' (Test-Path $exe)
Assert 'both shortcuts are there' ((Test-Path $link) -and (Test-Path $desktop))
Assert 'it starts with the computer' ((Get-ItemProperty $run).MatBu -eq "`"$exe`" --background")
Assert 'Windows lists it' ((Get-ItemProperty $entry).DisplayName -eq 'MatBu')
Start-Sleep 8; $first = Get-MatBu
Assert 'it runs' (@($first).Count -eq 1)

Remove-Item $desktop
Invoke-MatBu $Setup '--update'
Start-Sleep 8; $second = Get-MatBu
Assert 'the old one ended and a new one runs' (@($second).Count -eq 1 -and $second.Id -ne $first.Id)
Assert 'an update does not bring the shortcut back' (-not (Test-Path $desktop))

Invoke-MatBu $exe '--uninstall', '--quiet'
Start-Sleep 10
Assert 'nothing runs' (-not (Get-MatBu))
Assert 'the program is gone' (-not (Test-Path $folder))
Assert 'shortcut, autostart and entry are gone' (-not (Test-Path $link) -and -not (Test-Path $entry) -and -not (Get-ItemProperty $run).MatBu)
