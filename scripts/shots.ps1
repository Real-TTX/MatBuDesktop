# Takes the pictures of docs/images, light and dark, without a path or a name of the computer that takes them.
# -Keep: a folder that gets the pictures of every page.
param([string]$Letter = 'E', [string]$Keep)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot; $work = Join-Path ([IO.Path]::GetTempPath()) "matbu-client-shots-$PID"
if (Test-Path "${Letter}:\") { throw "The letter $Letter is in use; give a free one." }
$env:MATBU_COMPUTER_NAME = 'Annas-Laptop'; $env:MATBU_SHOTS_DATA = "${Letter}:\"
try {
    foreach ($theme in 'light', 'dark') {
        $data = New-Item -ItemType Directory "$work\$theme"
        subst "${Letter}:" $data.FullName
        $env:MATBU_SHOTS = "$work\shots-$theme"; $env:MATBU_SHOTS_THEME = $theme
        dotnet test "$root\tests\MatBuDesktop.Tests" -c Release --nologo -v q --blame-hang-timeout 60s -p:Channel=release -p:BuildNumber=1 --filter 'DisplayName~Connect_choose_back_up_and_restore|DisplayName~Encrypt_a_drive'
        subst "${Letter}:" /D
        if ($LASTEXITCODE) { throw 'The way through the window has failed.' }
        New-Item -ItemType Directory -Force "$root\docs\images" | Out-Null
        foreach ($pair in @{ '0-target' = 'target'; '3-folders' = 'folders'; '12-two' = 'overview'; '12-targets' = 'targets'; '8-settings' = 'settings'; '5-restore' = 'restore' }.GetEnumerator()) { Copy-Item "$($env:MATBU_SHOTS)\de-$($pair.Key).png" "$root\docs\images\$($pair.Value)-$theme.png" }
        if ($Keep) { Copy-Item $env:MATBU_SHOTS $Keep -Recurse -Force }
    }
}
finally {
    if (Test-Path "${Letter}:\") { subst "${Letter}:" /D }
    'MATBU_COMPUTER_NAME', 'MATBU_SHOTS_DATA', 'MATBU_SHOTS', 'MATBU_SHOTS_THEME' | ForEach-Object { Remove-Item "env:$_" -ErrorAction SilentlyContinue }
    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
}
