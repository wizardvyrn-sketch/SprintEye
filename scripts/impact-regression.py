#!/usr/bin/env python3
"""洗い出しの回帰検査（製品のコードで測る。MVP 順 2e）。

正解の機能拡張 4 件（prototype/truth-spike/cases.json）について、前後のソースを取り出し → 製品の解析部品（`trace analyze`）で解析 →
製品の洗い出し（`trace impact --analysis`）で順位づけ → 正解（前の版にあって、変更・削除された関数）の網羅率を測り、
試作の基準（prototype/truth-spike/regression-baseline.json）と比べる。

使い方: python scripts/impact-regression.py --repo <FocusCoach のリポジトリ> --work <作業フォルダ> [--reuse] [--comments]
終了コード: 0=合格 1=合格ライン割れ 2=準備の失敗
合格ライン（[仮案-20] の MVP）: 関数の網羅率の平均 60% 以上・最低 45% 以上、ファイルの網羅率の平均 85% 以上。
出力に関数名は含めない（件数だけ）。作業フォルダの JSON には関数名が入るので、リポジトリに入れない。FocusCoach は git archive / git log で読むだけ。
"""
import argparse
import json
import pathlib
import subprocess
import sys
import tarfile

ROOT = pathlib.Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "prototype" / "truth-spike"))
import commit_ids  # noqa: E402
CLI = ROOT / "src" / "TraceLoop.Cli"
CASES = ROOT / "prototype" / "truth-spike" / "cases.json"
BASELINE = ROOT / "prototype" / "truth-spike" / "regression-baseline.json"
PASS_FUNC_AVG, PASS_FUNC_MIN, PASS_FILE_AVG = 0.60, 0.45, 0.85


def run(cmd, **kw):
    return subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", **kw)


def extract(repo, rev, dest):
    dest.mkdir(parents=True, exist_ok=True)
    p = subprocess.Popen(["git", "-C", repo, "archive", commit_ids.rev(rev), "src"], stdout=subprocess.PIPE)
    with tarfile.open(fileobj=p.stdout, mode="r|") as t:
        t.extractall(dest, filter="data")
    p.stdout.read()
    if p.wait() != 0:
        raise RuntimeError(f"git archive {rev} 失敗")


def trace_dll():
    r = run(["dotnet", "build", "-c", "Release", "--nologo", "-v", "q"], cwd=CLI)
    if r.returncode != 0:
        raise RuntimeError("trace のビルドに失敗\n" + r.stdout[-1500:])
    return next(CLI.glob("bin/Release/*/trace.dll"))


def universe(a):
    return {s["symbol"]: s for s in a["symbols"] if s["kind"] == "関数" and not s.get("synthetic") and not s.get("generated")}


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--work", required=True)
    ap.add_argument("--reuse", action="store_true", help="取り出しと解析の結果があれば使う")
    ap.add_argument("--comments", action="store_true", help="語をコメントにも探す")
    ap.add_argument("--no-cochange", action="store_true")
    a = ap.parse_args()
    work = pathlib.Path(a.work)
    dll = trace_dll()
    cases = json.loads(CASES.read_text(encoding="utf-8"))["cases"]
    base = json.loads(BASELINE.read_text(encoding="utf-8"))["cases"]
    rows = []
    for c in cases:
        sha = c["sha"]
        files = {}
        for tag, rev in (("parent", sha + "^"), ("commit", sha)):
            d = work / f"{sha}-{tag}"
            out = work / f"{sha}-{tag}.json"
            if not (a.reuse and out.exists()):
                if d.exists():
                    import shutil
                    shutil.rmtree(d)
                extract(a.repo, rev, d)
                r = run(["dotnet", str(dll), "analyze", str(d), "--out", str(out)])
                if r.returncode != 0:
                    print("解析に失敗", sha, tag, r.stderr[-300:])
                    return 2
            files[tag] = json.loads(out.read_text(encoding="utf-8"))
        P, C = universe(files["parent"]), universe(files["commit"])
        truth = {k for k, s in P.items() if k not in C or C[k]["hash"] != s["hash"]}
        cmd = ["dotnet", str(dll), "impact", "--analysis", str(work / f"{sha}-parent.json"), "--repo", a.repo, "--at", commit_ids.rev(sha + "^"),
               "-k", c["starts"], "--json", "--top", "0"]
        if a.comments:
            cmd.append("--comments")
        if a.no_cochange:
            cmd.append("--no-cochange")
        r = run(cmd)
        if r.returncode != 0:
            print("impact に失敗", sha, r.stderr[-300:])
            return 2
        j = json.loads(r.stdout)
        top = [x for x in j["candidates"] if x["in_budget"]]
        hits = sum(1 for x in top if x["symbol"] in truth)
        tfiles = {P[k]["file"] for k in truth}
        fhits = len(tfiles & {x["file"] for x in top})
        rows.append({"sha": sha, "version": c["version"], "methods": len(P), "budget": j["budget"], "truth": len(truth), "hits": hits,
                     "tfiles": len(tfiles), "fhits": fhits, "starts": j["starts"], "base_hits": base.get(sha, {}).get("func_hits")})
    print("版     関数  予算  正解  入った(基準)  ファイル入った  起点")
    for r in rows:
        print(f"{r['version']:6} {r['methods']:4} {r['budget']:4} {r['truth']:4}  {r['hits']:3} ({r['base_hits']})     {r['fhits']}/{r['tfiles']}      {r['starts']}")
    fc = [r["hits"] / r["truth"] for r in rows if r["truth"]]
    tc = [r["fhits"] / r["tfiles"] for r in rows if r["tfiles"]]
    favg, fmin, tavg = sum(fc) / len(fc), min(fc), sum(tc) / len(tc)
    print(f"関数の網羅率: 平均 {100 * favg:.1f}%・最低 {100 * fmin:.1f}% / ファイルの網羅率: 平均 {100 * tavg:.1f}%   （試作の基準 64.0% / 58.3% / 86.4%）")
    ok = favg >= PASS_FUNC_AVG and fmin >= PASS_FUNC_MIN and tavg >= PASS_FILE_AVG
    print("合格ライン（関数 平均 60%・最低 45%、ファイル 平均 85%）:", "合格" if ok else "割れ")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main())
