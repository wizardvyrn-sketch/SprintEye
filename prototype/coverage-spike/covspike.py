"""使い捨て（coverage-spike）: 変化点 → 通るコードルート → シナリオの選択 → 実測の C0。

入力:
  --repo       git のリポジトリ（HEAD の版で測る。履歴は blame で HEAD の行へ結び付ける）
  --analysis   `dump`（prototype/coverage-spike/dump）が書いた analysis/1 の JSON（HEAD のソース）
  --cov        シナリオごとの Cobertura XML のフォルダ（`<シナリオ名>.cobertura.xml`）
  --scn        シナリオ（*.scn）のフォルダ
  --since      この数のコミット（HEAD から遡る。浅い複製の境目は除く）
出力: 標準出力に表、--json に詳細。

測るもの（コミット C = 1 つの「変化点」）:
  U      = HEAD に今も生きている C の行のうち、実行できる行（Cobertura に載る行）
  all    = 全シナリオを流したときの U の C0（行の網羅）   … 上限
  pred   = 静的な到達（変更した関数に、シナリオの入口から呼び出しをたどって着くか）で選んだシナリオ集合
  C0(pred) = pred だけを流したときの U の C0、recall = 実測で U の行を通ったシナリオのうち pred に入っていた割合
  min    = 実測の行列からの貪欲な被覆（pred が目指す最小の集合の目安）
"""
from __future__ import annotations

import argparse
import collections
import json
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path


def git(repo, *args):
    return subprocess.run(["git", "-C", repo, *args], capture_output=True, text=True, check=True, encoding="utf-8").stdout


def parse_cobertura(path):
    """-> {file: {line: hits}}（'src/' からのパス。生成コード・obj は除く）"""
    out = collections.defaultdict(dict)
    for cls in ET.parse(path).getroot().iter("class"):
        fn = cls.get("filename", "")
        if "/obj/" in fn or fn.startswith("obj/") or not fn.endswith(".cs"):
            continue
        key = "src/" + fn
        for ln in cls.iter("line"):
            n = int(ln.get("number")); h = int(ln.get("hits"))
            out[key][n] = max(out[key].get(n, 0), h)
    return out


def blame_lines(repo, file):
    """HEAD の行番号 -> 由来のコミット"""
    res = {}
    cur = None
    try:
        txt = git(repo, "blame", "--line-porcelain", "HEAD", "--", file)
    except subprocess.CalledProcessError:
        return res
    for l in txt.split("\n"):
        m = re.match(r"^([0-9a-f]{40}) \d+ (\d+)", l)
        if m:
            res[int(m.group(2))] = m.group(1)
    return res


def load_commands(repo):
    """TraceApp.cs から {'cr close': 'ItemCommand.CrClose', ...}（Command の入れ子と SetAction の呼び先）"""
    txt = (Path(repo) / "src/TraceLoop.Cli/TraceApp.cs").read_text(encoding="utf-8")
    word = {m.group(1): m.group(2) for m in re.finditer(r"(?:var|Command)\s+(\w+)\s*=\s*new Command\(\"([\w\-]+)\"", txt)}
    parent = {}
    for m in re.finditer(r"(\w+)\.Subcommands\.Add\((\w+)\)", txt):
        parent[m.group(2)] = m.group(1)

    for m in re.finditer(r"foreach \(var (\w+) in new\[\] \{([^}]*)\}\)[^;]*?(\w+)\.Subcommands\.Add\(\1\)", txt, re.S):
        for v in re.findall(r"\w+", m.group(2)):
            parent[v] = m.group(3)

    def path(v):
        out = []
        while v in word:
            out.append(word[v]); v = parent.get(v)
            if v is None:
                break
        return " ".join(reversed(out))
    cmds = {}
    for m in re.finditer(r"(\w+)\.SetAction\((.*)", txt):
        for h in re.finditer(r"\b([A-Z]\w+)\.([A-Z]\w+)\(", m.group(2)):
            if h.group(1) not in ("Task", "ParseResult"):
                cmds[path(m.group(1))] = f"{h.group(1)}.{h.group(2)}"
                break
    return cmds


DIRECTIVES = {"inject", "replace", "allow-violations", "expect", "fixture", "as", "clock", "stage", "source", "crash", "env", "sleep", "copy", "write", "touch", "run"}


def scenario_commands(path):
    cmds = []
    for raw in Path(path).read_text(encoding="utf-8").splitlines():
        l = raw.strip().lstrip("!")
        if not l or l.startswith("#"):
            continue
        toks = l.split()
        if toks[0] in DIRECTIVES:
            continue
        w = [toks[0]]
        if len(toks) > 1 and re.fullmatch(r"[a-z][a-z\-]*", toks[1]):
            w.append(toks[1])
        cmds.append(w)
    return cmds


def resolve(words, table):
    for k in (" ".join(words), words[0]):
        if k in table:
            return table[k]
    return None


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--analysis", required=True)
    ap.add_argument("--cov", required=True)
    ap.add_argument("--scn", required=True)
    ap.add_argument("--since", type=int, default=60)
    ap.add_argument("--min-lines", type=int, default=5)
    ap.add_argument("--json")
    a = ap.parse_args()

    # 実測の行列
    hit = {}      # シナリオ -> {(file,line)}
    exe = set()
    for p in sorted(Path(a.cov).glob("*.scn.cobertura.xml")):
        name = p.name[:-len(".cobertura.xml")]
        cov = parse_cobertura(p)
        hit[name] = {(f, n) for f, lines in cov.items() for n, h in lines.items() if h > 0}
        exe |= {(f, n) for f, lines in cov.items() for n in lines}
    print(f"scenarios measured: {len(hit)}; executable lines: {len(exe)}", file=sys.stderr)

    # 静的な到達
    an = json.load(open(a.analysis, encoding="utf-8"))
    sym_by_id = {s["symbol"]: s for s in an["symbols"]}
    fns = collections.defaultdict(list)   # src/file -> [(start,end,id)]
    for s in an["symbols"]:
        if s.get("lines"):
            fns["src/" + s["file"]].append((s["lines"][0], s["lines"][1], s["symbol"]))
    edges = collections.defaultdict(set)
    for c in an["calls"]:
        f = sym_by_id.get(c["from"])
        if f and f["file"].endswith("TraceApp.cs"):
            continue   # コマンドの組み立てが全部を呼ぶので、入口の結びは命令の対応表で行う
        edges[c["from"]].add(c["to"])

    def reach(starts):
        seen = set(); stack = list(starts)
        while stack:
            x = stack.pop()
            if x in seen:
                continue
            seen.add(x); stack.extend(edges.get(x, ()))
        return seen

    by_suffix = collections.defaultdict(list)
    for sid in sym_by_id:
        m = re.match(r"M:(?:[\w.]+\.)?(\w+)\.(\w+)\(", sid)
        if m:
            by_suffix[f"{m.group(1)}.{m.group(2)}"].append(sid)
    table = load_commands(a.repo)
    wiring = {sid for sid, sy in sym_by_id.items() if sy["file"].endswith("TraceApp.cs")}
    reach_of = {}; unresolved = {}
    for name in hit:
        starts = []; un = []
        for words in scenario_commands(Path(a.scn) / name):
            h = resolve(words, table)
            ids = by_suffix.get(h, []) if h else []
            if ids:
                starts += ids
            else:
                un.append(" ".join(words))
        reach_of[name] = reach(starts)
        unresolved[name] = sorted(set(un))
    n_cmd = sum(len(scenario_commands(Path(a.scn) / n)) for n in hit)
    n_un = sum(len(v) for v in unresolved.values())
    print(f"scenario commands: {n_cmd}; entry not resolved (distinct per scenario): {n_un}", file=sys.stderr)

    # 履歴
    log = git(a.repo, "log", f"-{a.since}", "--format=%H %P|%s").strip().split("\n")
    shallow = set()
    sp = Path(a.repo) / ".git" / "shallow"
    if sp.exists():
        shallow = set(sp.read_text().split())
    commits = []
    for l in log:
        head, subj = l.split("|", 1)
        shas = head.split()
        if len(shas) != 2 or shas[0] in shallow:
            continue   # 結合・境目は除く
        commits.append((shas[0], subj))
    files = sorted({f for f, _ in exe})
    blame = {f: blame_lines(a.repo, f) for f in files}

    rows = []
    for sha, subj in commits:
        # コマンドの組み立て（TraceApp.cs）はどのシナリオでも通るので、変化点から外す（選別の意味が無い行）
        U = {(f, n) for (f, n) in exe if blame.get(f, {}).get(n) == sha and not f.endswith("TraceApp.cs")}
        if len(U) < a.min_lines:
            continue
        T = {s for s in hit if hit[s] & U}
        union_all = set().union(*[hit[s] & U for s in hit]) if hit else set()
        # 変更した関数
        changed = set()
        for (f, n) in U:
            for st, en, sid in fns.get(f, ()):
                if st <= n <= en:
                    changed.add(sid)
        in_traceapp = any(f.endswith("TraceApp.cs") for f, _ in U)
        P = {s for s in hit if reach_of[s] & changed}
        union_p = set().union(*[hit[s] & U for s in P]) if P else set()
        # 貪欲な被覆
        left = set(union_all); chosen = []
        while left:
            best = max(hit, key=lambda s: len(hit[s] & left))
            if not hit[best] & left:
                break
            chosen.append(best); left -= hit[best]
        rows.append({
            "sha": sha[:7], "subject": subj[:60], "U": len(U), "fns": len(changed),
            "T": len(T), "all_c0": len(union_all) / len(U),
            "P": len(P), "pred_c0": len(union_p) / len(U),
            "recall": (len(P & T) / len(T)) if T else None,
            "precision": (len(P & T) / len(P)) if P else None,
            "min": len(chosen), "traceapp": in_traceapp,
            "uncovered_fns": sorted({sid for (f, n) in U - union_all for st, en, sid in fns.get(f, ()) if st <= n <= en}),
        })

    print(f"{'commit':8} {'U':>4} {'fns':>3} {'T':>3} {'P':>3} {'min':>3} {'C0 all':>7} {'C0 pred':>8} {'recall':>7} {'prec':>6}  subject")
    for r in rows:
        rc = "-" if r["recall"] is None else f"{r['recall']:.2f}"
        pr = "-" if r["precision"] is None else f"{r['precision']:.2f}"
        print(f"{r['sha']:8} {r['U']:>4} {r['fns']:>3} {r['T']:>3} {r['P']:>3} {r['min']:>3} {r['all_c0']*100:>6.1f}% {r['pred_c0']*100:>7.1f}% {rc:>7} {pr:>6}  {r['subject']}{' [TraceApp]' if r['traceapp'] else ''}")
    if rows:
        tot_u = sum(r["U"] for r in rows)
        w = lambda k: sum(r[k] * r["U"] for r in rows) / tot_u
        rec = [r["recall"] for r in rows if r["recall"] is not None]
        print(f"\ncommits: {len(rows)}; lines U: {tot_u}; weighted C0 all {w('all_c0')*100:.1f}% / pred {w('pred_c0')*100:.1f}%; "
              f"mean scenarios selected {sum(r['P'] for r in rows)/len(rows):.1f} of {len(hit)} (min {sum(r['min'] for r in rows)/len(rows):.1f}); "
              f"mean recall {sum(rec)/len(rec):.2f}" if rec else "")
    if a.json:
        Path(a.json).write_text(json.dumps({"rows": rows, "unresolved": unresolved}, ensure_ascii=False, indent=1), encoding="utf-8")


if __name__ == "__main__":
    main()
