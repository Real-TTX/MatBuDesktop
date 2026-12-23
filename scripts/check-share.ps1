# Backs up to a share, as to a NAS, without a server: twice, and compares what comes back. Needs rights to make a share, so it is for the CI.
param([Parameter(Mandatory)][string]$Cli)
$ErrorActionPreference = 'Stop'
$root = Join-Path ($env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()) "matbu-share-$PID"
$data = "$root\daten"; $env:MATBU_DATA_DIR = "$root\client"
New-Item -ItemType Directory "$data\bilder", "$root\nas" | Out-Null
$random = [Random]::new(1)
1..40 | ForEach-Object { $bytes = [byte[]]::new(1MB); $random.NextBytes($bytes); [IO.File]::WriteAllBytes("$data\bilder\bild $_.bin", $bytes) }
'Grüße' | Set-Content "$data\brief ä.txt"
New-SmbShare -Name matbu-test -Path "$root\nas" -FullAccess ([Security.Principal.WindowsIdentity]::GetCurrent().Name) | Out-Null
function Invoke-Cli([string[]]$with) { & $Cli @with | Out-Host; if ($LASTEXITCODE) { throw "$with ends with $LASTEXITCODE" } }
function Get-Sums($folder) { Get-ChildItem $folder -Recurse -File | ForEach-Object { $_.FullName.Substring($folder.Length) + ' ' + (Get-FileHash $_.FullName).Hash } | Sort-Object }
try {
    Invoke-Cli add, '\\localhost\matbu-test', $data
    Invoke-Cli backup
    'neu' | Set-Content "$data\neu.txt"
    Invoke-Cli backup
    $id = (& $Cli versions | Select-String '^\s+(\S+)\s').Matches[0].Groups[1].Value
    Invoke-Cli restore, 1, $id, "$root\back"
    $back = (Get-ChildItem "$root\back" -Recurse -Directory -Filter daten | Select-Object -First 1).FullName
    if (Compare-Object (Get-Sums $data) (Get-Sums $back)) { throw 'What came back is different.' }
    if (-not (Test-Path "$root\nas\MatBu\*\repository.json")) { throw 'Nothing lies on the share.' }
    $status = & $Cli status | Out-String; $status
    if ($status -notmatch 'FreeBytes = \d') { throw 'The free room of the share is not known.' }
    "ok  $((Get-Sums $back).Count) files came back from the share as they were"
}
finally {
    Remove-SmbShare -Name matbu-test -Force
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}
