#!/usr/bin/env python3
"""SprintEye 自身の履歴で、trace verify plan --diff の「流すシナリオ」を測る（0.79A、拡張サイクルの段 B の入口）。

各コミットを git worktree で取り出し、その版のソースを解析した台帳（使い捨て）で、
今の statescope/ の定義（定義のフォルダから作る索引）と照合する。正解は ORACLE（コミットの画面の変更を
確かめるシナリオ。照合を走らせる前に、変更の中身から決めたもの）。

使い方: python scripts/verify-self-regression.py [--keep]
  前提: dotnet と git。初回は trace をビルドする（Release）。1 コミットあたり 30 秒ほど（解析）。
出力: コミットごとに 流す本数 / 全シナリオ数、正解の取りこぼし。取りこぼしがあれば終了コード 1。
注意: 正解と照合の規則を同じ担い手が作っている（効果レポートの課題 2）。外の正解での測り直しが要る。
"""
import os
import shutil
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor

REPO = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))

# コミット → 必ず流すべきシナリオ（画面の変更を確かめるもの）。0.66A（画面の要素の id）より前は要素が結べないので測らない
ORACLE = [
    # 0.82A: 拡張サイクル 1c・1c-2 の画面の変更（正解は変更の中身から先に決めた。0.81A は起点の編集と取り消し、0.80A は振り分けのタブ）
    ("040835d", "0.81A 振り分けタブの起点の指定と未決に戻す", {"cr-starts", "cr-undo", "cr-triage"}),
    ("21ad8ce", "0.80A 変更要求の画面の振り分けのタブ", {"cr-triage"}),
    ("70360a5", "0.78A 完了・中止のタブ（アイテムのタブから開き直しを移した）", {"cr-close", "cr-items"}),
    ("9591b55", "0.77A アイテムの状態・確認済み", {"cr-items"}),
    ("3242e5e", "0.74A 機能の右パネルの範囲の理由", {"map-feature-items"}),
    ("963face", "0.73A 機能の右パネルの未完了を先に", {"map-feature-items"}),
]


def run(args, cwd=None):
    r = subprocess.run(args, cwd=cwd, capture_output=True, text=True, encoding="utf-8")
    if r.returncode != 0:
        raise SystemExit(f"失敗: {' '.join(args)}\n{r.stdout}\n{r.stderr}")
    return r.stdout


def main():
    keep = "--keep" in sys.argv
    cli_dir = os.path.join(REPO, "src", "TraceLoop.Cli")
    run(["dotnet", "build", "-c", "Release", cli_dir, "-v", "q"])
    trace = ["dotnet", os.path.join(cli_dir, "bin", "Release", "net10.0", "trace.dll")]
    defs = os.path.join(REPO, "statescope")
    total = len([f for f in os.listdir(os.path.join(defs, "scenarios")) if f.endswith(".yaml")])
    work = tempfile.mkdtemp(prefix="traceloop-selfreg-")
    misses = 0
    picked_sum = 0

    def measure(rev):
        src = os.path.join(work, "src-" + rev)
        ledger = os.path.join(work, "ledger-" + rev)
        run(trace + ["init", "--system", "self", "--root", f"app={src}", "--user", "t", "--ledger", ledger])
        run(trace + ["scan", "--reverse", "--ledger", ledger])
        return run(trace + ["verify", "plan", "--ledger", ledger, "--index", defs, "--diff", rev + "^!"], cwd=src)

    added = []
    try:
        for rev, _, _ in ORACLE:   # 作業ツリーの出し入れは git の管理情報を書くので 1 つずつ、解析は並行（4 つまで）
            src = os.path.join(work, "src-" + rev)
            run(["git", "worktree", "add", "--detach", src, rev], cwd=REPO)
            added.append(src)
        with ThreadPoolExecutor(4) as pool:
            outs = list(pool.map(measure, [rev for rev, _, _ in ORACLE]))
        for (rev, title, expect), out in zip(ORACLE, outs):
            line = next((l for l in out.splitlines() if l.startswith("statescope run")), "")
            picked = set(line.split("--scenario", 1)[1].strip().split(",")) if "--scenario" in line else set()
            missed = sorted(expect - picked)
            misses += len(missed)
            picked_sum += len(picked)
            print(f"{rev} {title}: 流す {len(picked)}/{total}  {'取りこぼし ' + ','.join(missed) if missed else '取りこぼし 0'}  ({','.join(sorted(picked))})")
    finally:
        for src in added:
            run(["git", "worktree", "remove", "--force", src], cwd=REPO)
        if not keep:
            shutil.rmtree(work, ignore_errors=True)
    print(f"合計: 取りこぼし {misses}・流す本数の平均 {picked_sum / len(ORACLE):.1f}/{total}")
    return 1 if misses else 0


if __name__ == "__main__":
    sys.exit(main())
