param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][string]$FixedPlugin,
    [Parameter(Mandatory)][string]$Output
)
$ErrorActionPreference = 'Stop'
$Stage = (Resolve-Path -LiteralPath $Stage).Path
$FixedPlugin = (Resolve-Path -LiteralPath $FixedPlugin).Path
$Output = [IO.Path]::GetFullPath($Output)
if ($Output.StartsWith($Stage + '\', [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $Output)) {
    throw 'Use a new output directory outside the frozen stage.'
}
New-Item -Path $Output -ItemType Directory | Out-Null

$game = Join-Path $Stage 'game'
$managed = Join-Path $game 'Stronghold Crusader Definitive Edition_Data/Managed'
$core = Join-Path $game 'BepInEx/core'
$probeManaged = Join-Path $Output 'Managed'
Copy-Item -LiteralPath $managed -Destination $probeManaged -Recurse
[Reflection.Assembly]::LoadFrom((Join-Path $Stage 'stage-tools/Mono.Cecil.dll')) | Out-Null
$resolver = [Mono.Cecil.DefaultAssemblyResolver]::new()
$resolver.AddSearchDirectory($managed)
$reader = [Mono.Cecil.ReaderParameters]::new()
$reader.AssemblyResolver = $resolver
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Join-Path $managed 'Assembly-CSharp.dll'), $reader)
try {
    # The actual lobby and picker fields remain callable in a managed probe.
    # Only skip creation of Noesis brushes in the disposable frontend type.
    $front = $assembly.MainModule.Types | Where-Object FullName -eq 'CrusaderDE.FRONT_Multiplayer'
    $initializer = $front.Methods | Where-Object Name -eq '.cctor'
    if (@($initializer).Count -ne 1 -or -not ($initializer.Body.Instructions.Operand -match 'Noesis.SolidColorBrush')) {
        throw 'The expected frontend graphics initializer changed.'
    }
    $initializer.Body.Instructions.Clear()
    $initializer.Body.GetILProcessor().Emit([Mono.Cecil.Cil.OpCodes]::Ret)
    $assembly.Write((Join-Path $probeManaged 'Assembly-CSharp.dll'))
} finally {
    $assembly.Dispose()
    $resolver.Dispose()
}

$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
$probe = Join-Path $Output 'ManagedPickerIdentityProbe.exe'
$refs = 'Assembly-CSharp.dll','UnityEngine.CoreModule.dll','com.rlabrecque.steamworks.net.dll','Noesis.NoesisGUI.dll' |
    ForEach-Object { '/r:' + (Join-Path $managed $_) }
& $csc /nologo /platform:x64 "/out:$probe" @refs (Join-Path $PSScriptRoot 'ManagedPickerIdentityProbe.cs')
if ($LASTEXITCODE -ne 0) { throw 'Managed picker identity probe did not compile.' }
foreach ($case in 'baseline','fixed') {
    $prefix = Join-Path $Output "$case/BepInEx"
    $plugin = New-Item -Path (Join-Path $prefix 'plugins/CaptainDuel') -ItemType Directory -Force
    $config = New-Item -Path (Join-Path $prefix 'config/FrontierControllers') -ItemType Directory -Force
    $source = if ($case -eq 'fixed') { $FixedPlugin } else { Join-Path $game 'BepInEx/plugins/CaptainDuel/CaptainDuel.dll' }
    $copy = Join-Path $plugin.FullName 'CaptainDuel.dll'
    Copy-Item -LiteralPath $source -Destination $copy
    Copy-Item -LiteralPath (Join-Path $game 'BepInEx/config/FrontierControllers/sample.rush-keeper.dll') -Destination $config.FullName
    Copy-Item -LiteralPath (Join-Path $Stage 'descriptors/Live.tsv') -Destination (Join-Path $config.FullName 'enabled.tsv')
    $mode = if ($case -eq 'baseline') { @('observe') } else { @() }
    & $probe $probeManaged $core $copy @mode 2>&1 | Tee-Object -FilePath (Join-Path $Output "$case.log")
    if ($LASTEXITCODE -ne 0) { throw "Managed picker identity probe failed for $case." }
}
