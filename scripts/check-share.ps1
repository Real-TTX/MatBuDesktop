# Backs up to a share, as to a NAS, without a server: twice, and compares what comes back; then the same encrypted. Needs rights to make a share, so it is for the CI.
param([Parameter(Mandatory)][string]$Cli)
$ErrorActionPreference = 'Stop'
$root = Join-Path ($env:RUNNER_TEMP ?? [IO.Path]::GetTempPath()) "matbu-share-$PID"
$data = "$root\daten"; $env:MATBU_DATA_DIR = "$root\client"
New-Item -ItemType Directory "$data\bilder", "$root\nas\geheim" | Out-Null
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

    # Encrypted: nothing without a yes, nothing readable, and another computer gets everything with the key from the saved file.
    'no' | & $Cli add --encrypt '\\localhost\matbu-test\geheim' $data | Out-Null
    if ($LASTEXITCODE -ne 1 -or (Get-ChildItem "$root\nas\geheim")) { throw 'Something was added although nobody has kept the key.' }
    & $Cli add '\\localhost\matbu-test\geheim' --encrypt $data
    if ($LASTEXITCODE -ne 2) { throw 'An option behind the target was taken for a folder.' }
    'yes' | & $Cli add --encrypt '\\localhost\matbu-test\geheim' $data | Out-Null
    if ($LASTEXITCODE) { throw 'The encrypted target could not be added.' }
    Invoke-Cli backup, 2
    Invoke-Cli key, 2, "$root\key.txt"
    $open = Get-ChildItem "$root\nas\geheim\MatBu" -Recurse -File | Where-Object { $head = [byte[]](Get-Content $_.FullName -AsByteStream -TotalCount 8); [Text.Encoding]::ASCII.GetString($head) -ne 'MBCRYPT1' }
    if (Compare-Object @($open.Name) @('LIESMICH.txt', 'repository.json')) { throw "Not encrypted: $($open.FullName)" }
    $env:MATBU_DATA_DIR = "$root\client2"
    '' | & $Cli add '\\localhost\matbu-test\geheim' $data | Out-Null
    if ((& $Cli versions 1 | Out-String) -notmatch 'encrypted') { throw 'Another computer reads the backups without the key.' }
    Invoke-Cli unlock, 1, "$root\key.txt"
    $id = (& $Cli versions 1 | Select-String '^\s+(\S+)\s').Matches[0].Groups[1].Value
    Invoke-Cli restore, 1, $id, "$root\back2"
    if (Compare-Object (Get-Sums $data) (Get-Sums (Get-ChildItem "$root\back2" -Recurse -Directory -Filter daten | Select-Object -First 1).FullName)) { throw 'What came back with the key is different.' }
    'ok  encrypted on the share, and everything came back with the key'
}
finally {
    Remove-SmbShare -Name matbu-test -Force
    Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}
