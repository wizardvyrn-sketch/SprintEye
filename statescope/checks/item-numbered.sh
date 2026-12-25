#!/bin/sh
# The sh version of item-numbered.ps1 (0.91A, system.web.yaml): the item that the triage tab numbered is in the CR's YAML.
# Prints True or False on the last line; a missing file prints neither, so the check is undecided (aborted).
file="$DEMO_LEDGER/changes/${ITEM%%-*}.yml"
[ -r "$file" ] || { echo "not found: $file" >&2; exit 2; }
if grep -Eq "^[[:space:]]+- id: \"$ITEM\"" "$file"; then echo True; else echo False; fi
