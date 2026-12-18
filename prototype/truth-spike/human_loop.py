#!/usr/bin/env python3
"""人の判定を起点に戻す洗い出しの実験(R-12、使い捨て)。

問い: 振り分けの途中で人が「対象」と判定した候補を新しい起点として順位を並べ直すと、**同じ人の手間（見る件数）**で、
実際の変更箇所をどれだけ多く拾えるか。今の洗い出しは、最初のキーワードだけから 1 回並べる(関数の網羅 64%)。

模擬:
  - 人は 1 回に r 件を見て、各候補を「対象／対象外」と判定する（正解 = 対象。noise の確率で判定を間違える）
  - 見る件数の合計は予算 T（全体の 20% かつ 60 件以下）に固定 = 今の測定と同じ手間
  - feedback なし: 最初の順位の上位 T 件（今の方式。r に依らない）
  - feedback あり: 1 回ごとに、「対象」と判定されたものを起点に加えて信号を計算し直し、まだ見ていない上位 r 件を見る
      add = 起点からの信号に、対象からの信号(呼び出しの距離・同じ型/ファイル・共有するデータ/型・共変更)を wconf 倍して足す
      neg = さらに、直接つながる「対象外」の数に応じて減点
使い方: python human_loop.py <features のフォルダ(--features の出力。edges・dataSet を含む版)> <FocusCoach のリポジトリ>
出力に関数名は含めない(件数と割合だけ)。FocusCoach は git log を読むだけ。
"""
import collections
import math
import pathlib
import random
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import json  # noqa: E402

import analyze_signals as A  # noqa: E402
import commit_ids  # noqa: E402

CASES = [("fc09", "0.7A"), ("fc14", "0.10A"), ("fc15", "0.11A"), ("fc16", "0.12A")]
W = {**A.BASE, "wire": 6, "cc": 8}
SIGS = ("graph", "tp", "fl", "data", "types", "cc")   # 起点からの信号（人の判定で起点が増えると変わる）


class Case:
    def __init__(self, feat_dir, repo, sha):
        j = json.loads((pathlib.Path(feat_dir) / f"{sha}.json").read_text(encoding="utf-8"))
        self.ms = j["methods"]
        n = len(self.ms)
        self.nb = [set() for _ in range(n)]
        for a, b in j["edges"]:
            self.nb[a].add(b)
            self.nb[b].add(a)
        self.df_data = collections.Counter(x for m in self.ms for x in m["dataSet"])
        self.df_type = collections.Counter(x for m in self.ms for x in m["typeSet"])
        for i, m in enumerate(self.ms):
            m["tie"] = A.hash_str(m["key"])
        self.base = [i for i, m in enumerate(self.ms) if m["name"] or m["body"]]
        self.truth = [bool(m["truth"]) for m in self.ms]
        self.budget = A.budget(self.ms)
        out = subprocess.run(["git", "-C", repo, "log", "--name-only", "--format=@%H", commit_ids.rev(sha + "^")], capture_output=True, text=True, encoding="utf-8", check=True).stdout
        self.commits, cur = [], None
        for line in out.splitlines():
            if line.startswith("@"):
                cur = set(); self.commits.append(cur)
            elif line.strip().endswith(".cs"):
                cur.add(line.strip())

    def cc(self, files):
        c = collections.Counter()
        for fs in self.commits:
            if len(fs) > 30 or not fs & files:
                continue
            for f in fs - files:
                c[f] += 1.0 / len(fs)
        return c

    def feats(self, S):
        """起点の集合 S（関数の添字）からの信号。truth-spike の特徴量と同じ定義（距離は 3 まで）。"""
        ms = self.ms
        dist = {i: 0 for i in S}
        fr = list(S)
        for d in range(1, 4):
            nx = []
            for i in fr:
                for j in self.nb[i]:
                    if j not in dist:
                        dist[j] = d; nx.append(j)
            fr = nx
        types = {ms[i]["type"] for i in S}
        files = {ms[i]["file"] for i in S}
        data = {x for i in S for x in ms[i]["dataSet"]}
        trefs = {x for i in S for x in ms[i]["typeSet"]}
        cc = self.cc(files)
        out = []
        for i, m in enumerate(ms):
            out.append({
                "dist": dist.get(i, -1), "sameType": m["type"] in types, "sameFile": m["file"] in files,
                "data": sum(2.0 / math.sqrt(self.df_data[x]) for x in m["dataSet"] if x in data),
                "types": sum(1.0 / math.sqrt(self.df_type[x]) for x in m["typeSet"] if x in trefs),
                "cc": cc.get(m["file"], 0.0),
            })
        return out


def score_from(case, base_f, conf_f, wconf, neg):
    ms = case.ms
    sc = []
    for i, m in enumerate(ms):
        mm = {**m, **base_f[i]}
        c = A.contributions(mm, W)
        s = sum(c.values())
        if conf_f is not None:
            cf = A.contributions({**m, "name": False, "body": False, "hub": False, "wire": False, **conf_f[i]}, W)
            s += wconf * sum(cf.get(k, 0.0) for k in SIGS)
        sc.append(s)
    if neg:
        for i, pen in neg.items():
            sc[i] -= pen
    return sc


def simulate(case, r, feedback, wconf=1.0, neg_w=0.0, noise=0.0, seed=0, explore=0.0):
    ms, n, T = case.ms, len(case.ms), case.budget
    base_f = case.feats(case.base)
    rnd = random.Random(seed)
    static_sc = score_from(case, base_f, None, 0, None)
    judged, shown, confirmed, rejected = {}, [], [], []
    while len(shown) < T:
        if feedback and confirmed:
            conf_f = case.feats(confirmed)
            neg = None
            if neg_w and rejected:
                rej = set(rejected)
                neg = {i: min(3.0, neg_w * sum(1 for j in case.nb[i] if j in rej)) for i in range(n)}
                neg = {i: p for i, p in neg.items() if p}
            sc = score_from(case, base_f, conf_f, wconf, neg)
        else:
            sc = score_from(case, base_f, None, 0, None)
        order = sorted((i for i in range(n) if i not in judged), key=lambda i: (-sc[i], ms[i]["tie"]))
        k = min(r if feedback else T, T - len(shown))
        take = order[:k]
        if feedback and explore:
            # 探索: 1 回の件数の explore 割は、最初の順位（人の判定を使わない）の続きから取る。1 つの型・ファイルに寄るのを防ぐ
            ke = max(1, round(k * explore))
            static = sorted((i for i in range(n) if i not in judged), key=lambda i: (-static_sc[i], ms[i]["tie"]))
            pick = static[:ke]
            take = pick + [i for i in order if i not in pick][: k - len(pick)]
        for i in take:
            ok = case.truth[i]
            if noise and rnd.random() < noise:
                ok = not ok
            judged[i] = ok
            shown.append(i)
            (confirmed if ok else rejected).append(i)
    hits = sum(case.truth[i] for i in shown)
    tf = {ms[i]["file"] for i in range(n) if case.truth[i]}
    fhit = len(tf & {ms[i]["file"] for i in shown})
    return hits / sum(case.truth), fhit / len(tf)


def avg(vals):
    return sum(vals) / len(vals)


def main():
    feat, repo = sys.argv[1], sys.argv[2]
    cases = [(Case(feat, repo, sha), ver) for sha, ver in CASES]
    # 起点からの信号の再現（truth-spike の特徴量と一致するか）
    bad = 0
    for c, ver in cases:
        f = c.feats(c.base)
        for i, m in enumerate(c.ms):
            if f[i]["dist"] != m["dist"] or f[i]["sameType"] != m["sameType"] or abs(f[i]["data"] - m["data"]) > 1e-6 or abs(f[i]["types"] - m["types"]) > 1e-6:
                bad += 1
    print(f"信号の再現チェック: truth-spike の特徴量との不一致 {bad} 件（0 が正しい）")

    def run(label, **kw):
        res = []
        for c, _ in cases:
            seeds = range(8) if kw.get("noise") else [0]
            vals = [simulate(c, seed=s, **kw) for s in seeds]
            res.append((avg([v[0] for v in vals]), avg([v[1] for v in vals])))
        fa = [x[0] for x in res]; fl = [x[1] for x in res]
        print(f"  {label:44}" + " ".join(f"{100 * x:4.0f}" for x in fa) + f" | 関数 平均 {100 * avg(fa):4.1f}% 最低 {100 * min(fa):3.0f}% | ファイル 平均 {100 * avg(fl):4.1f}%")
        return avg(fa), avg(fl)

    print("列: " + " ".join(v for _, v in cases) + "（関数の網羅率%）。人の手間 = 予算 T 件を見る（今の測定と同じ）")
    print("\n[基準] フィードバックなし（今の方式）")
    base = run("最初の順位の上位 T 件", r=1000, feedback=False)
    print("\n[提案] 判定が正しい人（oracle）。1 回に見る件数 r を変える。add = 起点に加える（wconf 倍）")
    for r in (30, 20, 10, 5):
        run(f"add wconf=1.0  r={r}", r=r, feedback=True, wconf=1.0)
    print("\n  wconf（対象からの信号の重み）を変える（r=10）")
    for w in (0.25, 0.5, 1.0, 2.0):
        run(f"add wconf={w}  r=10", r=10, feedback=True, wconf=w)
    print("\n  「対象外」からの減点（neg）（r=10, wconf=1.0）")
    for nw in (0.5, 1.0, 2.0):
        run(f"add + neg={nw}  r=10", r=10, feedback=True, wconf=1.0, neg_w=nw)
    print("\n[現実] 人の判定の間違い（noise。8 回の平均）。add wconf=1.0, r=10")
    for p in (0.0, 0.1, 0.2, 0.3):
        run(f"noise={p}", r=10, feedback=True, wconf=1.0, noise=p)
    print("\n[手間を増やした場合] 見る件数を T の倍率で増やす。今の方式（1 回で並べる）と、判定を戻す方式の比べ")
    t0 = [c.budget for c, _ in cases]
    for mult in (1.0, 1.5, 2.0, 3.0):
        for (c, _), t in zip(cases, t0):
            c.budget = int(t * mult)
        run(f"今の方式                x{mult}", r=1000, feedback=False)
        run(f"add wconf=1.0 neg=1.0  r=10 x{mult}", r=10, feedback=True, wconf=1.0, neg_w=1.0)
        run(f"add wconf=0.5          r=10 x{mult}", r=10, feedback=True, wconf=0.5)
    for (c, _), t in zip(cases, t0):
        c.budget = t
    print("\n[探索の混ぜ込み] 1 回の件数の一部を、最初の順位の続きから取る（add wconf=1.0 neg=1.0 r=10）。関数・ファイルの網羅")
    for mult in (1.0, 2.0):
        for (c, _), t in zip(cases, t0):
            c.budget = int(t * mult)
        for ex in (0.0, 0.2, 0.4):
            run(f"explore={ex}  x{mult}", r=10, feedback=True, wconf=1.0, neg_w=1.0, explore=ex)
    for (c, _), t in zip(cases, t0):
        c.budget = t
    print("\n[1 件ごとの差] 今の方式からの関数の網羅の差（件数）。add wconf=1.0 neg=1.0 r=10, 倍率 1.0")
    for c, ver in cases:
        t = sum(c.truth)
        d = simulate(c, r=10, feedback=True, wconf=1.0, neg_w=1.0)[0] * t - simulate(c, r=1000, feedback=False)[0] * t
        print(f"  {ver}: {d:+.0f} 件（正解 {t} 件）")
    print(f"\n（基準 {100 * base[0]:.1f}% からの差が提案の効果）")


if __name__ == "__main__":
    main()
