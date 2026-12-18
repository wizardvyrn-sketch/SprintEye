# Run the StateScope definitions (statescope/) against the Release window: build UI and window, start an agent, run, stop the agent.
# ASCII only (Windows PowerShell 5.1 reads BOM-less files as ANSI).
# usage: powershell -NoProfile -ExecutionPolicy Bypass -File scripts\statescope-check.ps1 [-StateScope <dir>] [-Scenario <id>] [-SkipBuild]
#   -StateScope is the folder with host\ and agent\ (bin\ of a distribution) or the distribution folder above it.
#   It defaults to $env:STATESCOPE_HOME.
# exit: 0 pass / 1 build or setup failed / 2 StateScope reported something other than pass / 5 StateScope not found (skip)
param(
  [string] $StateScope = $env:STATESCOPE_HOME,
  [string] $Scenario,
  [switch] $SkipBuild
)
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
$defs = Join-Path $root 'statescope'
$port = 7730
$pipe = 'statescope-probe-traceloop'

if (-not $StateScope) { Write-Output 'SKIP: StateScope is not given. Pass -StateScope <dir> or set STATESCOPE_HOME (needs 1.61A or later: cr-triage uses a check step).'; exit 5 }
# a distribution (deploy\out\StateScope-<version>-win-x64) keeps host\ and agent\ under bin\ (0.83C: accept that folder too)
if (-not (Test-Path (Join-Path $StateScope 'host')) -and (Test-Path (Join-Path $StateScope 'bin\host'))) { $StateScope = Join-Path $StateScope 'bin' }
$hostExe = Join-Path $StateScope 'host\statescope.exe'
$agentExe = Join-Path $StateScope 'agent\StateScope.Agent.exe'
foreach ($f in $hostExe, $agentExe) { if (-not (Test-Path $f)) { Write-Output "SKIP: not found: $f"; exit 5 } }
Write-Output "StateScope: $StateScope"

if (-not $SkipBuild) {
  # a stale ui/dist gives an old window that still passes (0.73B), so build both here and stop on failure
  Push-Location (Join-Path $root 'src\TraceLoop.App\ui'); npm.cmd run build; $c = $LASTEXITCODE; Pop-Location
  if ($c -ne 0) { Write-Output 'FAIL: ui build'; exit 1 }
  dotnet build -c Release (Join-Path $root 'src\TraceLoop.App') --nologo
  if ($LASTEXITCODE -ne 0) { Write-Output 'FAIL: window build'; exit 1 }
  # 0.83A: the scenario checks (StateScope 1.61A, commands in statescope\system.yaml) run trace.dll check on the demo ledger
  dotnet build -c Release (Join-Path $root 'src\TraceLoop.Cli') --nologo
  if ($LASTEXITCODE -ne 0) { Write-Output 'FAIL: CLI build'; exit 1 }
}

# another agent on the port would answer instead of ours, with its own token: stop here, not half way through
if (Get-NetTCPConnection -LocalPort $port -State Listen -ErrorAction SilentlyContinue) { Write-Output "FAIL: port $port is already in use (another StateScope agent?). Stop it and retry."; exit 1 }

$token = Join-Path $defs 'secrets\agent.token'
if (-not (Test-Path $token)) {
  New-Item -ItemType Directory -Force (Split-Path -Parent $token) | Out-Null
  & $hostExe token new $token
  if (-not (Test-Path $token)) { Write-Output 'FAIL: could not create the agent token'; exit 1 }
}

Write-Output 'StateScope reads and operates the window through UI Automation. Do not touch the PC until it ends.'
$agent = Start-Process -FilePath $agentExe -ArgumentList "--token-file `"$token`" --port $port --probe-pipe $pipe --no-tray" -PassThru -WindowStyle Hidden
try {
  & $hostExe validate $defs
  if ($LASTEXITCODE -ne 0) { Write-Output 'FAIL: the definitions are not valid'; exit 1 }
  if ($Scenario) { & $hostExe run $defs --scenario $Scenario } else { & $hostExe run $defs }
  $code = $LASTEXITCODE
}
finally {
  if ($agent -and -not $agent.HasExited) { Stop-Process -Id $agent.Id -Force -Confirm:$false }
}
if ($code -ne 0) { Write-Output "FAIL: StateScope exit $code (evidence under $defs\runs)"; exit 2 }
exit 0
