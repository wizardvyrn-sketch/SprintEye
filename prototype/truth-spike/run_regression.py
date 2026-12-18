#!/usr/bin/env python3
"""洗い出しの測定の自動化と回帰検査(R-08、使い捨てだが製品の回帰検査の原型)。

正解の機能拡張 4 件(cases.json)について、前後のソースの取り出し → truth-spike(--auto --xaml --features)での解析 →
信号の足し算の順位づけ → 網羅率の測定、までを 1 コマンドで行い、基準(regression-baseline.json)と比べる。

使い方:
  python run_regression.py --repo <FocusCoach のリポジトリ> [--work <作業フォルダ>] [--reuse] [--update-baseline]
終了コード: 0=合格 1=回帰または合格ラインの割れ 2=準備の失敗

判定(どれか 1 つでも当たれば失敗):
  1. 合格ライン([仮案-20] の MVP): 関数の網羅率の平均 60% 以上・最低 45% 以上、ファイルの網羅率の平均 85% 以上
  2. 基準からの低下: 1 件ごとの関数の網羅の数が 2 以上減った／関数・ファイルの平均が 2 ポイント以上下がった
  3. 入力の劣化(0.19A で「配線の規則が空振りしているのに頭打ちと結論した」ことの再発防止): 配線の規則に合う関数・
     データの信号・呼び出しの距離・共変更の信号・関数の総数のどれかが、基準から 25% 以上ずれる、または 0 になる
  基準より 2 ポイント以上良くなった場合は「基準の更新を検討」と出す(合格のまま)。

出力に関数名は含めない(件数だけ)。FocusCoach は git archive / git log で読むだけ。作業フォルダの解析の記録(.json・.log)には
関数名が入るので、リポジトリに入れない(prototype-results/ に置く)。
"""
import argparse
import json
import pathlib
import subprocess
import sys
import tarfile
import time

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import commit_ids  # noqa: E402
import analyze_signals as A  # noqa: E402
import partition_eval as PE  # noqa: E402

WEIGHTS = {**A.BASE, "wire": 6, "cc": 8}   # 手置きの重み(spec 04 §4.3・ground-truth-selection §5.6)
PASS_FUNC_AVG, PASS_FUNC_MIN, PASS_FILE_AVG = 0.60, 0.45, 0.85
DROP_HITS, DROP_AVG, GUARD_REL = 1, 0.02, 0.25
# 機能候補の分け方（R-20、[仮案-37] の hybrid）の守り: 変更の取り込み（@10%・@20%）が 10 ポイント以上下がる、最大の候補が 5 ポイント以上大きくなる、で失敗
PART_CAP_DROP, PART_MAX_RISE = 0.10, 0.05


def run(cmd, **kw):
    return subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", **kw)


def extract(repo, rev, dest):
    dest.mkdir(parents=True, exist_ok=True)
    p = subprocess.Popen(["git", "-C", repo, "archive", commit_ids.rev(rev), "src"], stdout=subprocess.PIPE)
    with tarfile.open(fileobj=p.stdout, mode="r|") as t:
        t.extractall(dest, filter="data")
    p.stdout.read()   # tar の終端のあとの詰め物を読み捨てる(読まないと git が書き込みで止まる)
    if p.wait() != 0:
        raise RuntimeError(f"git archive {rev} 失敗")


def build_spike():
    r = run(["dotnet", "build", "-c", "Release", "--nologo", "-v", "q"], cwd=HERE)
    if r.returncode != 0:
        raise RuntimeError("truth-spike のビルドに失敗\n" + r.stdout[-1500:])
    dll = next(HERE.glob("bin/Release/*/truth-spike.dll"), None)
    if dll is None:
        raise RuntimeError("truth-spike.dll が見つからない")
    return dll


def measure(cases, feat_dir):
    A.FEAT, A.CASES = feat_dir, [(c["sha"], c["version"]) for c in cases]
    data = A.load()
    out = {}
    for c in cases:
        ms = data[c["version"]]
        if not any(m["truth"] for m in ms):
            print(f"注: {c['version']} は正解（前の版の関数の変更・削除）が 0 件なので測定から外す")
            continue
        n = A.budget(ms)
        top = A.ranked(ms, WEIGHTS)[:n]
        truth = [m for m in ms if m["truth"]]
        tfiles = {m["file"] for m in truth}
        out[c["sha"]] = {
            "version": c["version"],
            "methods": len(ms), "budget": n, "truth": len(truth),
            "func_hits": sum(m["truth"] for m in top),
            "truth_files": len(tfiles), "file_hits": len(tfiles & {m["file"] for m in top}),
            # 入力の健全さの指標(0 や激減は、参照・XAML・Git などの入力が欠けたしるし)
            "wire": sum(1 for m in ms if m["wire"]), "wire_truth": sum(1 for m in ms if m["wire"] and m["truth"]),
            "data_pos": sum(1 for m in ms if m["data"] > 0), "graph_pos": sum(1 for m in ms if m["dist"] > 0),
            "cc_pos": sum(1 for m in ms if m["cc"] > 0),
            # 正解の分類（R-14）。要望側 = core（本体の変更が大きい）+ removed（削除）。付随 = ripple・minor・literal（トークンの差から機械的に分類。spec 04 §4.3）
            "req_truth": sum(1 for m in truth if m.get("cls") in ("core", "removed")),
            "req_hits": sum(1 for m in top if m["truth"] and m.get("cls") in ("core", "removed")),
            # 機能候補の分け方（R-20）。入口の数は分け方の前提（入口が 0 だと hybrid は型ごとに退化する）
            "entries": sum(1 for m in ms if m.get("entry")),
            "part": partition_metrics(feat_dir, c["sha"], ms),
        }
    return out


def partition_metrics(feat_dir, sha, ms):
    """hybrid（型ごと＋25 関数以上の型を入口の近さで分ける）の分け方の指標。変更の局所性で測る（partition_eval.py）。関数名は含めない。"""
    j = json.loads((pathlib.Path(feat_dir) / f"{sha}.json").read_text(encoding="utf-8"))
    groups = PE.hybrid(j["methods"], j["edges"])
    m = PE.metrics(j["methods"], groups)
    return {"groups": m["groups"], "max_share": round(m["max_share"], 4), "cap10": round(m["cap10"], 4), "cap20": round(m["cap20"], 4)}


def summarize(res):
    fc = [r["func_hits"] / r["truth"] for r in res.values()]
    tc = [r["file_hits"] / r["truth_files"] for r in res.values()]
    rt = sum(r.get("req_truth", 0) for r in res.values())
    return {"func_avg": sum(fc) / len(fc), "func_min": min(fc), "file_avg": sum(tc) / len(tc), "file_min": min(tc),
            "req_pooled": (sum(r.get("req_hits", 0) for r in res.values()) / rt) if rt else None}


GUARDS = ["methods", "wire", "data_pos", "graph_pos", "cc_pos", "entries"]


def compare(res, summ, base):
    fails, notes = [], []
    if summ["func_avg"] < PASS_FUNC_AVG:
        fails.append(f"合格ライン割れ: 関数の網羅率の平均 {100 * summ['func_avg']:.1f}% < {100 * PASS_FUNC_AVG:.0f}%")
    if summ["func_min"] < PASS_FUNC_MIN:
        fails.append(f"合格ライン割れ: 関数の網羅率の最低 {100 * summ['func_min']:.1f}% < {100 * PASS_FUNC_MIN:.0f}%")
    if summ["file_avg"] < PASS_FILE_AVG:
        fails.append(f"合格ライン割れ: ファイルの網羅率の平均 {100 * summ['file_avg']:.1f}% < {100 * PASS_FILE_AVG:.0f}%")
    for sha, r in res.items():
        if r["wire"] == 0:
            fails.append(f"{r['version']}: 配線の規則に合う関数が 0（解析の入力が欠けている疑い）")
    if base is None:
        notes.append("基準なし(--update-baseline で作る)。合格ラインだけ判定")
        return fails, notes
    for sha, r in res.items():
        b = base["cases"].get(sha)
        if b is None:
            notes.append(f"{r['version']}: 基準にない件")
            continue
        if r["func_hits"] < b["func_hits"] - DROP_HITS:
            fails.append(f"{r['version']}: 関数の網羅 {b['func_hits']} → {r['func_hits']}（{DROP_HITS + 1} 以上の低下）")
        for g in GUARDS:
            bv, rv = b[g], r[g]
            if bv > 0 and (rv == 0 or abs(rv - bv) / bv > GUARD_REL):
                fails.append(f"{r['version']}: 入力の指標 {g} が基準 {bv} → {rv}（{int(GUARD_REL * 100)}% 以上のずれ。入力の劣化か規則の変更。意図したなら基準を更新）")
        bp, rp = b.get("part"), r.get("part")
        if bp and rp:
            if rp["cap10"] < bp["cap10"] - PART_CAP_DROP or rp["cap20"] < bp["cap20"] - PART_CAP_DROP:
                fails.append(f"{r['version']}: 機能候補の変更の取り込みが低下（@10% {100 * bp['cap10']:.0f} → {100 * rp['cap10']:.0f}%・@20% {100 * bp['cap20']:.0f} → {100 * rp['cap20']:.0f}%。{int(PART_CAP_DROP * 100)} ポイント以上）。入口・呼び出し・分け方の規則の変更か")
            if rp["max_share"] > bp["max_share"] + PART_MAX_RISE:
                fails.append(f"{r['version']}: 機能候補の最大が大きくなった（{100 * bp['max_share']:.0f} → {100 * rp['max_share']:.0f}%。{int(PART_MAX_RISE * 100)} ポイント以上）。巨大な候補は振り分けられない")
            if bp["groups"] > 0 and abs(rp["groups"] - bp["groups"]) / bp["groups"] > GUARD_REL:
                fails.append(f"{r['version']}: 機能候補の数が基準 {bp['groups']} → {rp['groups']}（{int(GUARD_REL * 100)}% 以上のずれ）")
    bs = base["summary"]
    if bs.get("req_pooled") is not None and summ.get("req_pooled") is not None and summ["req_pooled"] < bs["req_pooled"] - 0.05:
        fails.append(f"要望側（core + removed）の網羅が基準から低下: {100 * bs['req_pooled']:.1f}% → {100 * summ['req_pooled']:.1f}%（5 ポイント以上）")
    for k, label in (("func_avg", "関数の平均"), ("file_avg", "ファイルの平均")):
        d = summ[k] - bs[k]
        if d < -DROP_AVG:
            fails.append(f"{label}が基準から低下: {100 * bs[k]:.1f}% → {100 * summ[k]:.1f}%")
        elif d > DROP_AVG:
            notes.append(f"{label}が基準より良い: {100 * bs[k]:.1f}% → {100 * summ[k]:.1f}%（基準の更新を検討）")
    return fails, notes


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--repo", required=True)
    ap.add_argument("--work", default=str(HERE / "prototype-results" / "regression-work"))
    ap.add_argument("--cases", default=str(HERE / "cases.json"))
    ap.add_argument("--baseline", default=str(HERE / "regression-baseline.json"))
    ap.add_argument("--reuse", action="store_true", help="作業フォルダの解析結果(features)を使い回す(重み・判定の変更だけ試すとき)")
    ap.add_argument("--update-baseline", action="store_true")
    ap.add_argument("--no-baseline", action="store_true", help="基準との比較・合格ラインの判定をしない（別の題材・別の起点の指定の測定。R-13）")
    ap.add_argument("--texts", help="自動の起点（auto: request）の依頼文のフォルダ（<sha>.txt）。利用者の依頼文が入るのでリポジトリに入れない")
    ap.add_argument("--spike-args", default="--auto --xaml", help="truth-spike に渡す入力の指定(既定は製品と同じ経路)。検査が劣化を拾えるかの確認では、わざと外す(例 --spike-args \"\")")
    a = ap.parse_args()
    cfg = json.loads(pathlib.Path(a.cases).read_text(encoding="utf-8"))
    cases = cfg["cases"]
    work = pathlib.Path(a.work)
    feat = work / "feat"
    feat.mkdir(parents=True, exist_ok=True)
    A.REPO = a.repo
    t0 = time.time()
    timings = {}
    auto_info = {}
    try:
        if not a.reuse:
            dll = build_spike()
            for c in cases:
                t1 = time.time()
                sha = c["sha"]
                pdir, cdir = work / f"{sha}-P", work / f"{sha}-C"
                for d in (pdir, cdir):
                    if d.exists():
                        import shutil
                        shutil.rmtree(d)
                extract(a.repo, sha + "^", pdir)
                extract(a.repo, sha, cdir)
                if c.get("auto"):
                    # 起点を依頼文から自動で取る（R-13）。subject = コミットメッセージ、request = --texts の <sha>.txt
                    if c["auto"] == "subject":
                        text = run(["git", "-C", a.repo, "log", "-1", "--format=%B", commit_ids.rev(sha)]).stdout
                    else:
                        text = commit_ids.request_text(a.texts, sha)
                    sf = work / f"{sha}.starts.txt"
                    sf.write_text("auto:" + text, encoding="utf-8")
                    start_args = ["--starts-file", str(sf)]
                else:
                    start_args = ["--starts", c["starts"]]
                r = run(["dotnet", str(dll), "--parent", str(pdir), "--commit", str(cdir), *start_args,
                         *a.spike_args.split(), "--features", str(feat / f"{sha}.json")])
                (work / f"{sha}.log").write_text(r.stdout + r.stderr, encoding="utf-8")
                if r.returncode != 0 or not (feat / f"{sha}.json").exists():
                    raise RuntimeError(f"{c['version']}: truth-spike が失敗(終了コード {r.returncode})。{work / (sha + '.log')} を見る")
                timings[sha] = round(time.time() - t1, 1)
                import re as _re
                m = _re.search(r"自動の起点: 依頼文から語 (\d+) 個 → 採用 (\d+) 個", r.stdout)
                if m:
                    auto_info[sha] = (int(m.group(1)), int(m.group(2)))
        res = measure(cases, feat)
    except Exception as e:  # noqa: BLE001
        print("準備の失敗:", e, file=sys.stderr)
        return 2
    summ = summarize(res)
    base = None if a.no_baseline else (json.loads(pathlib.Path(a.baseline).read_text(encoding="utf-8")) if pathlib.Path(a.baseline).exists() else None)

    print(f"洗い出しの回帰検査（{cfg['subject']}、重み = 手置き、予算 = 全体の 20% かつ 60 件以下）")
    print(f"{'版':6} {'関数':>6} {'予算':>4} {'正解':>4} {'関数網羅':>9} {'ファイル網羅':>12} {'配線':>4} {'データ':>6} {'距離':>5} {'共変更':>6}" + ("   基準との差" if base else ""))
    for sha, r in res.items():
        line = (f"{r['version']:6} {r['methods']:6} {r['budget']:4} {r['truth']:4} "
                f"{r['func_hits']:3}/{r['truth']:<3}{100 * r['func_hits'] / r['truth']:4.0f}% {r['file_hits']:5}/{r['truth_files']:<3}{100 * r['file_hits'] / r['truth_files']:4.0f}% "
                f"{r['wire']:4} {r['data_pos']:6} {r['graph_pos']:5} {r['cc_pos']:6}")
        if base and sha in base["cases"]:
            b = base["cases"][sha]
            line += f"   関数 {r['func_hits'] - b['func_hits']:+d}・ファイル {r['file_hits'] - b['file_hits']:+d}"
        print(line)
    print(f"平均: 関数 {100 * summ['func_avg']:.1f}%（最低 {100 * summ['func_min']:.1f}%）・ファイル {100 * summ['file_avg']:.1f}%（最低 {100 * summ['file_min']:.1f}%）"
          + (f"   ※所要 {time.time() - t0:.0f} 秒" if not a.reuse else ""))

    if summ.get("req_pooled") is not None:
        rt = sum(r["req_truth"] for r in res.values()); rh = sum(r["req_hits"] for r in res.values())
        print(f"要望側（core + removed。付随の変更を除く）: {rh}/{rt}（{100 * summ['req_pooled']:.1f}%）。正解全体: {sum(r['func_hits'] for r in res.values())}/{sum(r['truth'] for r in res.values())}")
    pm = [r["part"] for r in res.values()]
    print(f"機能候補の分け方（hybrid）: 候補の数 平均 {sum(x['groups'] for x in pm) / len(pm):.0f}・最大の候補 平均 {100 * sum(x['max_share'] for x in pm) / len(pm):.0f}%・変更の取り込み @10% 平均 {100 * sum(x['cap10'] for x in pm) / len(pm):.0f}%・@20% 平均 {100 * sum(x['cap20'] for x in pm) / len(pm):.0f}%・入口 {min(r['entries'] for r in res.values())}〜{max(r['entries'] for r in res.values())}")
    for sha, (nw, na) in auto_info.items():
        print(f"自動の起点 {res[sha]['version'] if sha in res else sha}: 依頼文の語 {nw} → 採用 {na}")
    if a.no_baseline:
        return 0
    if a.update_baseline:
        out = {"schema": "impact-regression/1", "subject": cfg["subject"], "weights": WEIGHTS, "summary": summ, "cases": res, "seconds": timings}
        pathlib.Path(a.baseline).write_text(json.dumps(out, ensure_ascii=False, indent=1) + "\n", encoding="utf-8")
        print("基準を更新:", a.baseline)
    fails, notes = compare(res, summ, None if a.update_baseline else base)
    for n in notes:
        print("注:", n)
    for f in fails:
        print("失敗:", f)
    print("結果:", "合格" if not fails else f"失敗 {len(fails)} 件")
    return 1 if fails else 0


if __name__ == "__main__":
    sys.exit(main())
