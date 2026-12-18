"""Commit ids of the private subject repository are written as fc01, fc02, ... in the tracked files.

The real ids are in commit-ids.local.json next to this file (git-ignored; never commit it):
    { "fc01": "<real id>", ... }
Aliases stay the identity everywhere (case files, baseline keys, work-file names); they are turned into the real
id only at the moment they are handed to git or to `trace`. Anything that is not an alias passes through, so the
scripts still take real ids of other repositories.
"""
import json
import pathlib
import re

MAP = pathlib.Path(__file__).with_name("commit-ids.local.json")
# an alias alone, or followed by a revision suffix: fc07  fc07^  fc07^:path
ALIAS = re.compile(r"^(fc\d\d)(?=$|\^|~|:)")


def rev(arg):
    text = str(arg)
    m = ALIAS.match(text)
    if not m:
        return arg
    if not MAP.is_file():
        raise SystemExit(f"{m[1]} is an alias of a private commit id, but {MAP} is missing")
    table = json.loads(MAP.read_text(encoding="utf-8"))
    if m[1] not in table:
        raise SystemExit(f"{m[1]} is not listed in {MAP}")
    return table[m[1]] + text[m.end():]


def revs(args):
    """A whole git argument list."""
    return [rev(a) for a in args]


def request_text(folder, sha):
    """The request text of a case: <alias>.txt, or a file kept under the real id."""
    path = pathlib.Path(folder) / f"{sha}.txt"
    if not path.is_file() and ALIAS.match(str(sha)):
        path = pathlib.Path(folder) / f"{rev(sha)}.txt"
    return path.read_text(encoding="utf-8")
