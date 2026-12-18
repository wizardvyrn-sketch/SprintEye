#!/usr/bin/env python3
"""関数以外の候補の網羅（R-14、使い捨て）。

実際の変更に含まれる関数以外のファイル（文書・テスト・XAML・設定・データの型など）を、関数の候補（予算の上位 B 件）から
単純な規則（テキストの参照）で候補にできるかを測る。規則は固定で、題材ごとに調整しない:
  文書   親の版の docs/ と *.md のうち、上位 B 件の関数名（6 文字以上）・型名・起点のキーワードを多く含む順（上位 20% を候補）
  テスト 親の版の tests/ のファイルのうち、上位 B 件の関数名・型名を多く含む順（上位 20% を候補）
  XAML   コードビハインド（同名 .xaml.cs）に上位 B 件の関数がある XAML、または上位 B 件の関数名（ハンドラ）を含む XAML（全 XAML のうち該当するもの）
  設定・その他 / C# のデータの型（関数に変更がないファイル）: 件数だけ（候補の規則を持たない）
使い方: python nonfunc_cov.py <features のフォルダ> <sha:ver[:起点のキーワード],...> <リポジトリ>
出力に名前は含めない（件数と割合のみ）。
"""
import collections
import pathlib
import re
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import analyze_signals as A  # noqa: E402
import commit_ids  # noqa: E402

W = {**A.BASE, "wire": 6, "cc": 8}
USE_HIST = "--hist" in sys.argv


def git(repo, *args):
    return subprocess.run(["git", "-C", repo, *commit_ids.revs(args)], capture_output=True, text=True, encoding="utf-8", errors="replace").stdout


def category(path):
    p = path.replace("\\", "/")
    low = p.lower()
    if low.endswith(".xaml"):
        return "xaml"
    if low.startswith("tests/") or "/tests/" in low:
        return "test"
    if low.startswith("docs/") or low.endswith(".md"):
        return "doc"
    if low.endswith(".cs"):
        return "cs"
    return "other"


def names_of(ms, top):
    simple, types = set(), set()
    for m in top:
        k = m["key"].split("(")[0]
        n = k[k.rfind(".") + 1:]
        if len(n) >= 6:
            simple.add(n)
        t = m["type"].split(".")[-1] if m.get("type") else ""
        if len(t) >= 5:
            types.add(t)
    return simple, types


def main():
    args_ = [a for a in sys.argv[1:] if not a.startswith("--")]
    feat, specs, repo = args_[0], [c.split(":") for c in args_[1].split(",")], args_[2]
    A.FEAT, A.REPO, A.CASES = pathlib.Path(feat), repo, [(c[0], c[1]) for c in specs]
    data = A.load()
    tot = collections.Counter(); hit = collections.Counter(); cand = collections.Counter(); pool = collections.Counter()
    print(f"{'版':7} | {'文書 (変更/全体 → 候補中)':26} | {'テスト':26} | {'XAML':24} | 関数のあるファイル以外の C# | 設定その他")
    for c in specs:
        sha, ver = c[0], c[1]
        kws = [w for w in (c[2].split("+") if len(c) > 2 else []) if len(w) >= 3]
        ms = data[ver]
        top = A.ranked(ms, W)[: A.budget(ms)]
        simple, types = names_of(ms, top)
        funcfiles = {m["file"] for m in ms if m["truth"]}
        changed = [l.split("\t")[1] for l in git(repo, "diff", "--name-status", "--no-renames", sha + "^", sha).splitlines() if l.startswith("M\t") or l.startswith("D\t")]
        added = [l.split("\t")[1] for l in git(repo, "diff", "--name-status", "--no-renames", sha + "^", sha).splitlines() if l.startswith("A\t")]
        tree = git(repo, "ls-tree", "-r", "--name-only", sha + "^").splitlines()
        # 履歴の信号: 直近 20 コミットのうち 30% 以上で変わっている文書・テスト（バージョン履歴・計画など、毎回触る文書）
        recent = [set(b.splitlines()) - {""} for b in git(repo, "log", "-20", "--pretty=format:@@", "--name-only", sha + "^").split("@@")[1:]]
        often = {f for f in {x for r in recent for x in r} if sum(f in r for r in recent) >= max(2, round(0.3 * len(recent)))} if USE_HIST else set()
        row = {}
        for cat in ("doc", "test", "xaml"):
            pool_files = [f for f in tree if category(f) == cat and (cat != "test" or f.lower().endswith((".cs", ".txt")))]
            if cat == "doc":
                pool_files = [f for f in pool_files if f.lower().endswith(".md")]
            truth_files = {f for f in changed if category(f) == cat}
            scored = []
            for f in pool_files:
                text = git(repo, "show", f"{sha}^:{f}")
                low = text.lower()
                s = sum(1 for n in simple if n in text) + sum(1 for t in types if t in text) + sum(2 for w in kws if w.lower() in low)
                if cat == "xaml":
                    code = f + ".cs"
                    s += 3 if any(m["file"].endswith(code) for m in top) else 0
                s += 3 if f in often else 0
                scored.append((s, A.hash_str(f), f))
            scored.sort(key=lambda x: (-x[0], x[1]))
            if cat == "xaml":
                chosen = {f for s, _, f in scored if s > 0}
            else:
                n = max(1, round(len(pool_files) * 0.2))
                chosen = {f for s, _, f in scored[:n] if s > 0}
            h = len(truth_files & chosen)
            tot[cat] += len(truth_files); hit[cat] += h; cand[cat] += len(chosen); pool[cat] += len(pool_files)
            row[cat] = f"{h}/{len(truth_files)} / {len(pool_files)} → {len(chosen)}"
        cs_only = [f for f in changed if category(f) == "cs" and f not in funcfiles]
        # C# のデータの型（関数に変更がないファイル）: 上位 B 件の関数が使う型・データの持ち主の型を定義しているファイルを候補にする
        used_types = collections.Counter()   # 型 → それを使う上位 B 件の関数の数
        for m in top:
            ts = {x.split(".")[-1] for x in m.get("typeSet", [])}
            for x in m.get("dataSet", []):
                if not x.startswith("xaml:") and len(x.split(".")) >= 2:
                    ts.add(x.split(".")[-2])
            for t in ts:
                used_types[t] += 1
        cs_pool = [f for f in tree if category(f) == "cs" and "/tests/" not in f.lower() and not f.lower().startswith("tests/")]
        cs_scored = []
        for f in cs_pool:
            text = git(repo, "show", f"{sha}^:{f}")
            sc = sum(n for t, n in used_types.items() if re.search(r"\b(class|record|struct|enum|interface)\s+" + re.escape(t) + r"\b", text))
            cs_scored.append((sc, A.hash_str(f), f))
        cs_scored.sort(key=lambda x: (-x[0], x[1]))
        ncs = max(1, round(len(cs_pool) * 0.2))
        cs_cand = {f for sc, _, f in cs_scored[:ncs] if sc > 0}   # 使われ方の多い型を定義するファイル（上位 20%）
        cs_hit = len(set(cs_only) & cs_cand)
        tot["cs_hit"] += cs_hit; cand["cs"] += len(cs_cand); pool["cs"] += len(cs_pool)
        other = [f for f in changed if category(f) == "other"]
        tot["cs"] += len(cs_only); tot["other"] += len(other)
        print(f"{ver:7} | {row['doc']:26} | {row['test']:26} | {row['xaml']:24} | {len(cs_only):>2} 件                      | {len(other)} 件（追加 {len(added)}）")
    print("-" * 110)
    for cat, label in (("doc", "文書"), ("test", "テスト"), ("xaml", "XAML")):
        print(f"{label}: 変更されたファイル {tot[cat]} 件のうち候補に入った {hit[cat]} 件（{100 * hit[cat] / max(1, tot[cat]):.0f}%）。候補の合計 {cand[cat]} 件／全体の合計 {pool[cat]} 件（{100 * cand[cat] / max(1, pool[cat]):.0f}%）")
    print(f"関数に変更がないファイルの C#（型・データの変更など）: {tot['cs']} 件のうち候補に入った {tot['cs_hit']} 件（{100 * tot['cs_hit'] / max(1, tot['cs']):.0f}%）。候補の合計 {cand['cs']} 件／C# のファイルの合計 {pool['cs']} 件（{100 * cand['cs'] / max(1, pool['cs']):.0f}%）。設定・その他: {tot['other']} 件（候補の規則なし）")


if __name__ == "__main__":
    main()
