#!/usr/bin/env python3
"""truth-spike の --features の出力を集計する(使い捨て)。

使い方: python analyze_signals.py <features のフォルダ> <FocusCoach のリポジトリ>

- 配線の規則(wire)、Git の共変更(cc。ファイル単位)を信号に足した網羅率
- ファイル単位の候補(関数のスコアをファイルにまとめて順位づけ)
- 重みの調整は 1 件を除いて調整 → 除いた 1 件で測る(leave-one-out)。全件で調整した値は過学習になる
FocusCoach のリポジトリは git log を読むだけ。出力に関数名は含めない(入らなかった正解の件数のみ)。
"""
import collections
import itertools
import json
import math
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import commit_ids  # noqa: E402

CASES = [("fc09", "0.7A"), ("fc14", "0.10A"), ("fc15", "0.11A"), ("fc16", "0.12A")]
# 単体実行では引数から、run_regression.py からはモジュールとして使う(FEAT・REPO を代入してから呼ぶ)
FEAT = pathlib.Path(sys.argv[1]) if len(sys.argv) > 2 else None
REPO = sys.argv[2] if len(sys.argv) > 2 else None


def cochange(rev, start_files):
    """rev より前のコミットで、起点のファイルと一緒に変わったファイルの重み(ファイル単位)。"""
    out = subprocess.run(["git", "-C", REPO, "log", "--name-only", "--format=@%H", commit_ids.rev(rev)],
                         capture_output=True, text=True, encoding="utf-8", check=True).stdout
    commits, cur = [], None
    for line in out.splitlines():
        if line.startswith("@"):
            cur = set()
            commits.append(cur)
        elif line.strip() and line.endswith(".cs"):
            cur.add(line.strip())
    starts = set(start_files)
    cc = collections.Counter()
    for files in commits:
        if len(files) > 30 or not files & starts:  # 最初の足場のような大きなコミットは除く
            continue
        for f in files - starts:
            cc[f] += 1.0 / len(files)
    return cc


def load():
    data = {}
    for sha, ver in CASES:
        j = json.loads((FEAT / f"{sha}.json").read_text(encoding="utf-8"))
        cc = cochange(sha + "^", j["startFiles"])
        ms = j["methods"]
        for m in ms:
            m["cc"] = cc.get(m["file"], 0.0)
            # 同点を崩す、名前と無関係で固定の値
            m["tie"] = hash_str(m["key"])
        data[ver] = ms
    return data


def hash_str(s):
    h = 2166136261
    for b in s.encode("utf-8"):
        h = ((h ^ b) * 16777619) & 0xFFFFFFFF
    return h


BASE = dict(name=10, body=6, graph=4, tp=2, fl=1, data=1, types=1, hub=3, wire=0, cc=0)


def contributions(m, w):
    """信号ごとの寄与(score の内訳)。--explain(explain.py)が同じ式を使うので、score はこの和。"""
    c = {}
    c["name" if m["name"] else "body"] = w["name"] if m["name"] else w["body"] if m["body"] else 0
    if m["dist"] > 0:
        c["graph"] = w["graph"] / m["dist"]
    c["tp"] = w["tp"] * m["sameType"]
    c["fl"] = w["fl"] * m["sameFile"]
    c["data"] = w["data"] * min(6, m["data"])
    c["types"] = w["types"] * min(3, m["types"])
    if m["hub"]:
        c["hub"] = -w["hub"]
    if m["wire"]:
        c["wire"] = w["wire"]
    c["cc"] = w["cc"] * m["cc"]
    return c


def score(m, w):
    return sum(contributions(m, w).values())


def ranked(ms, w):
    return sorted(ms, key=lambda m: (-score(m, w), m["tie"]))


def budget(ms):
    return min(int(len(ms) * 0.2), 60)


def func_cov(ms, w, n=None):
    t = sum(m["truth"] for m in ms)
    n = n or budget(ms)
    return sum(m["truth"] for m in ranked(ms, w)[:n]) / t


def file_cov(ms, w, n=None):
    """上位 n 関数に現れたファイルが、正解のファイルをどれだけ含むか。"""
    tf = {m["file"] for m in ms if m["truth"]}
    n = n or budget(ms)
    return len(tf & {m["file"] for m in ranked(ms, w)[:n]}) / len(tf)


def file_rank_cov(ms, w, frac=0.2):
    """関数のスコアをファイルにまとめ(上位 3 関数の和)、ファイルの上位 frac に正解のファイルが入る割合。"""
    by = collections.defaultdict(list)
    for m in ms:
        by[m["file"]].append(score(m, w))
    fs = sorted(by, key=lambda f: (-sum(sorted(by[f], reverse=True)[:3]), hash_str(f)))
    n = max(1, math.ceil(len(fs) * frac))
    tf = {m["file"] for m in ms if m["truth"]}
    return len(tf & set(fs[:n])) / len(tf), n, len(fs)


def show(name, data, w):
    fc = {v: func_cov(ms, w) for v, ms in data.items()}
    tc = {v: file_cov(ms, w) for v, ms in data.items()}
    avg = lambda d: sum(d.values()) / len(d)
    print(f"{name:34}" + " ".join(f"{100 * x:4.0f}" for x in fc.values()) + f" | 平均 {100 * avg(fc):3.0f}% | 最低 {100 * min(fc.values()):3.0f}% | ファイル " +
          " ".join(f"{100 * x:4.0f}" for x in tc.values()) + f" | 平均 {100 * avg(tc):3.0f}%")


GRID = dict(name=[10], body=[3, 6, 10], graph=[0, 2, 4, 8], tp=[0, 1], fl=[0, 1], data=[0, 0.5, 1, 2], types=[0, 1], hub=[0, 3], wire=[0, 3, 6], cc=[0, 2, 8])


def tune(train):
    keys = list(GRID)
    best, best_v = None, -1
    for vals in itertools.product(*GRID.values()):
        w = dict(zip(keys, vals))
        v = sum(func_cov(ms, w) for ms in train)
        if v > best_v:
            best, best_v = w, v
    return best


def main():
    data = load()
    print("予算 = 全体の 20% かつ 60 件以下:", {v: f"{budget(ms)}/{len(ms)} 関数" for v, ms in data.items()})
    print("配線の規則に合う関数:", {v: f"{sum(m['wire'] for m in ms)} 件(うち正解 {sum(m['wire'] and m['truth'] for m in ms)})" for v, ms in data.items()})
    print("列: " + " ".join(data) + "(関数の網羅率%) / 同じくファイルの網羅率%")
    show("既存の重み(0.12A と同じ)", data, BASE)
    show("+ 配線", data, {**BASE, "wire": 6})
    show("+ 共変更", data, {**BASE, "cc": 8})
    show("+ 配線 + 共変更", data, {**BASE, "wire": 6, "cc": 8})

    print("\nファイル単位の候補(ファイルの上位 20%):")
    for name, w in (("既存の重み", BASE), ("+ 配線 + 共変更", {**BASE, "wire": 6, "cc": 8})):
        r = {v: file_rank_cov(ms, w) for v, ms in data.items()}
        print(f"  {name:20}" + " ".join(f"{v} {100 * c:.0f}%({n}/{t} ファイル)" for v, (c, n, t) in r.items()) + f" | 平均 {100 * sum(c for c, _, _ in r.values()) / len(r):.0f}%")

    print("\n重みの調整(1 件を除いて調整し、除いた 1 件で測る):")
    res, fres = {}, {}
    for v in data:
        train = [ms for k, ms in data.items() if k != v]
        w = tune(train)
        res[v] = func_cov(data[v], w)
        fres[v] = file_cov(data[v], w)
        print(f"  {v}: 検証 関数 {100 * res[v]:.0f}%・ファイル {100 * fres[v]:.0f}%(学習 {100 * sum(func_cov(ms, w) for ms in train) / 3:.0f}%) 重み {w}")
    print(f"  平均: 関数 {100 * sum(res.values()) / 4:.0f}%・ファイル {100 * sum(fres.values()) / 4:.0f}%")


if __name__ == "__main__":
    main()
