#!/usr/bin/env python3
"""強化の物差し（0.84B、docs/review/impact-analysis-enhancement-study-2026-12-20.md §4）: StateScope の Android 対応（1.62A〜1.63D）で
起きた 8 件の不具合・見落としを正解の組にして、SprintEye が「事前に指せたか」を数える（0.87A から、繰り返し・環境の案内の 3 件 R1・R8・R4 も）。

  python3 scripts/verify-android-regression.py --statescope ../statescope-dev [--ledger <台帳>] [--index <索引>] [--trace <trace の実行ファイル>]

- 台帳を省くと作業用のフォルダに作る（`trace init`、root = StateScope、exclude に prototype/** と probes/**、`trace scan --reverse`）。
- 索引を省くと `statescope export prototype/A1-Measure/statescope --index` で作る（StateScope のホストを dotnet run で）。
- 版はコミットの題で探す（非公開の開発リポジトリのコミット番号はここに書かない）。StateScope は読むだけ。
- 出力は件ごとの合否と「指せた数 / 指せるはずの数」。#4・#5（基盤の API の版・表示の仕様）は静的には指せないものとして数えない。
終了コード: 0 = 指せるはずの件をすべて指せた。
"""
import argparse
import os
import re
import subprocess
import sys
import tempfile
from concurrent.futures import ThreadPoolExecutor

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
HARNESS = "src/StateScope.Host,src/StateScope.Agent,src/StateScope.Core"

# (件, 不具合, 版の題の先頭, 確かめ方, 期待)。確かめ方: diff = verify check --diff <版>^!、sibling = impact --sibling
CASES = [
    ("#1", "起動直後に前面の画面が空（実行時の順序）", "1.63A: Android bridge", "diff", {"plan": ["greet", "greet_id"]}),
    ("#2", "入れ直し後の 1 回目が中止（エラーの経路）", "1.63B: Android fixes", "diff", {"testreach": ["BridgeClient.ConnectAsync"]}),
    ("#3", "シナリオに back が書けない（種類の足し忘れ）", None, "sibling",
     {"word": "reload", "top": 20, "must": ["TerminalRuntime.PrepareAsync", "ActionDef.Ordered", "DefinitionSet.Validate", "Judge.Label", "Explorer.Name"],
      "never": ["AppState.Reload", "BoardForm.Reload", "App.OnStartup"]}),
    ("#6", "\"id\": null で name: が当たらない（言語の境目の約束）", "1.63D: Android fixes", "diff", {"crosslang": ["Bridge.java"]}),
    ("#7", "偽の橋渡しのテストがすり抜けた（テストの偽物）", "1.63B: Android fixes", "diff", {"testreach": ["FakeBridge"]}),
    ("#8", "移り変わりの途中の未定義（時間×モデル）", "1.63D: Android fixes", "diff", {"plan": ["greet", "greet_id"]}),
    # 0.87A 繰り返し・環境の案内: 時間に依る変更（#1・#8 は繰り返して初めて見えた）、環境に依る変更（#4 は API 33 だけで見えた。不具合そのものは指せないが「環境ごとに流す」を案内できる）
    ("R1", "#1 に繰り返して流す案内（時間に依る変更）", "1.63A: Android bridge", "diff", {"timing": ["Bridge.onStart"]}),
    ("R8", "#8 に繰り返して流す案内（時間に依る変更）", "1.63D: Android fixes", "diff", {"timing": ["AndroidSession"]}),
    ("R4", "#4 に環境ごとに流す案内（環境に依る変更）", "1.63A: Android bridge", "diff", {"environment": ["Bridge.clearCache"]}),
    # 測定の信頼（E4）: 古い版の差分で、その版に無かった関数を「変えた部品」に出さない
    ("E4", "古い版の差分がその版の関数に当たる", "1.63A: Android bridge", "diff", {"units_absent": ["BridgeJson.FindRequest", "BridgeJson.ActRequest"]}),
]
NOT_POINTABLE = [("#4", "API 33 に clearCache() が無い（基盤の API の版。環境ごとに流す案内は R4）"), ("#5", "Material のボタンの文字が大文字（表示の仕様）")]


def trace_cmd(a):
    return [a.trace] if a.trace else ["dotnet", "run", "--project", os.path.join(REPO, "src", "TraceLoop.Cli"), "--"]


def sh(args, **kw):
    return subprocess.run(args, capture_output=True, text=True, env={**os.environ, "TRACELOOP_LOG": "off"}, **kw)


def rev_of(ss, subject):
    r = sh(["git", "-C", ss, "log", "--format=%H", "-1", "--grep", "^" + re.escape(subject)])
    return r.stdout.strip() or None


def ensure_ledger(a, tmp):
    if a.ledger:
        return a.ledger
    led = os.path.join(tmp, "ledger")
    r = sh(trace_cmd(a) + ["init", "--ledger", led, "--system", "statescope", "--root", "ss=" + os.path.abspath(a.statescope), "--user", "tester"])
    if r.returncode != 0:
        sys.exit("trace init failed: " + r.stderr)
    yml = os.path.join(led, "ledger.yml")
    text = open(yml, encoding="utf-8").read().replace('      - "**/.vs/**"\n', '      - "**/.vs/**"\n      - "prototype/**"\n      - "probes/**"\n', 1)
    open(yml, "w", encoding="utf-8").write(text)
    r = sh(trace_cmd(a) + ["scan", "--reverse", "--ledger", led])
    if r.returncode not in (0, 1):
        sys.exit("trace scan --reverse failed: " + r.stderr)
    return led


def ensure_index(a, tmp):
    if a.index:
        return a.index
    out = os.path.join(tmp, "idx-android.json")
    r = sh(["dotnet", "run", "--project", os.path.join(a.statescope, "src", "StateScope.Host"), "--", "export",
            os.path.join(a.statescope, "prototype", "A1-Measure", "statescope"), "--index", "--out", out])
    if r.returncode != 0 or not os.path.exists(out):
        sys.exit("statescope export failed: " + r.stdout + r.stderr)
    return out


def check_diff(a, led, idx, rev, exp):
    r = sh(trace_cmd(a) + ["verify", "check", "--ledger", led, "--index", idx, "--harness", HARNESS, "--diff", rev + "^!"])
    out = r.stdout
    got, why = True, []
    if "plan" in exp:
        m = re.search(r"^  流す: (.*)$", out, re.M)
        plan = (m.group(1).split() if m else [])
        miss = [s for s in exp["plan"] if s not in plan]
        if miss: got = False; why.append("流すに無い " + ",".join(miss))
    if "testreach" in exp:
        line = next((l for l in out.splitlines() if "単体テストが届かない:" in l), "")
        miss = [n for n in exp["testreach"] if n not in line]
        if miss: got = False; why.append("単体テストが届かないに無い " + ",".join(miss))
    if "crosslang" in exp:
        # 言語の境目: そのファイルが「部品の無いファイル（照合の外）」に入らず、言語の境目の見直しに挙がる
        outside = next((l for l in out.splitlines() if "部品の無いファイル" in l), "")
        cross = next((l for l in out.splitlines() if "言語の境目" in l), "")
        for n in exp["crosslang"]:
            if n in outside or n not in cross: got = False; why.append(f"{n} が言語の境目の見直しに無い")
    for key, label in (("timing", "時間に依る変更:"), ("environment", "環境に依る変更:")):
        if key in exp:
            line = next((l for l in out.splitlines() if label in l), "")
            miss = [n for n in exp[key] if n not in line]
            if miss: got = False; why.append(f"{label[:-1]}に無い " + ",".join(miss))
    if "units_absent" in exp:
        line = next((l for l in out.splitlines() if l.startswith("  変えた部品:")), "")
        bad = [n for n in exp["units_absent"] if n in line]
        if bad: got = False; why.append("その版に無い関数が変えた部品に " + ",".join(bad))
    if r.returncode not in (0, 1) and not out:
        got = False; why.append("trace の誤り: " + r.stderr.strip()[:200])
    return got, "; ".join(why)


def check_sibling(a, led, exp):
    r = sh(trace_cmd(a) + ["impact", "--ledger", led, "--sibling", exp["word"], "--no-cochange", "--top", str(exp["top"])])
    ranked = re.findall(r"^\s+(\d+) 位\s+\S+\s+\S+\s+(\S+)", r.stdout, re.M)
    names = [n for _, n in ranked]
    miss = [n for n in exp["must"] if n not in names]
    noise = [n for n in exp["never"] if n in names]
    why = []
    if miss: why.append(f"上位 {exp['top']} に無い " + ",".join(miss))
    if noise: why.append("同じ名前の別物 " + ",".join(noise))
    return not why, "; ".join(why)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--statescope", required=True)
    ap.add_argument("--ledger")
    ap.add_argument("--index")
    ap.add_argument("--trace", help="trace の実行ファイル（省略時は dotnet run）")
    a = ap.parse_args()
    with tempfile.TemporaryDirectory() as tmp:
        led = ensure_ledger(a, tmp)
        idx = ensure_index(a, tmp)
        ok = 0

        def measure(case):
            _, _, subject, how, exp = case
            if how == "sibling":
                return check_sibling(a, led, exp)
            rev = rev_of(a.statescope, subject)
            return None if rev is None else check_diff(a, led, idx, rev, exp)

        # 件ごとに版を解析し直すので並行に（台帳は読むだけ）。dotnet run はビルドが取り合うので 1 つずつ
        with ThreadPoolExecutor(3 if a.trace else 1) as pool:
            results = list(pool.map(measure, CASES))
        for (key, title, subject, _, _), res in zip(CASES, results):
            if res is None:
                print(f"{key:3} 版が見つからない（題 '{subject}'）"); continue
            got, why = res
            ok += got
            print(f"{key:3} {'指せた' if got else '指せない':5} {title}" + ("" if got else f"  — {why}"))
        for key, title in NOT_POINTABLE:
            print(f"{key:3} {'（外）':5} {title}  — 静的には指せない（実機・エミュレータで流す確認が要る）")
        print(f"-> 指せた {ok}/{len(CASES)}（静的に指せない {len(NOT_POINTABLE)} 件は数えない）")
        return 0 if ok == len(CASES) else 1


if __name__ == "__main__":
    sys.exit(main())
