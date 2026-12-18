param([Parameter(Mandatory)] [string] $Python, [Parameter(Mandatory)] [string] $OutRoot, [int] $HoldSec = 20)
# R-07 matrix: run the layer combinations one after another (throwaway). About 40 s each.
# Keep this file ASCII-only: Windows PowerShell 5.1 reads BOM-less files as ANSI.
$nc = Join-Path $PSScriptRoot 'netcheck.ps1'
$cold = Join-Path $OutRoot 'base-cold\profile'
$runs = @(
  @{ Name = 'base-warm';  Extra = @('-ProfileDir', $cold) },
  @{ Name = 'args';       Extra = @('-Cold', '-Harden', 'args') },
  @{ Name = 'settings';   Extra = @('-Cold', '-Harden', 'settings') },
  @{ Name = 'filter';     Extra = @('-Cold', '-Harden', 'filter') },
  @{ Name = 'csp';        Extra = @('-Cold', '-Page', 'probe-csp.html') },
  @{ Name = 'all';        Extra = @('-Cold', '-Harden', 'all') },
  @{ Name = 'all-csp';    Extra = @('-Cold', '-Harden', 'all', '-Page', 'probe-csp.html') }
)
foreach ($r in $runs) {
  $a = @('-NoProfile', '-File', $nc, '-Name', $r.Name, '-Python', $Python, '-OutRoot', $OutRoot, '-HoldSec', $HoldSec) + $r.Extra
  & powershell @a
}
