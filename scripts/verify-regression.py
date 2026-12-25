#!/usr/bin/env python3
"""FN-14（trace verify check）の回帰の物差し（0.66A、docs/review/fn14-product-design-2026-12-13.md の G-1）。

StateScope のサンプルの仕込みのバグ（ソースの `Bugs.On("名前")` の行）を変更に見立て、`trace verify check` が選ぶ「流すシナリオ」に、
そのバグを見つけるはずのシナリオ（StateScope の sample/eval.ps1 の $Expect）が全部入るか（取りこぼし）と、流す本数を測る。
StateScope のリポジトリは読むだけ。結果（関数名・シナリオ名を含む）はコミットしない（既定の出力は prototype/statescope-link/prototype-results/）。

  python3 scripts/verify-regression.py --statescope ../statescope-dev --ledger <サンプルのソースを scan --reverse した台帳> [--index <索引>] [--out <json>]

索引を省くと `dotnet run --project <statescope>/src/StateScope.Host -- export <statescope>/sample/statescope --index` で作る。
終了コード: 0 = 取りこぼし 0、1 = 取りこぼしあり。
"""
import argparse
import json
import os
import re
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
# 作ってある trace の実行ファイル（環境変数 TRACELOOP_TRACE）。無ければ dotnet run（毎回ビルドを確かめるので遅い）
TRACE = [os.environ["TRACELOOP_TRACE"]] if os.environ.get("TRACELOOP_TRACE") else ["dotnet", "run", "--project", os.path.join(REPO, "src", "TraceLoop.Cli"), "--"]


def bug_changes(source):
    changes = {}
    for base, dirs, files in os.walk(source):
        dirs[:] = [d for d in dirs if d not in ("bin", "obj", "statescope", "runs")]
        for fn in files:
            if not fn.endswith((".cs", ".html")):
                continue
            path = os.path.join(base, fn)
            rel = os.path.relpath(path, source).replace("\\", "/")
            with open(path, encoding="utf-8", errors="replace") as f:
                for i, line in enumerate(f, 1):
                    for m in re.finditer(r'Bugs\.On\("([\w-]+)"\)', line):
                        changes.setdefault(m.group(1), []).append(f"{rel}:{i}")
    return [{"key": k, "title": f"仕込みのバグ {k}", "lines": sorted(v)} for k, v in sorted(changes.items())]


def eval_expect(source):
    text = open(os.path.join(source, "eval.ps1"), encoding="utf-8").read()
    block = re.search(r"\$Expect = @\{(.*?)\n\}", text, re.S).group(1)
    return {m.group(1): re.findall(r'"([\w-]+)"', m.group(2)) for m in re.finditer(r'"([\w-]+)"\s*=\s*@\(([^)]*)\)', block)}


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--statescope", required=True)
    ap.add_argument("--ledger", required=True)
    ap.add_argument("--index")
    ap.add_argument("--out", default=os.path.join(REPO, "prototype", "statescope-link", "prototype-results", "verify-regression.json"))
    a = ap.parse_args()
    ss = os.path.abspath(a.statescope)
    source = os.path.join(ss, "sample")
    with tempfile.TemporaryDirectory() as tmp:
        index = a.index
        if not index:
            index = os.path.join(tmp, "index.json")
            subprocess.run(["dotnet", "run", "--project", os.path.join(ss, "src", "StateScope.Host"), "--", "export", os.path.join(source, "statescope"), "--index", "--out", index],
                           check=True, capture_output=True)
        changes = bug_changes(source)
        cfile = os.path.join(tmp, "changes.json")
        json.dump(changes, open(cfile, "w", encoding="utf-8"), ensure_ascii=False)
        r = subprocess.run(TRACE + ["verify", "check", "--ledger", a.ledger,
                            "--index", index, "--source", source, "--changes", cfile, "--json"], capture_output=True, text=True, env={**os.environ, "TRACELOOP_LOG": "off"})
        if r.returncode != 0:
            sys.exit(f"trace verify check failed ({r.returncode}):\n{r.stderr}")
        out = json.loads(r.stdout)
    expect = eval_expect(source)
    rows, sizes, missed_total = [], [], 0
    nscen = out["scenarios"]
    for res in out["results"]:
        want = expect.get(res["key"])
        if want is None:
            continue
        plan = res["plan"]
        missed = [s for s in want if s not in plan]
        missed_total += len(missed)
        sizes.append(len(plan))
        rows.append({"bug": res["key"], "plan": plan, "expect": want, "missed": missed, "findings": [f["kind"] for f in res["findings"]]})
    s = out["stats"]
    summary = {"bugs": len(rows), "all_caught": sum(1 for x in rows if not x["missed"]), "missed": missed_total,
               "mean_plan": round(sum(sizes) / max(1, len(sizes)), 1), "scenarios": nscen,
               "elements": f"{s['elementsLinked']}/{s['elements']}", "events": f"{s['eventsLinked']}/{s['events']}", "points": f"{s['pointsLinked']}/{s['points']}"}
    os.makedirs(os.path.dirname(a.out), exist_ok=True)
    json.dump({"summary": summary, "rows": rows}, open(a.out, "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    print(f"bugs {summary['bugs']}: all caught {summary['all_caught']}/{summary['bugs']}, missed {missed_total}, mean plan size {summary['mean_plan']}/{nscen}; "
          f"elements {summary['elements']}, events {summary['events']}, points {summary['points']}")
    for x in rows:
        if x["missed"]:
            print(f"  MISSED {x['bug']}: expected {x['expect']}, plan {x['plan']}")
    return 1 if missed_total else 0


if __name__ == "__main__":
    sys.exit(main())
