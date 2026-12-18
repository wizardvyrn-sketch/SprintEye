"""Scan a distribution package (ZIP or folder) or the repository's tracked files for personal and
environment data before anything is handed out (docs/publishing.md section 2).

  python -X utf8 scripts/scan-public.py <package.zip | folder>      scan every file, binaries included
  python -X utf8 scripts/scan-public.py --tracked [repo]             scan the files Git tracks

Searched in ASCII / UTF-8 and UTF-16LE, case-insensitively:
  - this PC's user name, machine name and home folder, and the Git user name / e-mail (read at run time,
    never written into this file), plus any --term given on the command line
  - token shapes (GitHub, OpenAI / Anthropic style keys, AWS access keys, private key blocks)
  - absolute .pdb paths in our own binaries (TraceLoop.*, trace.*: a Debug build or a missing PathMap leaks the
    build folder); pdb paths in third-party binaries are only listed (their vendors' build machines)
Exit code 1 when any of those is found. E-mail addresses are only listed (bundled third-party files contain some):
look through the list yourself.
"""
import os
import re
import subprocess
import sys
import zipfile
from collections import defaultdict

TOKEN_PATTERNS = [
    (rb"ghp_[A-Za-z0-9]{30,}", "GitHub token"),
    (rb"github_pat_[A-Za-z0-9_]{30,}", "GitHub token"),
    (rb"sk-(?:ant-)?[A-Za-z0-9_\-]{30,}", "API key (sk-)"),
    (rb"AKIA[0-9A-Z]{16}", "AWS access key"),
    (rb"-----BEGIN [A-Z ]*PRIVATE KEY-----", "private key"),
]
PDB = re.compile(rb"[A-Za-z]:\\[^\x00\r\n\"<>|]{1,200}?\.pdb", re.I)
EMAIL = re.compile(rb"[A-Za-z0-9._%+\-]{1,64}@[A-Za-z0-9.\-]{1,100}\.[A-Za-z]{2,10}")
# sources shipped by the toolchain, not by us (the apphost template carries the .NET build machine's path:
# D:\a\ on older SDKs, C:\a\_work\ on the .NET 10 SDKs seen in 1.58E -- Microsoft's build agents, never this PC)
PDB_ALLOWED = (b"D:\\a\\", b"C:\\a\\_work\\", b"/_/")


# our own build outputs (a pdb path inside them would come from this PC); third-party binaries carry their vendors' paths
OWN_PREFIXES = ("traceloop", "trace.")


def looks_random(token):
    # real keys mix digits and both letter cases; long runs like ICU locale lists ("sk-amsk-arsk-...") do not
    body = token.decode("ascii", "replace")
    return sum(c.isdigit() for c in body) >= 4 and any(c.isupper() for c in body) and any(c.islower() for c in body)


def git(*args):
    try:
        return subprocess.run(["git", *args], capture_output=True, text=True, check=False).stdout.strip()
    except OSError:
        return ""


def personal_terms(extra):
    terms = set()
    for value in (os.environ.get("USERNAME"), os.environ.get("COMPUTERNAME"), git("config", "user.name"), git("config", "user.email")):
        if value and len(value) >= 4:
            terms.add(value)
    email = git("config", "user.email")
    if "@" in email and len(email.split("@")[0]) >= 4:
        terms.add(email.split("@")[0])
    home = os.environ.get("USERPROFILE")
    if home:
        terms.add(home)
        terms.add(home.replace("\\", "/"))
    terms.update(t for t in extra if len(t) >= 4)
    return sorted(terms)


def encodings(term):
    out = []
    for enc in ("utf-8", "utf-16-le"):
        try:
            out.append(term.lower().encode(enc))
        except UnicodeEncodeError:
            pass
    return out


def utf16_to_ascii(data):
    # UTF-16LE text of ASCII characters -> plain bytes, so the regular expressions also see strings in .NET binaries
    return re.sub(rb"([\x20-\x7e])\x00", rb"\1", data)


def files_of(target, tracked):
    if tracked:
        names = subprocess.run(["git", "-C", target, "ls-files", "-z"], capture_output=True, check=True).stdout.split(b"\x00")
        for n in names:
            if n:
                path = os.path.join(target, n.decode("utf-8"))
                if os.path.isfile(path):
                    with open(path, "rb") as f:
                        yield n.decode("utf-8"), f.read()
    elif zipfile.is_zipfile(target):
        with zipfile.ZipFile(target) as z:
            for info in z.infolist():
                if not info.is_dir():
                    yield info.filename, z.read(info)
    else:
        for base, _, files in os.walk(target):
            for fn in files:
                path = os.path.join(base, fn)
                with open(path, "rb") as f:
                    yield os.path.relpath(path, target), f.read()


def context(data, at, width=40):
    s = data[max(0, at - width): at + width]
    return s.replace(b"\x00", b"").decode("utf-8", "replace").replace("\n", " ").replace("\r", " ")


def main(argv):
    tracked = "--tracked" in argv
    extra = [argv[i + 1] for i, a in enumerate(argv) if a == "--term" and i + 1 < len(argv)]
    positional = [a for i, a in enumerate(argv) if not a.startswith("--") and (i == 0 or argv[i - 1] != "--term")]
    target = positional[0] if positional else ("." if tracked else None)
    if target is None:
        print(__doc__)
        return 2

    terms = personal_terms(extra)
    needles = [(t, e) for t in terms for e in encodings(t)]
    problems, emails, foreign_pdb = [], defaultdict(set), set()
    count = 0
    for name, data in files_of(target, tracked):
        count += 1
        low = data.lower()
        for term, needle in needles:
            at = low.find(needle)
            if at >= 0:
                shown = re.sub(re.escape(term), "<term>", context(data, at), flags=re.I)
                problems.append(f"{name}: personal term #{terms.index(term) + 1} ... {shown} ...")
        plain = data + b"\n" + utf16_to_ascii(data)
        for pattern, label in TOKEN_PATTERNS:
            for m in re.finditer(pattern, plain):
                if label == "private key" or looks_random(m.group(0)):
                    problems.append(f"{name}: {label} ... {context(plain, m.start())} ...")
                    break
        own = os.path.basename(name).lower().startswith(OWN_PREFIXES)
        for m in PDB.finditer(plain):
            if not any(m.group(0).startswith(a) for a in PDB_ALLOWED):
                if own:
                    problems.append(f"{name}: pdb path {m.group(0).decode('utf-8', 'replace')}")
                else:
                    foreign_pdb.add(f"{name}: {m.group(0).decode('utf-8', 'replace')}")
                break
        for m in EMAIL.finditer(plain):
            emails[m.group(0).decode("ascii", "replace").lower()].add(name)

    if count == 0:
        print(f"scan: no files read from {target} -- NOT scanned")
        return 2
    print(f"scan: {count} files in {target}; personal terms checked: {len(terms)} (values not shown)")
    if emails:
        print(f"e-mail addresses found ({len(emails)}; check that each is a placeholder or a third party's):")
        for addr in sorted(emails):
            where = sorted(emails[addr])
            print(f"  {addr}  ({len(where)} file(s), e.g. {where[0]})")
    if foreign_pdb:
        print(f"pdb paths in third-party binaries ({len(foreign_pdb)}; their vendors' build machines, not ours):")
        for p in sorted(foreign_pdb):
            print("  " + p)
    if problems:
        print(f"PROBLEMS ({len(problems)}):")
        for p in problems:
            print("  " + p)
        return 1
    print("scan: ok (no personal terms, token shapes or absolute pdb paths)")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
