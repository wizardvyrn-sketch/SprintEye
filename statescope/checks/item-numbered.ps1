# StateScope check (1.61A, pass: "true") for scenario cr-triage: the development item that the triage tab
# numbered is written in the change request's YAML of the demo ledger (not only shown on the screen).
# The scenario passes the item ID in ITEM and the ledger folder in DEMO_LEDGER (relative to the definitions folder).
# Prints True or False on the last line; an error (file missing) prints neither, so the check is undecided (aborted).
$ErrorActionPreference = 'Stop'
$cr = $env:ITEM.Split('-')[0]
$file = Join-Path (Join-Path $env:DEMO_LEDGER 'changes') "$cr.yml"
$text = [IO.File]::ReadAllText((Resolve-Path $file))
if ($text -match "(?m)^\s+- id: `"$([regex]::Escape($env:ITEM))`"") { 'True' } else { 'False' }
