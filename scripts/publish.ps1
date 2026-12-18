# Build a self-contained distribution (folder + zip) of trace.exe / TraceLoop.exe for the work PC (Windows x64).
# No .NET runtime is needed on the target PC. WebView2 Runtime (standard on Windows 11) is needed for the window only.
# ASCII only on purpose: Windows PowerShell 5.1 reads BOM-less files as ANSI.
# usage: powershell -NoProfile -File scripts\publish.ps1 [-Out dist] [-SkipUi] [-NoZip] [-NoSmoke]
param(
  [string] $Out = 'dist',
  [switch] $SkipUi,
  [switch] $NoZip,
  [switch] $NoSmoke,
  [switch] $Manual   # also build the illustrated manual (TraceLoop.exe shots + python scripts/build-manual.py) and put TraceLoop-manual.html in the package
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Set-Location $root
# Windows PowerShell blocks npm.ps1 when the execution policy forbids scripts (seen 2026-12-13): call npm.cmd instead
if ($env:OS -eq 'Windows_NT') { function npm { & npm.cmd @args } }

$props = Get-Content (Join-Path $root 'src/Directory.Build.props') -Raw
if ($props -notmatch '<DisplayVersion>([^<]+)</DisplayVersion>') { throw 'DisplayVersion not found in src/Directory.Build.props' }
$ver = $Matches[1]
$name = "TraceLoop-$ver-win-x64"
$outDir = Join-Path $root $Out
$stage = Join-Path $outDir $name
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $stage | Out-Null

function Check([string] $what) { if ($LASTEXITCODE -ne 0) { throw "failed: $what (exit $LASTEXITCODE)" } }

if (-not $SkipUi) {
  Write-Output '== ui: npm ci + build'
  Push-Location (Join-Path $root 'src/TraceLoop.App/ui')
  try { npm ci; Check 'npm ci'; npm run build; Check 'npm run build' } finally { Pop-Location }
}
if (-not (Test-Path (Join-Path $root 'src/TraceLoop.App/ui/dist/index.html'))) { throw 'ui/dist is missing (run without -SkipUi)' }

# Debug symbols off: they embed build-machine paths. English resources only: Roslyn ships many satellite folders.
$common = @('-c', 'Release', '-r', 'win-x64', '--self-contained', 'true', '-p:DebugType=none', '-p:DebugSymbols=false', '-p:SatelliteResourceLanguages=en', '-o', $stage)
Write-Output '== publish: trace (CLI)'
dotnet publish (Join-Path $root 'src/TraceLoop.Cli') @common --nologo -v q
Check 'publish CLI'
Write-Output '== publish: TraceLoop (window)'
dotnet publish (Join-Path $root 'src/TraceLoop.App') @common --nologo -v q
Check 'publish window'

Write-Output '== assemble'
$tpl = Join-Path $stage 'templates'
New-Item -ItemType Directory -Force $tpl | Out-Null
Copy-Item (Join-Path $root 'docs/templates/*.md') $tpl
New-Item -ItemType Directory -Force (Join-Path $stage 'samples') | Out-Null
Copy-Item (Join-Path $root 'samples/import/example-import.yml') (Join-Path $stage 'samples')
Copy-Item (Join-Path $root 'docs/trial/TRIAL-GUIDE.md') $stage
Copy-Item (Join-Path $root 'docs/trial/TRIAL-PLAN.md') $stage
Copy-Item (Join-Path $root 'docs/trial/TRIAL-LOG.md') $stage
Copy-Item (Join-Path $root 'scripts/package/setup.ps1') $stage
Copy-Item (Join-Path $root 'scripts/package/setup.cmd') $stage

if ($Manual) {
  Write-Output '== manual (screens captured off-screen by the published TraceLoop.exe)'
  $shots = Join-Path $outDir 'shots'
  if (Test-Path $shots) { Remove-Item -Recurse -Force $shots }   # our own output folder only
  & (Join-Path $stage 'TraceLoop.exe') shots --out $shots --repo $root | Out-Null
  Check 'TraceLoop.exe shots'
  $py = if (Get-Command python -ErrorAction SilentlyContinue) { 'python' } else { 'py' }
  $env:PYTHONUTF8 = '1'
  & $py (Join-Path $root 'scripts/build-manual.py') --shots $shots --out (Join-Path $stage 'TraceLoop-manual.html')
  Check 'build-manual.py'
}

$files = Get-ChildItem $stage -Recurse -File
$exe = @('trace.exe', 'TraceLoop.exe') | ForEach-Object { $h = (Get-FileHash (Join-Path $stage $_) -Algorithm SHA256).Hash.ToLowerInvariant(); "$_  sha256:$h" }
$manifest = @("TraceLoop $ver (win-x64, self-contained)", "built: $((Get-Date).ToString('yyyy-MM-dd HH:mm'))", "files: $($files.Count)") + $exe
Set-Content -Path (Join-Path $stage 'MANIFEST.txt') -Value $manifest -Encoding Ascii

if (-not $NoSmoke) {
  Write-Output '== smoke (published exe, temp ledger)'
  $tmp = Join-Path ([IO.Path]::GetTempPath()) ('traceloop-smoke-' + [Guid]::NewGuid().ToString('N').Substring(0, 8))
  New-Item -ItemType Directory -Force $tmp | Out-Null
  $env:TRACELOOP_LOG_DIR = Join-Path $tmp 'logs'
  try {
    $src = Join-Path $root 'samples/csharp-mini/v1'
    $led = Join-Path $tmp 'ledger'
    & (Join-Path $stage 'trace.exe') --version; Check 'trace --version'
    & (Join-Path $stage 'trace.exe') init --system SmokeApp --root "mini=$src" --ledger $led | Out-Null; Check 'trace init'
    $o = & (Join-Path $stage 'trace.exe') import (Join-Path $stage 'samples/example-import.yml') --check --ledger $led; Check 'trace import --check'; $o | Select-Object -Last 1
    $o = & (Join-Path $stage 'trace.exe') import (Join-Path $stage 'samples/example-import.yml') --ledger $led; Check 'trace import'; $o | Select-Object -First 1
    $o = & (Join-Path $stage 'trace.exe') check --ledger $led; Check 'trace check'; $o | Select-Object -Last 1
    $p = & (Join-Path $stage 'trace.exe') prompt generate --ledger $led
    if (($p -join "`n") -notmatch 'traceloop-import/1') { throw 'trace prompt did not embed the format (templates missing from the build)' }
    $saved = Join-Path $tmp 'prompt.txt'
    & (Join-Path $stage 'trace.exe') prompt generate --ledger $led --save $saved | Out-Null; Check 'trace prompt --save'
    $txt = [Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($saved))
    $marker = [string]::new([char[]](0x4F5C, 0x6210))   # the two kanji "sakusei" (create): proves UTF-8 survived without mojibake
    if ($txt -notlike "*$marker*") { throw 'saved prompt is not valid UTF-8 Japanese text' }
    & (Join-Path $stage 'trace.exe') report --out (Join-Path $tmp 'out') --ledger $led | Out-Null; Check 'trace report'
    if (-not ((Get-ChildItem (Join-Path $tmp 'out') -Filter *.html) -and (Get-ChildItem (Join-Path $tmp 'out') -Filter *.md))) { throw 'report files missing' }
    Write-Output 'smoke ok'
  } finally { Remove-Item Env:TRACELOOP_LOG_DIR -ErrorAction SilentlyContinue; Remove-Item -Recurse -Force $tmp -ErrorAction SilentlyContinue }
}

if (-not $NoZip) {
  Add-Type -AssemblyName System.IO.Compression.FileSystem
  $zip = Join-Path $outDir "$name.zip"
  if (Test-Path $zip) { Remove-Item -Force $zip }
  [IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)
  $sha = (Get-FileHash $zip -Algorithm SHA256).Hash.ToLowerInvariant()
  Set-Content -Path ($zip + '.sha256') -Value "$sha  $name.zip" -Encoding Ascii
  Write-Output ("zip: {0} ({1:N1} MB) sha256:{2}" -f $zip, ((Get-Item $zip).Length / 1MB), $sha)
}
Write-Output "folder: $stage"
