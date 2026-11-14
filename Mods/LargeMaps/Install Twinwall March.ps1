param([string]$Profile = (Join-Path $env:USERPROFILE 'AppData/LocalLow/Firefly Studios/Stronghold Crusader Definitive Edition'))
$ErrorActionPreference = 'Stop'
$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'manifest.json') -Raw | ConvertFrom-Json
$pending = @()
foreach ($entry in $manifest.PSObject.Properties) {
    $name = $entry.Name
    if ($name -notmatch '^(Maps/[^/]+\.map|CustomLords/[^/]+/[^/]+\.(lordjson|aivjson|png))$' -or
        $name -match '(^|/)\.\.?(/|$)|[:\\]') { throw "Unexpected package path: $name" }
    $src = Join-Path (Join-Path $PSScriptRoot 'profile') $name
    $dst = Join-Path $Profile $name
    if ((Get-FileHash -LiteralPath $src).Hash -ne $entry.Value) { throw "Damaged package file: $name" }
    if (Test-Path -LiteralPath $dst) {
        if ((Get-FileHash -LiteralPath $dst).Hash -eq $entry.Value) { continue }
        throw "Existing file differs; move or back it up before installing: $dst"
    }
    $pending += [pscustomobject]@{Source=$src; Destination=$dst}
}
foreach ($file in $pending) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($file.Destination)) | Out-Null
    [IO.File]::Copy($file.Source,$file.Destination,$false)
}
Write-Host 'Installed Twinwall March. Reopen Crusader and choose the user map in Multiplayer.'
