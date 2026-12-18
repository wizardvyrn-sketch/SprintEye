#!/usr/bin/env python3
"""StateScope の開発履歴から、版ごとの「変えたもの」と「確かめた記録」を取り出す（試作、使い捨て）。

入力: StateScope の git リポジトリ（読むだけ）
出力: prototype-results/history.json

版ごとに次を取る:
  - 変更したファイル（追加/変更/削除、行数）と、C# の変更した関数（git の hunk 見出しと追加行から）
  - 定義の書き方（YAML のキー）で新しく出てきた名前（Core/Definitions の C# の追加行から）
  - デスクトップ画面の XAML で足された x:Name
  - plan.md の「版ごとの関門の結果」の行（その版の時点の plan.md ではなく、最新の plan.md から引く）
  - plan.md の「確かめていないこと」の、その版の項目
使い方: python3 history.py <StateScope のリポジトリ> [--out prototype-results/history.json]
"""
import argparse
import json
import os
import re
import subprocess
import sys
import tempfile

VER = r"\d+\.\d+[A-Z]"
SUBJ = re.compile(rf"^(?P<v1>{VER}|S\d+)(?:\s*(?:-|–|\+)\s*(?P<v2>{VER}))?\b")
# 製品・検証の資産として見るパス（文書・試作・画像は変更箇所に数えない）
CODE_PREFIX = ("src/", "tests/", "probes/")
VERIFY_PREFIX = ("selftest/", "sample/statescope/", "sample/statescope-lan/", "tests/")
SPEC_PREFIX = ("docs/spec/",)


def git(repo, *args, attrs=None):
    cmd = ["git", "-C", repo]
    if attrs:
        cmd += ["-c", f"core.attributesFile={attrs}"]
    cmd += list(args)
    return subprocess.run(cmd, check=True, capture_output=True, text=True, encoding="utf-8", errors="replace").stdout


def version_list(v1, v2):
    """'1.38A','1.40A' -> ['1.38A','1.39A','1.40A']（同じ文字のとき番号を埋める）。それ以外は両端だけ。"""
    if not v2:
        return [v1]
    m1, m2 = re.match(r"(\d+)\.(\d+)([A-Z])", v1), re.match(r"(\d+)\.(\d+)([A-Z])", v2)
    if m1 and m2 and m1.group(1) == m2.group(1):
        a, b = int(m1.group(2)), int(m2.group(2))
        if b - a <= 12:
            out = [v1]
            for n in range(a + 1, b):
                out.append(f"{m1.group(1)}.{n}A")
            out.append(v2)
            return out
    return [v1, v2]


METHOD_RE = re.compile(
    r"(?:public|private|internal|protected|static|async|override|virtual|sealed|partial|\s)+"
    r"[\w<>\[\],.?() ]+?\s+(?P<name>[A-Z]\w*)\s*(?:<[^>]*>)?\s*\(")
TYPE_RE = re.compile(r"\b(?:class|record|struct|interface|enum)\s+(?P<name>[A-Z]\w*)")
PROP_RE = re.compile(r"public\s+[\w<>\[\],.? ]+\s+(?P<name>[A-Z]\w*)\s*\{\s*get")
ALIAS_RE = re.compile(r'YamlMember\s*\(\s*Alias\s*=\s*"(?P<name>[A-Za-z]\w*)"')
XNAME_RE = re.compile(r'x:Name="(?P<name>\w+)"')


def camel(name):
    return name[:1].lower() + name[1:]


def parse_patch(patch):
    """1 ファイルの差分から、変更した関数（hunk 見出しと、追加行で宣言されたもの）と追加行を返す。"""
    funcs, added, types = set(), [], set()
    for line in patch.splitlines():
        if line.startswith("@@"):
            head = line.split("@@", 2)[-1]
            m = METHOD_RE.search(head)
            if m:
                funcs.add(m.group("name"))
            t = TYPE_RE.search(head)
            if t and not m:
                types.add(t.group("name"))
        elif line.startswith("+") and not line.startswith("+++"):
            body = line[1:]
            added.append(body)
            m = METHOD_RE.search(body)
            if m and "=" not in body.split("(")[0] and " new " not in body.split("(")[0]:
                funcs.add(m.group("name"))
            t = TYPE_RE.search(body)
            if t:
                types.add(t.group("name"))
    return sorted(funcs), sorted(types), added


def read_plan_tables(repo):
    path = os.path.join(repo, "docs", "plan.md")
    text = open(path, encoding="utf-8").read()
    gates = {}
    sec = re.search(r"## 版ごとの関門の結果\n(.*?)\n## ", text, re.S)
    if sec:
        for row in sec.group(1).splitlines():
            if not row.startswith("| ") or row.startswith("| 版") or row.startswith("|---"):
                continue
            cells = [c.strip() for c in row.strip().strip("|").split("|")]
            if len(cells) < 5:
                continue
            key = cells[0]
            m = re.match(rf"({VER})", key)
            ks = []
            if m:
                ks = [m.group(1)]
                m2 = re.match(rf"({VER})（({VER})〜({VER})", key)
                if m2:
                    ks = version_list(m2.group(2), m2.group(3))
            elif key.startswith("S"):
                ks = [key.split("（")[0].split(" ")[0]]
            for k in ks:
                gates[k] = {"unit": cells[1], "selftest": cells[2], "sample": cells[3],
                            "eval": cells[4], "note": cells[5] if len(cells) > 5 else ""}
    # 表に行が無い新しい版: 「現在のステップ」の段落の「関門: …」の文から読む（1.49A など）
    for m in re.finditer(rf"\*\*({VER}) — [^\n]*?関門: ([^\n]*?)。\*\*", text):
        v, body = m.group(1), m.group(2)
        if v in gates:
            continue
        parts = {"unit": "", "selftest": "", "sample": "", "eval": "—", "note": "現在のステップの文から"}
        for seg in re.split(r"、(?=単体|自己試験|サンプル|eval)", body):
            for k, word in (("unit", "単体"), ("selftest", "自己試験"), ("sample", "サンプル"), ("eval", "eval")):
                if seg.startswith(word):
                    parts[k] = seg[len(word):].strip()
        gates[v] = parts
    unverified = {}
    sec = re.search(r"## 確かめていないこと\n(.*?)\n## ", text, re.S)
    if sec:
        for item in re.split(r"\n(?=- )", sec.group(1)):
            item = item.strip()
            if not item.startswith("- "):
                continue
            m = re.match(rf"- ({VER})(?:〜({VER}))?", item)
            if m:
                for k in version_list(m.group(1), m.group(2)):
                    unverified.setdefault(k, []).append(item[2:])
            else:
                unverified.setdefault("(版なし)", []).append(item[2:])
    return gates, unverified


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("repo")
    ap.add_argument("--out", default=os.path.join(os.path.dirname(__file__), "prototype-results", "history.json"))
    a = ap.parse_args()
    repo = a.repo
    attrs = tempfile.NamedTemporaryFile("w", suffix=".gitattributes", delete=False)
    attrs.write("*.cs diff=csharp\n")
    attrs.close()

    log = git(repo, "log", "--reverse", "--format=%H%x09%ad%x09%s", "--date=short").splitlines()
    gates, unverified = read_plan_tables(repo)
    changes = []
    for line in log:
        sha, date, subj = line.split("\t", 2)
        m = SUBJ.match(subj)
        numstat = git(repo, "show", "--format=", "--numstat", "-M", sha).splitlines()
        files = []
        for ns in numstat:
            add, dele, path = ns.split("\t", 2)
            if " => " in path:
                path = re.sub(r"\{([^}]*) => ([^}]*)\}", r"\2", path)
                path = path.split(" => ")[-1]
            files.append({"path": path, "add": int(add) if add.isdigit() else 0,
                          "del": int(dele) if dele.isdigit() else 0})
        code = [f for f in files if f["path"].startswith(CODE_PREFIX + VERIFY_PREFIX) or
                f["path"].startswith("sample/") and f["path"].endswith((".cs", ".xaml", ".yaml", ".ps1"))]
        if not m and not code:
            continue          # 文書だけの記録（plan.md の更新など）は変更要求にしない
        if not code:
            continue
        status = {}
        for st in git(repo, "show", "--format=", "--name-status", "-M", sha).splitlines():
            parts = st.split("\t")
            status[parts[-1]] = parts[0][0]
        detail = []
        new_keys, new_xnames = set(), set()
        for f in files:
            p = f["path"]
            entry = dict(f, status=status.get(p, "M"))
            if p.endswith((".cs", ".xaml", ".yaml", ".yml")) and not p.startswith("prototype/"):
                patch = git(repo, "show", "--format=", "-U0", sha, "--", p, attrs=attrs.name)
                funcs, types, added = parse_patch(patch)
                if p.endswith(".cs"):
                    entry["functions"] = funcs
                    entry["types"] = types
                if p.startswith("src/StateScope.Core/Definitions/") and p.endswith(".cs"):
                    for body in added:
                        for mm in ALIAS_RE.finditer(body):
                            new_keys.add(mm.group("name"))
                        pm = PROP_RE.search(body)
                        if pm and "YamlIgnore" not in body and "=>" not in body:
                            new_keys.add(camel(pm.group("name")))
                if p.startswith("src/StateScope.Desktop/") and p.endswith(".xaml"):
                    for body in added:
                        for mm in XNAME_RE.finditer(body):
                            new_xnames.add(mm.group("name"))
            detail.append(entry)
        versions = version_list(m.group("v1"), m.group("v2")) if m else []
        changes.append({
            "sha": sha, "date": date, "subject": subj,
            "key": (m.group(0).replace(" ", "") if m else sha[:7]),
            "versions": versions,
            "files": detail,
            "new_definition_keys": sorted(new_keys),
            "new_desktop_names": sorted(new_xnames),
            "gates": {v: gates[v] for v in versions if v in gates},
            "unverified": {v: unverified[v] for v in versions if v in unverified},
        })
    os.makedirs(os.path.dirname(a.out), exist_ok=True)
    with open(a.out, "w", encoding="utf-8") as fp:
        json.dump({"repo_head": git(repo, "rev-parse", "HEAD").strip(), "changes": changes,
                   "gates_without_commit": sorted(set(gates) - {v for c in changes for v in c["versions"]}),
                   "unverified_general": unverified.get("(版なし)", [])},
                  fp, ensure_ascii=False, indent=1)
    os.unlink(attrs.name)
    print(f"changes: {len(changes)}  with gate rows: {sum(1 for c in changes if c['gates'])}  -> {a.out}")


if __name__ == "__main__":
    sys.exit(main())
