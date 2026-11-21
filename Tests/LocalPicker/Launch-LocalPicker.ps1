param(
    [ValidateSet('Live','Stale','Unregistered')][string]$Case = 'Live'
)

$ErrorActionPreference = 'Stop'
$game = Join-Path $PSScriptRoot 'game'
$profile = Join-Path $PSScriptRoot 'profile'
$exeName = 'Stronghold Crusader Definitive Edition.exe'
if (Get-CimInstance Win32_Process -Filter "Name = '$exeName'") {
    throw 'Crusader is already running. Close it before starting the private fixture.'
}
$run = Join-Path $PSScriptRoot ('Runs/' + $Case + '-' + [Guid]::NewGuid().ToString('N'))
$temp = Join-Path $run 'temp'
New-Item -Path $temp -ItemType Directory -Force | Out-Null

$config = Join-Path $game 'BepInEx/config/FrontierControllers/enabled.tsv'
if ($Case -eq 'Unregistered') {
    '# No custom controller approved for this case.' | Set-Content -LiteralPath $config -Encoding ASCII
} else {
    $descriptor = Join-Path $PSScriptRoot "descriptors/$Case.tsv"
    Copy-Item -LiteralPath $descriptor -Destination $config
}
$info = [System.Diagnostics.ProcessStartInfo]::new()
$info.FileName = Join-Path $game $exeName
$unityLog = Join-Path $run 'Unity.log'
$info.Arguments = '-logFile "' + $unityLog + '" -screen-fullscreen 0 -screen-width 1280 -screen-height 800'
$info.UseShellExecute = $false
$info.WorkingDirectory = $game
$info.EnvironmentVariables['SteamAppId'] = '3024040'
$info.EnvironmentVariables['SteamGameId'] = '3024040'
$info.EnvironmentVariables['RUSH_KEEPER_PICKER_TRACE'] = Join-Path $run 'rush-keeper.tsv'
$info.EnvironmentVariables['FRONTIER_REPLAY_DIR'] = Join-Path $run 'replays'
$info.EnvironmentVariables['CAPTAIN_ADVISER_DIR'] = Join-Path $run 'adviser'
$info.EnvironmentVariables['TEMP'] = $temp
$info.EnvironmentVariables['TMP'] = $temp
$process = [System.Diagnostics.Process]::Start($info)
[ordered]@{
    case = $Case
    pid = $process.Id
    game = $info.FileName
    profile = $profile
    descriptorSha256 = (Get-FileHash -LiteralPath $config).Hash.ToLowerInvariant()
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $run 'launch.json') -Encoding ASCII
Write-Output $run
