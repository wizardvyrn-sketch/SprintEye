#!/usr/bin/env python3
"""起点を関数名で直接指定した場合（AI 補助・人の選択の代役）の網羅を測る（R-18、使い捨て）。

使い方: python eval_picks.py --feat <features> --repo <git> --cases <cases-*.json> --picks <picks.json> [--exclude sha,...]
picks.json: {"picks": {"<sha>": ["Type.Method", ...]}}（前から重要な順）。K = 3・5・8 の先頭を起点に使う。
出力に関数名は含めない。
"""
import argparse
import json
import pathlib
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import start_propose as SP  # noqa: E402
import commit_ids  # noqa: E402


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--feat", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--cases", required=True)
    ap.add_argument("--picks", required=True)
    ap.add_argument("--exclude", default="")
    ap.add_argument("--texts", help="併用の評価に使う依頼文のフォルダ")
    a = ap.parse_args()
    cfg = json.loads(pathlib.Path(a.cases).read_text(encoding="utf-8"))
    picks = json.loads(pathlib.Path(a.picks).read_text(encoding="utf-8"))["picks"]
    excl = set(a.exclude.split(",")) if a.exclude else set()
    cases = [(c, case) for c, case in SP.load_cases(a.feat, a.repo, cfg) if c["sha"] in picks and c["sha"] not in excl]
    print(f"件数 {len(cases)}（正解の合計 {sum(sum(c.truth) for _, c in cases)}）")
    if a.texts:
        # 併用: 選んだ起点（前から K 件）に、機械の提案（V3 の上位 5 件、または現行の自動の起点）を足す
        prep = {}
        for c, case in cases:
            docs = [SP.Doc(m) for m in case.ms]
            idf, jidf = SP.idf_tables(docs)
            text = commit_ids.request_text(a.texts, c["sha"])
            sc, _, _ = SP.propose(case, docs, idf, jidf, text, True, True)
            prep[c["sha"]] = (SP.top_k(case, sc, 5), case.base)
        for label, which in (("選んだ K 件 + V3 上位 5 件", 0), ("選んだ K 件 + 現行の自動の起点", 1)):
            for k in (3, 8):
                fh = ft = 0; pc = []; fl = []
                for c, case in cases:
                    S = set()
                    for nm in picks[c["sha"]][:k]:
                        S |= {i for i, m in enumerate(case.ms) if m["short"].split("(")[0] == nm}
                    S |= set(prep[c["sha"]][which])
                    hit, fcov, _q = SP.evaluate(case, sorted(S))
                    fh += hit; ft += sum(case.truth); pc.append(hit / sum(case.truth)); fl.append(fcov)
                print(f"  併用 {label} (K={k}): 関数 合計 {100 * fh / ft:5.1f}% 平均 {100 * sum(pc) / len(pc):5.1f}% 最低 {100 * min(pc):3.0f}% | ファイル 平均 {100 * sum(fl) / len(fl):5.1f}%")
    for k in (3, 5, 8):
        fh = ft = 0
        pc, fl, rh, rt, found, want, rel_n, tot_n = [], [], 0, 0, 0, 0, 0, 0
        for c, case in cases:
            names = picks[c["sha"]][:k]
            S = []
            for nm in names:
                idx = [i for i, m in enumerate(case.ms) if m["short"].split("(")[0] == nm]
                S += idx
                want += 1; found += 1 if idx else 0
            S = sorted(set(S))
            hit, fcov, (qh, qt) = SP.evaluate(case, S)
            fh += hit; ft += sum(case.truth); pc.append(hit / sum(case.truth)); fl.append(fcov); rh += qh; rt += qt
            rel = SP.relevant_set(case)
            rel_n += sum(1 for i in S if i in rel); tot_n += len(S)
        print(f"  K={k}: 関数 合計 {100 * fh / ft:5.1f}% 平均 {100 * sum(pc) / len(pc):5.1f}% 最低 {100 * min(pc):3.0f}% | ファイル 平均 {100 * sum(fl) / len(fl):5.1f}% | 要望側 {100 * rh / max(1, rt):4.0f}% | 起点 {tot_n / len(cases):4.1f} 件・関連 {100 * rel_n / max(1, tot_n):3.0f}% | 名前が見つかった {found}/{want}")
        print("      件ごと: " + " ".join(f"{c['version']}={100 * p:.0f}" for (c, _), p in zip(cases, pc)))


if __name__ == "__main__":
    main()
