#!/usr/bin/env python3
"""洗い出しの物差し（0.88A）: StateScope の過去の機能追加 11 件で、変わった製品の関数が予算の中に入る割合を測る。

  python3 scripts/impact-history-statescope.py --repo <StateScope の開発リポジトリ> --work <作業フォルダ> --trace <trace の実行ファイル>

前後の版を git archive で取り出し（読むだけ）→ `trace analyze` → 前の版で `trace impact`（共変更もその時点まで）→ 正解（前の版にあって、変わった・消えた、
tests/ の外の関数）の網羅率。起点の語は、コミットの題から結果を見る前に決めた 1〜2 語（途中で変えない）。
「テストも席に」は、テストの関数を分けない 0.88A までの動き（順位の上から同じ件数）。
版はコミットの題で探す（非公開の開発リポジトリのコミット番号はここに書かない）。作業フォルダの JSON には関数名が入るので、リポジトリに入れない。
"""
import argparse
import concurrent.futures as cf
import io
import json
import os
import shutil
import subprocess
import tarfile

CASES = [("1.61A", "commands"), ("1.47A", "verdict"), ("1.45A", "dialog"), ("1.44A", "modal,hidden"), ("1.43A", "parallel"), ("1.20A", "quiet"),
         ("1.18A", "first"), ("1.17A", "forbidden"), ("1.16A", "placeholder"), ("1.15A", "expect"), ("1.13A", "LogAdapter")]
OUTSIDE = ("prototype", "probes", "extensions")


def rev_of(repo, ver):
    out = subprocess.run(["git", "-C", repo, "log", "--format=%H", "-E", f"--grep=^(StateScope )?{ver}:"], capture_output=True, text=True, check=True).stdout.split()
    return out[-1] if out else None


def one(a, ver, kw):
    rev = rev_of(a.repo, ver)
    if rev is None:
        return ver, None
    fs = {}
    for tag, r in (("p", rev + "^"), ("c", rev)):
        d, o = f"{a.work}/{ver}-{tag}", f"{a.work}/{ver}-{tag}.json"
        shutil.rmtree(d, ignore_errors=True)
        tarfile.open(fileobj=io.BytesIO(subprocess.run(["git", "-C", a.repo, "archive", r], capture_output=True, check=True).stdout)).extractall(d, filter="data")
        for x in OUTSIDE:
            shutil.rmtree(f"{d}/{x}", ignore_errors=True)
        subprocess.run([a.trace, "analyze", d, "--out", o], check=True, capture_output=True)
        j = json.load(open(o, encoding="utf-8"))
        fs[tag] = {s["symbol"]: s for s in j["symbols"] if s["kind"] == "関数" and not s.get("synthetic") and not s.get("generated")}
    r = subprocess.run([a.trace, "impact", "--analysis", f"{a.work}/{ver}-p.json", "--repo", a.repo, "--at", rev + "^", "-k", kw, "--json", "--top", "100000"], capture_output=True, text=True, check=True)
    d = json.loads(r.stdout)
    test = lambda f: f.startswith("tests/")
    truth = {k for k, s in fs["p"].items() if (k not in fs["c"] or fs["c"][k]["hash"] != s["hash"]) and not test(s["file"])}
    files = {fs["p"][k]["file"] for k in truth}
    ranked, b = sorted(d["candidates"], key=lambda x: x["rank"]), d["budget"]
    rate = lambda top: (len({x["symbol"] for x in top} & truth) / len(truth), len({x["file"] for x in top} & files) / len(files))
    now = [x for x in ranked if x["in_budget"]]
    return ver, (kw, len(truth), sum(test(x["file"]) for x in now), rate(now), rate(ranked[:b]))


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for x in ("--repo", "--work", "--trace"):
        ap.add_argument(x, required=True)
    a = ap.parse_args()
    a.trace, a.work = os.path.abspath(a.trace), os.path.abspath(a.work)
    os.makedirs(a.work, exist_ok=True)
    with cf.ThreadPoolExecutor(3) as e:
        res = list(e.map(lambda c: one(a, *c), CASES))
    rows = [(v, r) for v, r in res if r]
    for v, r in res:
        print(f"{v:6} 版が見つからない" if r is None else f"{v:6} 起点 {r[0]:14} 正解 {r[1]:3}  予算の中のテスト {r[2]:3}  関数 {100 * r[3][0]:4.0f}%  テストも席に入れると {100 * r[4][0]:4.0f}%")
    for name, i in (("今の順位", 3), ("テストも席に", 4)):
        f, t = [r[i][0] for _, r in rows], [r[i][1] for _, r in rows]
        print(f"-> {name}: 関数 平均 {100 * sum(f) / len(f):.1f}%・最低 {100 * min(f):.0f}%、ファイル 平均 {100 * sum(t) / len(t):.1f}%（{len(rows)} 件）")
    return 0 if len(rows) == len(CASES) else 1


if __name__ == "__main__":
    raise SystemExit(main())
