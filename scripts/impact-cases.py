#!/usr/bin/env python3
"""任意の題材・任意のコミットで洗い出しを測る（impact-regression.py の汎用版。実データの使い心地の確認用）。

cases ファイル（JSON）: {"cases":[{"sha":"…","label":"…","starts":"語,語"（人が選んだ起点。省略可）,"request":"@commit"（依頼文。@commit ならコミットのメッセージ）}]}
起点は 2 通りで測る: ①人が選ぶ（starts） ②依頼文から固定の規則で自動（R-13 の規則: 語 = 英数字 3 文字以上・漢字/カタカナ 2 文字以上、
関数名または本文に合う関数が 1〜25 件の語だけ、合う件数の少ない順に最大 12）。
使い方: python scripts/impact-cases.py --repo <リポジトリ> --cases <cases.json> --work <作業フォルダ> [--reuse] [--no-cochange] [--src src]
出力に関数名は含めない（件数だけ）。作業フォルダの JSON には関数名が入るので、リポジトリに入れない。
"""
import argparse
import json
import pathlib
import re
import subprocess
import sys
import tarfile
import time

ROOT = pathlib.Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "prototype" / "truth-spike"))
import commit_ids  # noqa: E402
CLI = ROOT / "src" / "TraceLoop.Cli"
STOP = {"feat", "fix", "docs", "build", "test", "chore", "refactor", "the", "and", "for", "with", "from", "into", "that", "this", "not", "are",
        "local", "cloud", "app", "core", "cli", "doc", "dev", "poc", "ci"}


def run(cmd, **kw):
    return subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", **kw)


def extract(repo, rev, dest, src):
    dest.mkdir(parents=True, exist_ok=True)
    p = subprocess.Popen(["git", "-C", repo, "archive", commit_ids.rev(rev), src], stdout=subprocess.PIPE)
    with tarfile.open(fileobj=p.stdout, mode="r|") as t:
        t.extractall(dest, filter="data")
    p.stdout.read()
    if p.wait() != 0:
        raise RuntimeError(f"git archive {rev} 失敗")


def universe(a):
    return {s["symbol"]: s for s in a["symbols"] if s["kind"] == "関数" and not s.get("synthetic") and not s.get("generated")}


def short(sym):
    return ".".join(sym.split("(")[0].split(".")[-2:])


def auto_starts(text, P, max_hits=25, max_words=12):
    cand, seen = [], set()
    for m in re.finditer(r"[A-Za-z][A-Za-z0-9]{2,}|[一-鿿゠-ヿー]{2,}", text):
        w = m.group(0)
        if w.lower() not in seen:
            seen.add(w.lower())
            cand.append(w)

    def hits(w):
        lw = w.lower()
        return sum(1 for s in P.values() if lw in short(s["symbol"]).lower() or lw in (s.get("terms") or ""))

    scored = [(w, hits(w)) for w in cand if w.lower() not in STOP]
    scored = [x for x in scored if 1 <= x[1] <= max_hits]
    scored.sort(key=lambda x: (x[1], x[0]))
    return [w for w, _ in scored[:max_words]], len(cand)


def measure(dll, work, sha, parent_json, repo, at, starts, P, truth, no_cc):
    cmd = ["dotnet", str(dll), "impact", "--analysis", str(parent_json), "--repo", repo, "--at", commit_ids.rev(at), "-k", ",".join(starts), "--json", "--top", "0"]
    if no_cc:
        cmd.append("--no-cochange")
    r = run(cmd)
    if r.returncode != 0:
        return None
    j = json.loads(r.stdout)
    top = [x for x in j["candidates"] if x["in_budget"]]
    hits = sum(1 for x in top if x["symbol"] in truth)
    tfiles = {P[k]["file"] for k in truth}
    return {"hits": hits, "fhits": len(tfiles & {x["file"] for x in top}), "tfiles": len(tfiles), "budget": j["budget"], "starts": j["starts"], "nstart_words": len(starts)}


def main():
    sys.stdout.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--cases", required=True)
    ap.add_argument("--work", required=True)
    ap.add_argument("--src", default="src")
    ap.add_argument("--reuse", action="store_true")
    ap.add_argument("--no-cochange", action="store_true")
    a = ap.parse_args()
    work = pathlib.Path(a.work)
    work.mkdir(parents=True, exist_ok=True)
    r = run(["dotnet", "build", "-c", "Release", "--nologo", "-v", "q"], cwd=CLI)
    if r.returncode != 0:
        print("trace のビルドに失敗")
        return 2
    dll = next(CLI.glob("bin/Release/*/trace.dll"))
    cases = json.loads(pathlib.Path(a.cases).read_text(encoding="utf-8"))["cases"]
    print("題材のコミット  関数 予算 正解 | 人の起点: 入った ファイル 起点関数数 | 自動の起点: 語数 入った ファイル 起点関数数 | 解析(秒) 入力の品質")
    sums = {"h": [], "a": []}
    for c in cases:
        sha = c["sha"]
        files, secs, level = {}, 0.0, "?"
        for tag, rev in (("parent", sha + "^"), ("commit", sha)):
            d, out = work / f"{sha}-{tag}", work / f"{sha}-{tag}.json"
            if not (a.reuse and out.exists()):
                if d.exists():
                    import shutil
                    shutil.rmtree(d)
                extract(a.repo, rev, d, a.src)
                t0 = time.time()
                rr = run(["dotnet", str(dll), "analyze", str(d), "--out", str(out)])
                secs = time.time() - t0
                if rr.returncode != 0:
                    print("解析に失敗", sha, tag, rr.stderr[-300:])
                    return 2
            files[tag] = json.loads(out.read_text(encoding="utf-8"))
        level = files["parent"]["input"]["level"]
        P, C = universe(files["parent"]), universe(files["commit"])
        truth = {k for k, s in P.items() if k not in C or C[k]["hash"] != s["hash"]}
        pj = work / f"{sha}-parent.json"
        text = c.get("request", "")
        if text == "@commit":
            text = run(["git", "-C", a.repo, "log", "-1", "--format=%B", commit_ids.rev(sha)]).stdout
        cols = []
        for mode in ("h", "a"):
            if mode == "h":
                starts = [w.strip() for w in c.get("starts", "").split(",") if w.strip()]
            else:
                starts, _ = auto_starts(text, P)
            m = measure(dll, work, sha, pj, a.repo, sha + "^", starts, P, truth, a.no_cochange) if starts else None
            cols.append(m)
            if m and truth:
                sums[mode].append((m["hits"] / len(truth), m["fhits"] / m["tfiles"]))
        def fmt(m, auto):
            if m is None:
                return "起点なし" if auto else "—"
            return (f"語{m['nstart_words']} " if auto else "") + f"{m['hits']}/{len(truth)} {m['fhits']}/{m['tfiles']} 起点{m['starts']}"
        print(f"{c['label']:10} {len(P):4} {cols[0]['budget'] if cols[0] else (cols[1]['budget'] if cols[1] else 0):3} {len(truth):3} | {fmt(cols[0], False)} | {fmt(cols[1], True)} | {secs:.0f} {level}")
    for mode, name in (("h", "人の起点"), ("a", "自動の起点")):
        s = sums[mode]
        if s:
            print(f"{name}: 関数 平均 {100 * sum(x for x, _ in s) / len(s):.1f}%・最低 {100 * min(x for x, _ in s):.1f}% / ファイル 平均 {100 * sum(y for _, y in s) / len(s):.1f}%（{len(s)} 件）")
    return 0


if __name__ == "__main__":
    sys.exit(main())
