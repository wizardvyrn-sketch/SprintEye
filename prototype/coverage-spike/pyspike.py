"""使い捨て（coverage-spike）: covspike.py の Python 版。画面（StateScope のシナリオ）の対象を測る。

covspike.py は C# 専用（`dump` の analysis/1 と、シナリオ=台帳の `.scn`）。これは、同じ指標を Python のプロジェクトで測る:
  - 関数の行範囲と呼び出し: 標準ライブラリの `ast` だけで作る（型は解かない。名前で引き当てる）
  - シナリオ → 入口: StateScope のシナリオが通る「状態」→ モデルの「画面の ID」→ 画面クラス（`<CamelCase>Screen`）のメソッド全部
  - 選別の根拠: 入口から呼び出しをたどって、変更した関数に着くシナリオ（静的な到達）
  - 実測: シナリオごとの Cobertura（coverage.py の `coverage xml`。ファイル名は絶対パスでもよい）

対象の名前・パスはこのファイルに書かない（引数で渡す）。出力は数と短い ID（コミットの 7 桁）だけ。--json の詳細は
関数名を含むので、追跡の外（prototype-results/ など）に置くこと。

使い方:
  python pyspike.py --repo <git の作業ツリー> --src <ソースのフォルダ（--repo の下）> --cov <XML のフォルダ> \
      --defs <StateScope の定義のフォルダ（model/ と scenarios/ がある）> [--since N] [--json out.json]
"""
from __future__ import annotations

import argparse
import ast
import collections
import re
import subprocess
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

GENERIC_LIMIT = 4   # 型を解かない呼び出し（x.m()）は、m を持つクラスがこの数以下のときだけ引き当てる（それ以上は曖昧なので結ばない）


def git(repo, *args):
    return subprocess.run(["git", "-C", str(repo), *args], capture_output=True, text=True, check=True, encoding="utf-8").stdout


# ---------------------------------------------------------------- 解析（ast）
class Analysis:
    def __init__(self, repo: Path, src: Path):
        self.repo = repo
        self.fns = {}            # id -> dict(file, start, end, cls, name, body_start)
        self.classes = {}        # class name -> dict(file, bases, methods{name:id})
        self.module_funcs = collections.defaultdict(list)    # name -> [id]
        self.methods_by_name = collections.defaultdict(list)  # name -> [(cls, id)]
        self.file_fns = collections.defaultdict(list)        # file -> [(start, end, id)]
        self.imports = {}        # file -> {alias: module path tail}
        self.calls_raw = []      # (from id, file, cls, kind, a, b)
        for p in sorted(src.rglob("*.py")):
            self._file(p)
        self.edges = collections.defaultdict(set)
        for frm, f, cls, kind, a, b in self.calls_raw:
            for to in self._resolve(f, cls, kind, a, b):
                if to != frm:
                    self.edges[frm].add(to)

    def _rel(self, p: Path) -> str:
        return p.relative_to(self.repo).as_posix()

    def _file(self, p: Path):
        rel = self._rel(p)
        mod = rel[:-3].replace("/", ".")
        tree = ast.parse(p.read_text(encoding="utf-8"), filename=rel)
        imps = {}
        for n in ast.walk(tree):
            if isinstance(n, ast.Import):
                for a in n.names:
                    imps[(a.asname or a.name).split(".")[0] if a.asname is None else a.asname] = a.name
            elif isinstance(n, ast.ImportFrom):
                for a in n.names:
                    imps[a.asname or a.name] = f"{n.module or ''}.{a.name}"
        self.imports[rel] = imps
        self._visit(tree, rel, mod, None, [])

    def _visit(self, node, rel, mod, cls, quals):
        for ch in ast.iter_child_nodes(node):
            if isinstance(ch, ast.ClassDef):
                bases = [b.id if isinstance(b, ast.Name) else b.attr for b in ch.bases if isinstance(b, (ast.Name, ast.Attribute))]
                self.classes.setdefault(ch.name, {"file": rel, "bases": bases, "methods": {}})
                self._visit(ch, rel, mod, ch.name, quals + [ch.name])
            elif isinstance(ch, (ast.FunctionDef, ast.AsyncFunctionDef)):
                qual = ".".join(quals + [ch.name])
                fid = f"M:{mod}.{qual}"
                start = min([ch.lineno] + [d.lineno for d in ch.decorator_list])
                self.fns[fid] = {"file": rel, "start": start, "end": ch.end_lineno, "body_start": ch.body[0].lineno, "cls": cls, "name": ch.name}
                self.file_fns[rel].append((start, ch.end_lineno, fid))
                if cls and len(quals) == 1:   # クラス直下のメソッド
                    self.classes[cls]["methods"][ch.name] = fid
                    self.methods_by_name[ch.name].append((cls, fid))
                elif not cls and not quals:
                    self.module_funcs[ch.name].append(fid)
                for c in self._calls(ch):
                    self.calls_raw.append((fid, rel, cls, *c))
                self._visit(ch, rel, mod, cls, quals + [ch.name])
            else:
                self._visit(ch, rel, mod, cls, quals)

    def _calls(self, fn):
        out = []

        def walk(n, top):
            for ch in ast.iter_child_nodes(n):
                if isinstance(ch, (ast.FunctionDef, ast.AsyncFunctionDef, ast.ClassDef)):
                    continue   # 入れ子の定義は自分の分で数える
                if isinstance(ch, ast.Call):
                    f = ch.func
                    if isinstance(f, ast.Name):
                        out.append(("name", f.id, None))
                    elif isinstance(f, ast.Attribute):
                        base = f.value.id if isinstance(f.value, ast.Name) else None
                        out.append(("attr", base, f.attr))
                walk(ch, False)
        walk(fn, True)
        return out

    def _bases_chain(self, cls):
        seen, stack = [], [cls]
        while stack:
            c = stack.pop(0)
            if c in seen or c not in self.classes:
                continue
            seen.append(c); stack.extend(self.classes[c]["bases"])
        return seen

    def _generic(self, name):
        cands = [fid for _, fid in self.methods_by_name.get(name, [])]
        return cands if 0 < len(cands) <= GENERIC_LIMIT else []

    def _resolve(self, f, cls, kind, a, b):
        if kind == "name":
            out = list(self.module_funcs.get(a, []))
            if a in self.classes:
                out += [self.classes[a]["methods"][m] for m in ("__init__",) if m in self.classes[a]["methods"]]
            return out
        base, meth = a, b
        if base in ("self", "cls") and cls:
            out = [self.classes[c]["methods"][meth] for c in self._bases_chain(cls) if meth in self.classes[c]["methods"]]
            return out or self._generic(meth)
        if base in self.classes and meth in self.classes[base]["methods"]:
            return [self.classes[base]["methods"][meth]]
        if base in self.imports.get(f, {}):   # モジュールの別名
            tail = self.imports[f][base].split(".")[-1]
            out = [fid for fid in self.module_funcs.get(meth, []) if self.fns[fid]["file"].endswith(f"/{tail}.py")]
            if out:
                return out
        return self._generic(meth)

    def units_of(self, f, line):
        """行 → 関数（無ければファイル単位の 'T:<file>'）"""
        for st, en, fid in self.file_fns.get(f, ()):
            if st <= line <= en:
                inner = [x for x in self.file_fns[f] if x[0] <= line <= x[1]]
                return min(inner, key=lambda x: x[1] - x[0])[2]   # 一番内側
        return f"T:{f}"

    def is_body_line(self, f, line):
        fid = self.units_of(f, line)
        return fid in self.fns and line >= self.fns[fid]["body_start"]

    def reach(self, starts):
        seen, stack = set(), list(starts)
        while stack:
            x = stack.pop()
            if x in seen:
                continue
            seen.add(x); stack.extend(self.edges.get(x, ()))
        return seen


# ---------------------------------------------------------------- 実測（Cobertura）
def parse_cobertura(path, repo_prefix):
    out = collections.defaultdict(dict)
    for cls in ET.parse(path).getroot().iter("class"):
        fn = cls.get("filename", "").replace("\\", "/")
        if not fn.endswith(".py"):
            continue
        if fn.startswith(repo_prefix):
            fn = fn[len(repo_prefix):]
        for ln in cls.iter("line"):
            n, h = int(ln.get("number")), int(ln.get("hits"))
            out[fn][n] = max(out[fn].get(n, 0), h)
    return out


def blame_lines(repo, file):
    res = {}
    try:
        txt = git(repo, "blame", "--line-porcelain", "HEAD", "--", file)
    except subprocess.CalledProcessError:
        return res
    for l in txt.split("\n"):
        m = re.match(r"^([0-9a-f]{40}) \d+ (\d+)", l)
        if m:
            res[int(m.group(2))] = m.group(1)
    return res


# ---------------------------------------------------------------- StateScope の定義（シナリオ → 入口）
def load_state_screens(defs: Path):
    """model/*.yaml の `Name: { screen: ID ... }` -> {state: SCREEN_ID}"""
    out = {}
    for p in (defs / "model").glob("*.yaml"):
        for m in re.finditer(r"^\s+(\w+):\s*\{\s*screen:\s*(\w+)", p.read_text(encoding="utf-8"), re.M):
            out[m.group(1)] = m.group(2)
    return out


def screen_class(screen_id):
    return "".join(w.capitalize() for w in screen_id.split("_")) + "Screen"


def scenario_states(path):
    return set(re.findall(r"state:\s*(\w+)", Path(path).read_text(encoding="utf-8")))


# ---------------------------------------------------------------- 本体
def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--src", required=True)
    ap.add_argument("--cov", required=True)
    ap.add_argument("--defs", required=True)
    ap.add_argument("--since", type=int, default=200)
    ap.add_argument("--min-lines", type=int, default=5)
    ap.add_argument("--json")
    a = ap.parse_args()
    repo = Path(a.repo).resolve(); src = Path(a.src).resolve(); defs = Path(a.defs)
    prefix = repo.as_posix().rstrip("/") + "/"

    an = Analysis(repo, src)
    print(f"analysis: functions {len(an.fns)}, classes {len(an.classes)}, call edges {sum(len(v) for v in an.edges.values())}", file=sys.stderr)

    hit, exe = {}, set()
    for p in sorted(Path(a.cov).glob("*.cobertura.xml")):
        name = p.name[:-len(".cobertura.xml")]
        cov = parse_cobertura(p, prefix)
        hit[name] = {(f, n) for f, ls in cov.items() for n, h in ls.items() if h > 0}
        exe |= {(f, n) for f, ls in cov.items() for n in ls}
    print(f"scenarios measured: {len(hit)}; executable lines: {len(exe)}", file=sys.stderr)

    # シナリオ → 入口（状態 → 画面 ID → 画面クラスのメソッド全部）
    st2scr = load_state_screens(defs)
    reach_of, entries_n, unmapped = {}, {}, {}
    for name in hit:
        starts, miss = [], set()
        for st in scenario_states(defs / "scenarios" / f"{name}.yaml"):
            cls = screen_class(st2scr[st]) if st in st2scr else None
            if cls in an.classes:
                starts += list(an.classes[cls]["methods"].values())
            else:
                miss.add(st)
        reach_of[name] = an.reach(starts)
        entries_n[name] = len(starts)
        unmapped[name] = len(miss)
    print("entries per scenario:", {k: v for k, v in entries_n.items()}, "| states without a screen class:", sum(unmapped.values()), file=sys.stderr)
    # ファイル単位の単位 'T:<file>' は、そのファイルの関数のどれかに着けば着いたとする
    file_reached = {s: {an.fns[x]["file"] for x in r if x in an.fns} for s, r in reach_of.items()}

    # 履歴
    log = git(repo, "log", f"-{a.since}", "--format=%H %P").strip().split("\n")
    commits = [l.split()[0] for l in log if len(l.split()) == 2]   # 結合・最初のコミットは除く
    files = sorted({f for f, _ in exe})
    blame = {f: blame_lines(repo, f) for f in files}

    # 実測の行列を「関数単位」で引く方式（過去の実測で、変更した関数のどこかを通ったシナリオ。変化点の行そのものは古い行列に無い）
    unit_lines = collections.defaultdict(set)
    for (f, n) in exe:
        unit_lines[an.units_of(f, n)].add((f, n))

    def measure(variant):
        rows = []
        for sha in commits:
            U = {(f, n) for (f, n) in exe if blame.get(f, {}).get(n) == sha}
            if variant == "body":
                U = {(f, n) for (f, n) in U if an.is_body_line(f, n)}
            if len(U) < a.min_lines:
                continue
            T = {s for s in hit if hit[s] & U}
            union_all = set().union(*[hit[s] & U for s in hit]) if hit else set()
            changed = {an.units_of(f, n) for (f, n) in U}
            P = set()
            for s in hit:
                for u in changed:
                    if (u.startswith("T:") and u[2:] in file_reached[s]) or u in reach_of[s]:
                        P.add(s); break
            Lm = set().union(*(unit_lines[u] for u in changed))
            Pm = {s for s in hit if hit[s] & Lm}   # 実測（関数単位）で選ぶ。T は Pm に含まれる（行 ⊆ 関数）
            fallback = P or set(hit)          # 選べなかった（到達なし）ときは全シナリオ（安全側）
            union_p = set().union(*[hit[s] & U for s in P]) if P else set()
            union_f = set().union(*[hit[s] & U for s in fallback])
            left, chosen = set(union_all), []
            while left:
                best = max(hit, key=lambda s: len(hit[s] & left))
                if not hit[best] & left:
                    break
                chosen.append(best); left -= hit[best]
            # 設計の Planner（貪欲な被覆）を、関数単位の行列で動かす: 変更した関数の（実測で通った）行を全部満たす最小の組み合わせ
            leftm, chosen_m = {l for l in Lm if any(l in hit[s] for s in hit)}, []
            while leftm:
                bestm = max(hit, key=lambda s: len(hit[s] & leftm))
                if not hit[bestm] & leftm:
                    break
                chosen_m.append(bestm); leftm -= hit[bestm]
            c0_m = len(set().union(*[hit[s] & U for s in chosen_m]) if chosen_m else set()) / len(U)
            rows.append({"sha": sha[:7], "U": len(U), "fns": len(changed), "T": len(T), "P": len(P), "Pm": len(Pm), "Gm": len(chosen_m), "c0_m": c0_m, "min": len(chosen),
                         "all_c0": len(union_all) / len(U), "pred_c0": len(union_p) / len(U), "fb_c0": len(union_f) / len(U),
                         "recall": (len(P & T) / len(T)) if T else None, "precision": (len(P & T) / len(P)) if P else None,
                         "Pfb": len(fallback), "unreached": sorted(u for u in changed if not any((u.startswith('T:') and u[2:] in file_reached[s]) or u in reach_of[s] for s in hit))})
        return rows

    out = {}
    for variant in ("all", "body"):
        rows = measure(variant); out[variant] = rows
        label = "all executable lines" if variant == "all" else "function-body lines only (def / import / class-level lines excluded)"
        print(f"\n== change points: {label}")
        print(f"{'commit':8} {'U':>4} {'fns':>3} {'T':>3} {'P':>3} {'Pfb':>3} {'Pm':>3} {'min':>3} {'C0 all':>7} {'C0 pred':>8} {'C0 fb':>7} {'recall':>7} {'prec':>6}")
        for r in rows:
            rc = "-" if r["recall"] is None else f"{r['recall']:.2f}"
            pr = "-" if r["precision"] is None else f"{r['precision']:.2f}"
            print(f"{r['sha']:8} {r['U']:>4} {r['fns']:>3} {r['T']:>3} {r['P']:>3} {r['Pfb']:>3} {r['Pm']:>3} {r['min']:>3} {r['all_c0']*100:>6.1f}% {r['pred_c0']*100:>7.1f}% {r['fb_c0']*100:>6.1f}% {rc:>7} {pr:>6}")
        if rows:
            tot = sum(r["U"] for r in rows)
            w = lambda k: sum(r[k] * r["U"] for r in rows) / tot
            rec = [r["recall"] for r in rows if r["recall"] is not None]
            full = sum(1 for r in rows if r["recall"] is not None and r["recall"] == 1.0)
            unr = sum(1 for r in rows if r["unreached"])
            print(f"commits {len(rows)}; U lines {tot}; weighted C0: all {w('all_c0')*100:.1f}% / pred {w('pred_c0')*100:.1f}% / pred+fallback {w('fb_c0')*100:.1f}%; "
                  f"mean selected P {sum(r['P'] for r in rows)/len(rows):.1f} (with fallback {sum(r['Pfb'] for r in rows)/len(rows):.1f}) of {len(hit)}, mean min {sum(r['min'] for r in rows)/len(rows):.1f}; "
                  f"mean recall {sum(rec)/len(rec):.2f}; recall=1.0 in {full}/{len(rec)}; change points with an unreached unit: {unr}/{len(rows)}")
            print(f"greedy cover on function-level measured lines (Gm): mean {sum(r['Gm'] for r in rows)/len(rows):.1f} scenarios (line-level min {sum(r['min'] for r in rows)/len(rows):.1f}); "
                  f"its C0 of the changed lines: weighted {sum(r['c0_m']*r['U'] for r in rows)/tot*100:.1f}% (all scenarios {w('all_c0')*100:.1f}%)")
            print(f"measured by function (Pm): mean {sum(r['Pm'] for r in rows)/len(rows):.1f} of {len(hit)}; T == all scenarios in "
                  f"{sum(1 for r in rows if r['T'] == len(hit))}/{len(rows)} change points; ideal (min) saves {len(hit) - sum(r['min'] for r in rows)/len(rows):.1f} scenarios on average")
    if a.json:
        import json
        Path(a.json).write_text(json.dumps(out, ensure_ascii=False, indent=1), encoding="utf-8")


if __name__ == "__main__":
    main()
