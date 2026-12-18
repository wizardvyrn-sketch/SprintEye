# TraceLoop setup for the current user (no administrator rights needed).
# - adds this folder to the user PATH so that "trace" and "TraceLoop" can be run from any folder
# - checks the WebView2 Runtime (needed only for the window)
# ASCII only on purpose (Windows PowerShell 5.1 reads BOM-less files as ANSI).
param([switch] $Remove)
$ErrorActionPreference = 'Stop'
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$cur = [Environment]::GetEnvironmentVariable('Path', 'User')
if ($null -eq $cur) { $cur = '' }
$parts = @($cur -split ';' | Where-Object { $_ -ne '' })
$has = $parts | Where-Object { $_.TrimEnd('\') -ieq $dir.TrimEnd('\') }
if ($Remove) {
  $new = ($parts | Where-Object { $_.TrimEnd('\') -ine $dir.TrimEnd('\') }) -join ';'
  [Environment]::SetEnvironmentVariable('Path', $new, 'User')
  Write-Output "Removed from the user PATH: $dir"
  $old = Join-Path ([Environment]::GetFolderPath('Programs')) 'TraceLoop.lnk'
  if (Test-Path $old) { Remove-Item $old -Force; Write-Output "Removed the Start Menu shortcut: $old" }
  exit 0
}
if (-not $has) {
  [Environment]::SetEnvironmentVariable('Path', (($parts + $dir) -join ';'), 'User')
  Write-Output "Added to the user PATH: $dir"
  Write-Output 'Open a NEW terminal for it to take effect.'
} else {
  Write-Output "Already on the user PATH: $dir"
}
# Start Menu shortcut for the window (current user only). Starting it with no ledger opens the "Get started" workflow.
try {
  $lnk = Join-Path ([Environment]::GetFolderPath('Programs')) 'TraceLoop.lnk'
  $sh = New-Object -ComObject WScript.Shell
  $s = $sh.CreateShortcut($lnk)
  $s.TargetPath = Join-Path $dir 'TraceLoop.exe'
  $s.WorkingDirectory = $dir
  $s.Description = 'TraceLoop'
  $s.Save()
  Write-Output "Start Menu shortcut: $lnk  (search for TraceLoop)"
} catch { Write-Output 'Start Menu shortcut could not be created (not required). Start TraceLoop.exe directly.' }
$wv = @('HKLM:\SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKLM:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}', 'HKCU:\SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}')
$found = $wv | Where-Object { Test-Path $_ }
if ($found) { Write-Output 'WebView2 Runtime: found (the window can be used).' }
else { Write-Output 'WebView2 Runtime: NOT found. "trace" (command line) works without it; the window (TraceLoop.exe) needs it. See TRIAL-GUIDE.md.' }
& (Join-Path $dir 'trace.exe') --version
Write-Output 'Next: read TRIAL-GUIDE.md'
