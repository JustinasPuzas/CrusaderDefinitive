param([string]$Game, [string]$Profile)
$ErrorActionPreference = 'Stop'
$title = 'Stronghold Crusader Definitive Edition'
if (-not $Game) {
    $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam').SteamPath
    $libs = @($steam) + @(Select-String -Path (Join-Path $steam 'steamapps/libraryfolders.vdf') -Pattern '"path"\s+"([^"]+)"' |
        ForEach-Object { $_.Matches[0].Groups[1].Value.Replace('\\','\') })
    $Game = $libs | ForEach-Object { Join-Path $_ "steamapps/common/$title" } |
        Where-Object { Test-Path -LiteralPath (Join-Path $_ "$title.exe") } | Select-Object -First 1
}
if (-not $Game) { throw "Steam installation of $title not found." }
$Game = [IO.Path]::GetFullPath($Game)
if (-not $Profile) { $Profile = Join-Path $env:USERPROFILE "AppData/LocalLow/Firefly Studios/$title" }
$Profile = [IO.Path]::GetFullPath($Profile)
if ((Get-FileHash -LiteralPath (Join-Path $Game "${title}_Data/Plugins/x86_64/CrusaderDE.dll")).Hash -ne
    'fbcb93195fc7efca9bdac5204852efdd76f9818f59a6711750d77c9cef2831e2') { throw 'Six Keeps requires the supported Windows DE 2.8.2 build.' }
if (Get-Process -Name $title -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $Game "$title.exe") }) { throw 'Close Crusader before installing Six Keeps.' }
$manifest = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'manifest.json') | ConvertFrom-Json
$pending = @()
foreach ($entry in $manifest.PSObject.Properties) {
    $area, $relative = $entry.Name.Split('/', 2)
    if ($area -notin 'game','profile' -or $relative -match '(^|/)(\.|\.\.)(/|$)|[:\\]') { throw 'Unexpected file in package.' }
    $root = if ($area -eq 'game') { $Game } else { $Profile }
    $source = Join-Path $PSScriptRoot $entry.Name
    $dest = Join-Path $root $relative
    if ((Get-FileHash -LiteralPath $source).Hash -ne $entry.Value) { throw "Damaged package file $relative" }
    if (Test-Path -LiteralPath $dest) {
        if ((Get-FileHash -LiteralPath $dest).Hash -eq $entry.Value) { continue }
        if ($area -eq 'game' -and $relative -eq 'doorstop_config.ini') {
            $ini = Get-Content -Raw -LiteralPath $dest
            if ($ini -match '(?im)^\s*enabled\s*=\s*true\s*$' -and $ini -match '(?im)^\s*target_assembly\s*=\s*BepInEx[\\/]core[\\/]BepInEx.Preloader.dll\s*$') { continue }
        }
        if ($relative -notlike 'BepInEx/plugins/SixKeepsSteam/*') { throw "Existing file differs. Move or back up this file before installing: $dest" }
    }
    $pending += [PSCustomObject]@{Source=$source; Destination=$dest}
}
foreach ($file in $pending) {
    $dir = Split-Path -Parent $file.Destination
    [IO.Directory]::CreateDirectory($dir) | Out-Null
    $tmp = Join-Path $dir ([Guid]::NewGuid().ToString() + '.tmp')
    try {
        [IO.File]::Copy($file.Source, $tmp)
        if ([IO.File]::Exists($file.Destination)) {
            $backup = $tmp + '.previous'
            [IO.File]::Replace($tmp,$file.Destination,$backup)
            [IO.File]::Delete($backup)
        }
        else { [IO.File]::Move($tmp,$file.Destination) }
    } finally { if ([IO.File]::Exists($tmp)) { [IO.File]::Delete($tmp) } }
}
Write-Host 'Installed Six Keeps Crossing 1600. Open Multiplayer in Steam, host a private Co-op lobby and select the map.'
