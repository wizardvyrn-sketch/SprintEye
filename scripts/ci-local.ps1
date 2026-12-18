# Run the same steps as .github/workflows/ci.yml on this Windows host (R-17). ASCII only (Windows PowerShell 5.1 reads BOM-less files as ANSI).
# usage: powershell -NoProfile -File scripts\ci-local.ps1 -Python <python.exe with jsonschema> [-Only portable|windows|statescope]
param(
  [Parameter(Mandatory)] [string] $Python,
  [ValidateSet('all', 'portable', 'windows', 'statescope')] [string] $Only = 'all',
  [string] $Work = (Join-Path $env:TEMP 'traceloop-ci-local')
)
$ErrorActionPreference = 'Continue'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
# Windows PowerShell blocks npm.ps1 when the execution policy forbids scripts (seen 2026-12-13): call npm.cmd instead
if ($env:OS -eq 'Windows_NT') { function npm { & npm.cmd @args } }
if (Test-Path $Work) { Remove-Item -Recurse -Force $Work }
New-Item -ItemType Directory -Force $Work | Out-Null
$results = New-Object System.Collections.Generic.List[object]

function Step([string] $name, [scriptblock] $body, [int[]] $okCodes = @(0)) {
  $sw = [Diagnostics.Stopwatch]::StartNew()
  $log = Join-Path $Work (($name -replace '[^A-Za-z0-9]+', '_') + '.log')
  & $body *> $log
  $code = $LASTEXITCODE
  if ($null -eq $code) { $code = 0 }
  $status = if ($code -eq 0) { 'PASS' } elseif ($okCodes -contains $code) { 'SKIP' } else { 'FAIL' }
  $results.Add([pscustomobject]@{ step = $name; status = $status; code = $code; sec = [math]::Round($sw.Elapsed.TotalSeconds, 1) })
  "{0,-6} {1,-58} exit={2} {3}s" -f $status, $name, $code, [math]::Round($sw.Elapsed.TotalSeconds, 1)
  if ($status -eq 'FAIL') { Get-Content $log -Tail 15 | ForEach-Object { "       | $_" } }
}

if ($Only -in 'all', 'portable') {
  "== portable (the Linux job's steps, run here on Windows)"
  Step 'ledger sample passes the schema' { & $Python prototype/ledger-schema-check/validate_ledger.py samples/ledger-focuscoach }
  Step 'product code tests (src)' { dotnet test src/TraceLoop.Tests -c Release --nologo }
  Step 'bridge contract tests' { dotnet run -c Release --project prototype/bridge-core -- test }
  Step 'generated TypeScript types are up to date' {
    $tmp = Join-Path $Work 'gen.ts'
    dotnet run -c Release --project prototype/bridge-core -- gen-ts --out $tmp
    if ($LASTEXITCODE -ne 0) { return }
    $a = (Get-Content $tmp -Raw) -replace "`r`n", "`n"; $b = (Get-Content prototype/window-spike/ui/src/contract.generated.ts -Raw) -replace "`r`n", "`n"
    if ($a -ne $b) { Write-Output 'contract.generated.ts is stale'; cmd /c exit 1 } else { cmd /c exit 0 }
  }
  Step 'ui client tests' { Push-Location prototype/window-spike/ui; npm test; $c = $LASTEXITCODE; Pop-Location; cmd /c exit $c }
  Step 'ui type checks' { Push-Location prototype/window-spike/ui; npm run typecheck; $c = $LASTEXITCODE; Pop-Location; cmd /c exit $c }
  Step 'ui build' { Push-Location prototype/window-spike/ui; npm run build; $c = $LASTEXITCODE; Pop-Location; cmd /c exit $c }
  Step 'analyzer golden' { dotnet build -c Release src/TraceLoop.Cli; if ($LASTEXITCODE -ne 0) { return }; & $Python samples/csharp-mini/check.py --jsonschema }
}
if ($Only -in 'all', 'windows') {
  "== windows (the Windows job's steps)"
  Step 'build the window host' { dotnet build -c Release prototype/window-spike }
  Step 'product ui build' { Push-Location src/TraceLoop.App/ui; npm run build; $c = $LASTEXITCODE; Pop-Location; cmd /c exit $c }
  Step 'product window self-test' { dotnet build -c Release src/TraceLoop.App; if ($LASTEXITCODE -ne 0) { return }; dotnet src/TraceLoop.App/bin/Release/net10.0-windows/TraceLoop.dll selftest --repo (Get-Location).Path --timeout-ms 90000 } @(3, 4)
  Step 'ledger write rules' { dotnet run -c Release --project prototype/ledger-write-spike -- (Join-Path $Work 'ledger-write') }
  $dll = 'prototype/window-spike/bin/Release/net10.0-windows/window-spike.dll'
  Step 'window self-test (wwwroot)' { dotnet $dll selftest --www wwwroot --timeout-ms 90000 } @(3, 4)
  Step 'window self-test (wwwroot-react)' { dotnet $dll selftest --www wwwroot-react --timeout-ms 90000 } @(3, 4)
}
if ($Only -eq 'statescope') {
  # opt-in only (not part of 'all'): it drives a visible window through UI Automation, so the PC must be left alone
  "== statescope (outside check of the window; set STATESCOPE_HOME)"
  Step 'statescope scenarios' { powershell -NoProfile -ExecutionPolicy Bypass -File scripts\statescope-check.ps1 } @(5)
}
"== summary"
$results | Format-Table -AutoSize | Out-String
$failed = @($results | Where-Object { $_.status -eq 'FAIL' }).Count
"failed: $failed  skipped: $(@($results | Where-Object { $_.status -eq 'SKIP' }).Count)  logs: $Work"
exit $(if ($failed -gt 0) { 1 } else { 0 })
