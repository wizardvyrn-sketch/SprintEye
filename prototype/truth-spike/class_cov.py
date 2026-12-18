#!/usr/bin/env python3
"""正解の分類ごとの網羅(R-14、使い捨て)。

truth-spike の `--features` の出力（各関数の `cls`: removed / literal / ripple / minor / core）を読み、
予算（全体の 20% かつ 60 件以下）の順位づけで、分類ごとに正解のうちどれだけ入るかを出す。
分類（トークンの差から機械的に決める。spec 04 §4.3）:
  core    本体の変更が大きく、制御構文・呼び出しの追加などを含む = 要望そのものの変更になりうるもの
  ripple  小さな差で、同じコミットで削除・追加された関数の名前を含み、制御構文を含まない = 呼び出しの追従（付随）
  minor   差が文言・記号だけ、または本体の類似度が 0.9 以上 = 軽微（付随）
  literal 差が文言・数値だけ（付随）
  removed 削除された関数
使い方: python class_cov.py <features のフォルダ> <sha:ver,sha:ver,...> [<FocusCoach などのリポジトリ>]
出力に関数名は含めない。
"""
import collections
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import analyze_signals as A  # noqa: E402

CLASSES = ["core", "removed", "ripple", "minor", "literal"]
W = {**A.BASE, "wire": 6, "cc": 8}


def main():
    feat, cases = sys.argv[1], [c.split(":") for c in sys.argv[2].split(",")]
    repo = sys.argv[3] if len(sys.argv) > 3 else "C:/Users/<user>/FocusCoach"
    A.FEAT, A.REPO, A.CASES = pathlib.Path(feat), repo, [(s, v) for s, v in cases]
    data = A.load()
    tot, hit = collections.Counter(), collections.Counter()
    print(f"{'版':8} {'正解':>4} | " + " ".join(f"{c:>13}" for c in CLASSES) + " | 要望側(core+removed) | 付随(ripple+minor+literal)")
    for _, ver in cases:
        ms = data[ver]
        top = {id(m) for m in A.ranked(ms, W)[: A.budget(ms)]}
        t, h = collections.Counter(), collections.Counter()
        for m in ms:
            if m["truth"]:
                t[m["cls"]] += 1
                h[m["cls"]] += id(m) in top
        for c in CLASSES:
            tot[c] += t[c]; hit[c] += h[c]
        a_t, a_h = t["core"] + t["removed"], h["core"] + h["removed"]
        b_t, b_h = t["ripple"] + t["minor"] + t["literal"], h["ripple"] + h["minor"] + h["literal"]
        print(f"{ver:8} {sum(t.values()):4} | " + " ".join(f"{h[c]:>4}/{t[c]:<3} {100 * h[c] / t[c] if t[c] else 0:4.0f}%" if t[c] else f"{'-':>13}" for c in CLASSES)
              + f" | {a_h:>3}/{a_t:<3} {100 * a_h / max(1, a_t):4.0f}%        | {b_h:>3}/{b_t:<3} {100 * b_h / max(1, b_t):4.0f}%")
    a_t, a_h = tot["core"] + tot["removed"], hit["core"] + hit["removed"]
    b_t, b_h = tot["ripple"] + tot["minor"] + tot["literal"], hit["ripple"] + hit["minor"] + hit["literal"]
    print(f"{'合計':8} {sum(tot.values()):4} | " + " ".join(f"{hit[c]:>4}/{tot[c]:<3} {100 * hit[c] / tot[c] if tot[c] else 0:4.0f}%" if tot[c] else f"{'-':>13}" for c in CLASSES)
          + f" | {a_h:>3}/{a_t:<3} {100 * a_h / max(1, a_t):4.0f}%        | {b_h:>3}/{b_t:<3} {100 * b_h / max(1, b_t):4.0f}%")


if __name__ == "__main__":
    main()
