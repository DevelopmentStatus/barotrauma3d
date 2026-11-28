[CmdletBinding()]
param(
    [Parameter(Mandatory, Position = 0)]
    [string] $Command
)

$ErrorActionPreference = 'Stop'
if ([string]::IsNullOrWhiteSpace($Command) -or $Command -match '[\r\n\x00]' -or
    [Text.Encoding]::UTF8.GetByteCount($Command) -gt 4096) {
    throw 'Supply one nonempty Barotrauma console command of at most 4096 UTF-8 bytes.'
}

$root = Join-Path $PSScriptRoot 'build\test-game\debug-console'
$ready = Join-Path $root 'ready.txt'
if (-not (Test-Path -LiteralPath $ready -PathType Leaf)) {
    throw 'The debug console is not ready. Start the Barotrauma 3D launcher and wait for it to load.'
}

$session = [IO.File]::ReadAllText($ready).Trim()
if ($session -notmatch '^[0-9a-f]{32}$') { throw 'The debug console marker is invalid.' }
$request = Join-Path (Join-Path $root $session) ([guid]::NewGuid().ToString('N'))
[IO.File]::WriteAllText("$request.tmp", $Command)
[IO.File]::Move("$request.tmp", "$request.command")

$deadline = [DateTime]::UtcNow.AddSeconds(10)
do {
    if (Test-Path -LiteralPath "$request.result" -PathType Leaf) {
        Get-Content -LiteralPath "$request.result" -Encoding UTF8
        [IO.File]::Delete("$request.result")
        return
    }
    Start-Sleep -Milliseconds 100
} while ([DateTime]::UtcNow -lt $deadline)

[IO.File]::Delete("$request.command")
throw 'The game did not acknowledge the command in 10 seconds. The command may have started.'
