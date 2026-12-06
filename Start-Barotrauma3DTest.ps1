[CmdletBinding()]
param(
    [string] $BarotraumaDirectory = 'A:\SteamLibrary\steamapps\common\Barotrauma',
    [switch] $Campaign,
    [switch] $R29,
    [switch] $Mule,
    [switch] $Beacon,
    # Testing only: a generated 60 m corridor (ModFiles\TestSubs\TestCorridor.sub) with lamps, ladders, props, items and crew.
    [switch] $Corridor,
    # Sandbox on any installed submarine by name (for example Orca or Azimuth); overrides -R29, -Mule and -Corridor.
    [ValidatePattern('^[A-Za-z0-9 _-]{1,64}$')]
    [string] $Submarine,
    # Force the sandbox level into one biome. Difficulty follows the biome unless -Difficulty is given.
    [ValidateSet('Random', 'ColdCaverns', 'EuropanRidge', 'TheAphoticPlateau', 'TheGreatSea', 'HydrothermalWastes', 'EndZone')]
    [string] $Biome = 'Random',
    # Level seed; the default 'abcd' keeps layouts repeatable. Use another value for a different map in the same biome.
    [ValidatePattern('^[A-Za-z0-9]{1,32}$')]
    [string] $Seed = 'abcd',
    [ValidateRange(0, 100)]
    [Nullable[double]] $Difficulty = $null
)

$ErrorActionPreference = 'Stop'
if ($Campaign -and $R29) { throw 'Choose either the campaign menu or the R-29 sandbox.' }
if ($Mule -and ($Campaign -or $R29)) { throw 'Choose only one of the campaign menu, the R-29 sandbox, or the Mule sandbox.' }
if ($Campaign -and $Beacon) { throw 'The beacon station test is a sandbox; drop -Campaign.' }
if ($Corridor -and ($Campaign -or $R29 -or $Mule)) { throw 'Choose only one of the campaign menu, the R-29, the Mule, or the test corridor.' }
if ($Campaign -and ($Biome -ne 'Random' -or $Seed -ne 'abcd' -or $null -ne $Difficulty)) {
    throw 'The campaign picks its own levels; -Biome, -Seed and -Difficulty apply to the sandbox only.'
}
$game = (Resolve-Path -LiteralPath $BarotraumaDirectory).ProviderPath
$stage = Join-Path $PSScriptRoot 'build\test-game'
$project = Join-Path $PSScriptRoot 'ModFiles\TestLauncher\Barotrauma3D.TestLauncher.csproj'
$pluginOutput = Join-Path $PSScriptRoot 'build\test-launcher'

$gamePrefix = $game.TrimEnd('\') + '\'
$stagePrefix = $stage.TrimEnd('\') + '\'
if ($stagePrefix.StartsWith($gamePrefix, [StringComparison]::OrdinalIgnoreCase) -or
    $gamePrefix.StartsWith($stagePrefix, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'The Steam source directory and the workspace test copy must be separate.'
}

foreach ($requiredFile in @('Barotrauma.exe', 'Barotrauma.dll', '0Harmony.dll', 'Content\ContentPackages\Vanilla.xml')) {
    if (-not (Test-Path -LiteralPath (Join-Path $game $requiredFile) -PathType Leaf)) {
        throw "Missing '$requiredFile' in $game. Select the Barotrauma installation that supplies Harmony."
    }
}

if (Get-Process -Name Barotrauma -ErrorAction SilentlyContinue) {
    throw 'Close the running Barotrauma instance before launching the sandbox.'
}

dotnet build $project --configuration Release --output $pluginOutput "-p:BarotraumaDirectory=$game"
if ($LASTEXITCODE -ne 0) {
    throw "The test hook build failed (exit code $LASTEXITCODE)."
}

function Copy-GameFiles([string] $Source, [string] $Destination, [string[]] $Options) {
    robocopy $Source $Destination @Options /R:1 /W:1 /XJ /NFL /NDL /NJH /NJS /NP
    if ($LASTEXITCODE -ge 8) {
        throw "Copying $Source failed (robocopy exit code $LASTEXITCODE)."
    }
}

Write-Host "Staging Barotrauma at $stage"
Copy-GameFiles $game $stage @('/XF', 'config_player.xml', 'barotrauma3d-test.log', 'crashreport*.log')
Copy-GameFiles (Join-Path $game 'Content') (Join-Path $stage 'Content') @('/E')
Copy-GameFiles (Join-Path $game 'Data') (Join-Path $stage 'Data') @('/E', '/XD', 'Saves', 'Mods')
if (Test-Path -LiteralPath (Join-Path $game 'x64') -PathType Container) {
    Copy-GameFiles (Join-Path $game 'x64') (Join-Path $stage 'x64') @('/E')
}

if ($Corridor) {
    # The sandbox starts a stock sub by name, so the corridor joins the staged copy of the vanilla package.
    # The next launch's robocopy restores the stock Vanilla.xml, which differs from this one.
    $corridorSub = Join-Path $PSScriptRoot 'ModFiles\TestSubs\TestCorridor.sub'
    if (-not (Test-Path -LiteralPath $corridorSub -PathType Leaf)) { throw "Missing $corridorSub. Run python Tools\make_test_corridor.py." }
    Copy-Item -LiteralPath $corridorSub -Destination (Join-Path $stage 'Content\Submarines\TestCorridor.sub') -Force
    $vanillaPath = Join-Path $stage 'Content\ContentPackages\Vanilla.xml'
    $vanilla = [IO.File]::ReadAllText($vanillaPath)
    if ($vanilla -notmatch 'TestCorridor\.sub') {
        $line = '  <Submarine file="Content/Submarines/TestCorridor.sub" />'
        $vanilla = $vanilla -replace '(\s*<Submarine file="Content/Submarines/Azimuth\.sub" />)', ("`r`n$line" + '$1')
        if ($vanilla -notmatch 'TestCorridor\.sub') { throw 'Could not register the test corridor in the staged Vanilla.xml.' }
        [IO.File]::WriteAllText($vanillaPath, $vanilla)
    }
}

$saveDirectory = Join-Path $stage 'Data\Saves'
New-Item -ItemType Directory -Path $saveDirectory -Force | Out-Null
$configPath = Join-Path $stage 'config_player.xml'
$config = [System.Xml.XmlDocument]::new()
if (Test-Path -LiteralPath (Join-Path $game 'config_player.xml')) {
    $config.Load((Join-Path $game 'config_player.xml'))
} else {
    $config.LoadXml('<config><graphicssettings /><contentpackages><corepackage path="Content/ContentPackages/Vanilla.xml" /><regularpackages /></contentpackages></config>')
}

$config.DocumentElement.SetAttribute('savepath', $saveDirectory)
$config.DocumentElement.SetAttribute('pauseonfocuslost', 'false')
$graphics = $config.SelectSingleNode('/config/graphicssettings')
$graphics.SetAttribute('displaymode', 'Windowed')
$graphics.SetAttribute('width', '1280')
$graphics.SetAttribute('height', '720')
# Barotrauma 1.15 added Scroll up/down binds on the mouse wheel and warns at every start when fire mode still uses it.
# The sandbox copy takes the new defaults (M/N); the player's own config is left alone.
$keyMapping = $config.SelectSingleNode('/config/keymapping')
if ($null -ne $keyMapping) {
    foreach ($pair in @(@('NextFireMode', 'MouseWheelUp', 'M'), @('PreviousFireMode', 'MouseWheelDown', 'N'))) {
        if ($keyMapping.GetAttribute($pair[0]) -eq $pair[1]) { $keyMapping.SetAttribute($pair[0], $pair[2]) }
    }
}
$regularPackages = $config.SelectSingleNode('/config/contentpackages/regularpackages')
if ($null -ne $regularPackages) { $regularPackages.RemoveAll() }
$corePackage = $config.SelectSingleNode('/config/contentpackages/corepackage')
if ($null -ne $corePackage) { $corePackage.SetAttribute('path', 'Content/ContentPackages/Vanilla.xml') }
$config.Save($configPath)

$readyMarker = Join-Path $stage 'debug-console\ready.txt'
if (Test-Path -LiteralPath $readyMarker -PathType Leaf) {
    [IO.File]::Delete($readyMarker)
}
$start = [System.Diagnostics.ProcessStartInfo]::new()
$start.FileName = Join-Path $stage 'Barotrauma.exe'
$start.WorkingDirectory = $stage
$start.Arguments = '--barotrauma3d-test -skipintro'
if ($Campaign) { $start.Arguments += ' --barotrauma3d-campaign' }
if ($R29) { $start.Arguments += ' --barotrauma3d-r29' }
if ($Mule) { $start.Arguments += ' --barotrauma3d-mule' }
if ($Beacon) { $start.Arguments += ' --barotrauma3d-beacon' }
if ($Corridor) { $start.Arguments += ' --barotrauma3d-corridor' }
if ($Submarine) { $start.Arguments += " `"--barotrauma3d-sub=$Submarine`"" }
if ($Biome -ne 'Random') { $start.Arguments += " --barotrauma3d-biome=$($Biome.ToLowerInvariant())" }
if ($Seed -ne 'abcd') { $start.Arguments += " --barotrauma3d-seed=$Seed" }
if ($null -ne $Difficulty) { $start.Arguments += " --barotrauma3d-difficulty=$([string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0}', $Difficulty))" }
$start.UseShellExecute = $false
$start.EnvironmentVariables['DOTNET_STARTUP_HOOKS'] = Join-Path $pluginOutput 'Barotrauma3D.TestLauncher.dll'
$process = [System.Diagnostics.Process]::Start($start)
Write-Host "Started windowed Barotrauma (PID $($process.Id))."
Write-Host "Test log: $(Join-Path $stage 'barotrauma3d-test.log')"
