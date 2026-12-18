#!/usr/bin/env python3
"""洗い出しの順位の説明(`trace impact --explain` の原型、R-11、spec 04 §4.3)。

使い方: python explain.py <features のフォルダ> <sha> [--top N] [--fn <部分一致>] [--missed] [--truth]
  既定      予算（全体の 20% かつ 60 件以下）の境界の前後と上位の内訳
  --top N   上位 N 件の内訳
  --fn S    名前に S を含む関数の「なぜこの順位か・なぜ入らないか」
  --missed  正解なのに予算に入らなかった関数の「なぜ入らなかったか」（--truth が要る = 測定のときだけ）
  --truth   正解の印を出す（測定用。製品の洗い出しには正解が無いので出さない）
信号ごとの寄与は run_regression.py と同じ式（analyze_signals.contributions）。順位・スコアはその和で、同点は名前と無関係な
固定のハッシュで崩す。**出力には関数名が入る（端末だけ。ログ・ファイルに書かない: spec 08 §8.1.3）。**
"""
import argparse
import json
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import analyze_signals as A  # noqa: E402

LABEL = {
    "name": "名前に起点のキーワード", "body": "本文に起点のキーワード", "graph": "呼び出しの距離", "tp": "起点と同じ型",
    "fl": "起点と同じファイル", "data": "共有するデータ", "types": "共有する型", "hub": "多くから呼ばれる（減点）",
    "wire": "配線の規則（入口）", "cc": "過去に一緒に変わったファイル",
}
ORDER = ["name", "body", "graph", "tp", "fl", "data", "types", "wire", "cc", "hub"]


def short(key):
    k = key.split("(")[0]
    return ".".join(k.split(".")[-2:])


def detail(m, c):
    """信号の寄与を人が読む形に。0 の信号は出さない（足りない信号は別に出す）。"""
    out = []
    for k in ORDER:
        v = c.get(k, 0)
        if not v:
            continue
        extra = ""
        if k == "graph":
            extra = f"（距離 {m['dist']}）"
        elif k == "data":
            extra = f"（共有の強さ {m['data']:.1f}、上限 6）"
        elif k == "types":
            extra = f"（共有の強さ {m['types']:.1f}、上限 3）"
        elif k == "cc":
            extra = f"（共変更 {m['cc']:.2f}）"
        out.append(f"{LABEL[k]}{extra} {v:+.1f}")
    return " / ".join(out) if out else "（寄与する信号なし）"


def missing(m, w):
    """寄与が 0 の信号と、あれば最大どれだけ増えたか（なぜ上がらないかの手がかり）。"""
    gaps = []
    if not m["name"] and not m["body"]:
        gaps.append(f"起点のキーワードに合わない（名前なら最大 +{w['name']}、本文なら +{w['body']}）")
    if m["dist"] == 0:
        gaps.append("起点から呼び出しで届かない（距離の信号なし）")
    if m["sameType"] == 0 and m["sameFile"] == 0:
        gaps.append("起点と同じ型・ファイルではない")
    if m["data"] == 0:
        gaps.append("起点とデータを共有しない")
    if not m["wire"]:
        gaps.append("配線の規則（入口）に合わない")
    if m["cc"] == 0:
        gaps.append("過去に起点と一緒に変わっていない")
    return gaps


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("feat")
    ap.add_argument("sha")
    ap.add_argument("--top", type=int, default=0)
    ap.add_argument("--fn")
    ap.add_argument("--missed", action="store_true")
    ap.add_argument("--truth", action="store_true")
    ap.add_argument("--repo", default="C:/Users/<user>/FocusCoach", help="共変更の信号に使う Git のリポジトリ（読むだけ）")
    a = ap.parse_args()
    if a.missed:
        a.truth = True
    A.FEAT, A.REPO, A.CASES = pathlib.Path(a.feat), a.repo, [(a.sha, a.sha)]
    ms = A.load()[a.sha]
    w = {**A.BASE, "wire": 6, "cc": 8}
    rk = A.ranked(ms, w)
    n = A.budget(ms)
    rank = {id(m): i + 1 for i, m in enumerate(rk)}
    cut = A.score(rk[n - 1], w)
    nxt = A.score(rk[n], w) if n < len(rk) else None
    print(f"全体 {len(ms)} 関数 / 予算 {n} 件（全体の 20% かつ 60 件以下）。境界の {n} 位のスコア {cut:.1f}"
          + (f"、{n + 1} 位は {nxt:.1f}" if nxt is not None else "") + "。同点は固定のハッシュで崩す")

    def row(m):
        c = A.contributions(m, w)
        s = A.score(m, w)
        r = rank[id(m)]
        mark = ("正解 " if m["truth"] else "     ") if a.truth else ""
        inout = "入る" if r <= n else "入らない"
        print(f"{r:4}位 {s:6.1f} {inout:4} {mark}{short(m['key'])}")
        print(f"        {detail(m, c)}")
        if r > n:
            gap = cut - s
            print(f"        入るには境界まで あと {gap:.1f}（同点なら固定のハッシュ順）。足りない信号: " + ("; ".join(missing(m, w)) or "なし"))

    if a.fn:
        hits = [m for m in rk if a.fn.lower() in m["key"].lower()]
        print(f"\n「{a.fn}」に合う {len(hits)} 件:")
        for m in hits[:20]:
            row(m)
    elif a.missed:
        miss = [m for m in rk if m["truth"] and rank[id(m)] > n]
        print(f"\n正解 {sum(m['truth'] for m in ms)} 件のうち、予算に入らなかった {len(miss)} 件:")
        for m in miss:
            row(m)
        # 入らなかった理由の集計（どの信号が欠けていたか）
        import collections
        cnt = collections.Counter(g.split("（")[0] for m in miss for g in missing(m, w))
        print("\n欠けていた信号の集計（入らなかった正解の中で）:")
        for g, k in cnt.most_common():
            print(f"  {k:3} 件: {g}")
    else:
        top = a.top or 10
        print(f"\n上位 {top} 件:")
        for m in rk[:top]:
            row(m)
        print(f"\n境界の前後（{n - 1}〜{n + 2} 位）:")
        for m in rk[max(0, n - 2):n + 2]:
            row(m)


if __name__ == "__main__":
    main()
