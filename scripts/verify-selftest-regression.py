#!/usr/bin/env python3
"""FN-14 の改善のサイクルの物差し（0.68A、docs/review/fn14-improvement-cycle-2026-12-13.md）: StateScope 自身のソースの変更で、
`trace verify check` が流す自己試験のシナリオに、正解（StateScope の CLAUDE.md の「この変更をしたら見直す自己試験」の表から作った組）が入るか。

  python3 scripts/verify-selftest-regression.py --statescope ../statescope-dev --ledger <StateScope のソースを scan --reverse した台帳> [--index <索引>]

台帳は `trace init`（root = StateScope のリポジトリ、exclude に prototype/** と probes/**）→ `trace scan --reverse`。
StateScope は読むだけ（--diff の場合は一時フォルダへの複製の中で書き換える）。索引を省くと `statescope export selftest/statescope --index` で作る。終了コード: 0 = 取りこぼし 0。
"""
import argparse
import json
import os
import subprocess
import sys
import tempfile

HERE = os.path.dirname(os.path.abspath(__file__))
REPO = os.path.dirname(HERE)
# 作ってある trace の実行ファイル（環境変数 TRACELOOP_TRACE）。無ければ dotnet run（毎回ビルドを確かめるので遅い）
TRACE = [os.environ["TRACELOOP_TRACE"]] if os.environ.get("TRACELOOP_TRACE") else ["dotnet", "run", "--project", os.path.join(REPO, "src", "TraceLoop.Cli"), "--"]

# 変更（部品）→ 流すべき自己試験のシナリオ（StateScope の CLAUDE.md の Self-test の表と、各シナリオの中身から）
ORACLE = [
    ("run-onrun", "src/StateScope.Desktop/Pages/RunPage.xaml.cs|RunPage.OnRun", ["desktop-run", "desktop-fail-stop", "desktop-stop"]),
    ("lang", "src/StateScope.Desktop/MainWindow.xaml.cs|MainWindow.OnLanguage", ["lang"]),
    ("nav", "src/StateScope.Desktop/MainWindow.xaml.cs|MainWindow.OnNav", ["nav"]),
    ("live-connect", "src/StateScope.Desktop/Pages/LivePage.xaml.cs|LivePage.OnConnect", ["live"]),
    ("review-rejudge", "src/StateScope.Desktop/Pages/ReviewPage.xaml.cs|ReviewPage.OnRejudge", ["review"]),
    ("cli-rejudge", "src/StateScope.Host/Cli.cs|Cli.Rejudge", ["review"]),
    ("runner-stop-on-failure", "src/StateScope.Host/Runner.cs|Runner.MonitorAsync", ["desktop-fail-stop"]),
    ("agent-host-connected", "src/StateScope.Agent/Agent.cs|Agent.HandleAsync", ["desktop-run"]),
    ("runner-version-warning", "src/StateScope.Host/Runner.cs|Runner.AgentVersionWarning", ["desktop-run"]),
    ("coverage", "src/StateScope.Core/Exploring/Coverage.cs|Coverage.Compute", ["desktop-run"]),
]

# 改善のサイクル 2 回目（0.69A）: StateScope の履歴で、回帰を仕込んでどの関門が捕まえたか（selftest/README.md の「拡充の効果」「関門の穴埋め」の表）。
# 自己試験で捕まえたものは自己試験の定義で、サンプルの eval で捕まえたものはサンプルの定義と道具モード（--harness）で照らす。
# 変更は関数（units）か行（lines。行は版で動くので、ここでは探す文字列から求める）。
HISTORY_SELFTEST = [
    ("M1 Runner stopOnFailure default", {"units": ["src/StateScope.Host/Runner.cs|Runner.RunScenarioAsync"]}, ["desktop-fail-stop"]),
    ("M2 Runner stop reason", {"units": ["src/StateScope.Host/Runner.cs|Runner.MonitorAsync"]}, ["desktop-fail-stop"]),
]
HISTORY_SAMPLE = [
    ("M4 C# probe always off", {"units": ["src/StateScope.Probe/StateProbe.cs|StateProbe.ReadEnabled", "src/StateScope.Probe/StateProbe.cs|StateProbe.Decide"]}, ["name-symbol"]),
    ("R1 Runner ignores giveUpAfter (function)", {"units": ["src/StateScope.Host/Runner.cs|Runner.WaitReachAsync"]}, ["server-restart"]),
    ("R1 Runner ignores giveUpAfter (line)", {"find": ("src/StateScope.Host/Runner.cs", "ReachWatch.GiveUpAfter(reach")}, ["server-restart"]),
    ("R3 agent does not wait until enabled", {"units": ["src/StateScope.Agent/UiaAdapter.cs|UiaAdapter.ActAsync"]}, ["server-restart"]),
]
HARNESS = ["src/StateScope.Host", "src/StateScope.Agent", "src/StateScope.Core"]

# 0.70A: 同じ回帰を作業中の変更として仕込み、`--diff`（git の差分の行）で照らす。StateScope の複製（git clone --shared）の中で 1 件ずつ書き換えて戻す。
# 書き換えは行の数を変えない（解析の行番号と合わせる）。(名前, 定義 "self"|"sample", ファイル, 探す文字列, 置き換え, 正解)
DIFF_CASES = [
    ("D-M1 stopOnFailure default off", "self", "src/StateScope.Host/Runner.cs", "s.StopOnFailure ?? true)", "s.StopOnFailure ?? false)", ["desktop-fail-stop"]),
    ("D-M4 C# probe always off", "sample", "src/StateScope.Probe/StateProbe.cs", "supported && (mode == \"on\"", "false && (mode == \"on\"", ["name-symbol"]),
    ("D-R1 Runner ignores giveUpAfter", "sample", "src/StateScope.Host/Runner.cs", "ReachWatch.GiveUpAfter(reach, _defs.Model.Settings)", "((TimeSpan?)null, \"\")", ["server-restart"]),
    ("D-R3 agent does not wait until enabled", "sample", "src/StateScope.Agent/UiaAdapter.cs", "else if (!enabled) why = $\"element not enabled", "else if (false) why = $\"element not enabled", ["server-restart"]),
]


def change(ss, key, spec):
    if "find" in spec:
        f, text = spec["find"]
        lines = open(os.path.join(ss, f), encoding="utf-8").read().split("\n")
        hit = next(i + 1 for i, l in enumerate(lines) if text in l)
        return {"key": key, "lines": [f"{f}:{hit}"]}
    return {"key": key, **spec}


def run(ss, ledger, index, oracle, harness, tmp, name):
    changes = os.path.join(tmp, name + ".json")
    json.dump([change(ss, k, spec) for k, spec, _ in oracle], open(changes, "w", encoding="utf-8"))
    args = TRACE + ["verify", "check", "--ledger", ledger, "--index", index,
            "--source", ss, "--changes", changes, "--json"] + (["--harness", ",".join(harness)] if harness else [])
    r = subprocess.run(args, capture_output=True, text=True, env={**os.environ, "TRACELOOP_LOG": "off"})
    if r.returncode:
        sys.exit(f"trace verify check failed ({r.returncode}):\n{r.stderr}")
    out = json.loads(r.stdout)
    expect = {k: e for k, _, e in oracle}
    missed, sizes = 0, []
    for res in out["results"]:
        m = [s for s in expect[res["key"]] if s not in res["plan"]]
        missed += len(m)
        sizes.append(len(res["plan"]))
        print(f"  {res['key']:40} plan {' '.join(res['plan']) or '-'}{'  MISSED ' + ','.join(m) if m else ''}")
    print(f"  -> {name}: changes {len(sizes)}, missed {missed}, mean plan {sum(sizes) / len(sizes):.1f}/{out['scenarios']}")
    return missed


def run_diff(ss, ledger, indexes, tmp):
    """複製の中で 1 件ずつ書き換え、`trace verify check --diff` の流すシナリオに正解が入るか。"""
    wt = os.path.join(tmp, "wt")
    subprocess.run(["git", "clone", "-q", "--shared", ss, wt], check=True)
    head = subprocess.run(["git", "-C", ss, "rev-parse", "HEAD"], check=True, capture_output=True, text=True).stdout.strip()
    subprocess.run(["git", "-C", wt, "checkout", "-q", "--detach", head], check=True)
    missed, sizes = 0, []
    for name, kind, f, find, repl, expect in DIFF_CASES:
        p = os.path.join(wt, f)
        text = open(p, encoding="utf-8", newline="").read()
        if text.count(find) != 1:
            sys.exit(f"{name}: the text to replace is not found exactly once in {f}")
        open(p, "w", encoding="utf-8", newline="").write(text.replace(find, repl))
        args = TRACE + ["verify", "check", "--ledger", ledger, "--index", indexes[kind],
                "--source", wt, "--diff", "--json"] + (["--harness", ",".join(HARNESS)] if kind == "sample" else [])
        r = subprocess.run(args, capture_output=True, text=True, env={**os.environ, "TRACELOOP_LOG": "off"})
        subprocess.run(["git", "-C", wt, "checkout", "-q", "--", f], check=True)
        if r.returncode:
            sys.exit(f"trace verify check --diff failed ({r.returncode}):\n{r.stderr}")
        res = json.loads(r.stdout)["results"][0]
        m = [x for x in expect if x not in res["plan"]]
        missed += len(m)
        sizes.append(len(res["plan"]))
        print(f"  {name:40} plan {' '.join(res['plan']) or '-'}{'  MISSED ' + ','.join(m) if m else ''}")
    print(f"  -> diff: changes {len(sizes)}, missed {missed}, mean plan {sum(sizes) / len(sizes):.1f}")
    return missed


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--statescope", required=True)
    ap.add_argument("--ledger", required=True)
    ap.add_argument("--index")
    ap.add_argument("--sample-index", help="サンプルの定義の索引（StateScope 1.60A 以降。省略時は作る）")
    a = ap.parse_args()
    ss = os.path.abspath(a.statescope)
    with tempfile.TemporaryDirectory() as tmp:
        index = a.index
        if not index:
            index = os.path.join(tmp, "index.json")
            subprocess.run(["dotnet", "run", "--project", os.path.join(ss, "src", "StateScope.Host"), "--", "export", os.path.join(ss, "selftest", "statescope"),
                            "--index", "--out", index], check=True, capture_output=True)
        changes = os.path.join(tmp, "changes.json")
        json.dump([{"key": k, "units": [u]} for k, u, _ in ORACLE], open(changes, "w", encoding="utf-8"))
        r = subprocess.run(TRACE + ["verify", "check", "--ledger", a.ledger, "--index", index,
                            "--source", ss, "--changes", changes, "--json"], capture_output=True, text=True, env={**os.environ, "TRACELOOP_LOG": "off"})
        if r.returncode:
            sys.exit(f"trace verify check failed ({r.returncode}):\n{r.stderr}")
        out = json.loads(r.stdout)
    expect = {k: e for k, _, e in ORACLE}
    missed, sizes = 0, []
    for res in out["results"]:
        m = [s for s in expect[res["key"]] if s not in res["plan"]]
        missed += len(m)
        sizes.append(len(res["plan"]))
        print(f"{res['key']:24} plan {' '.join(res['plan']) or '-'}{'  MISSED ' + ','.join(m) if m else ''}")
    s = out["stats"]
    print(f"changes {len(sizes)}: missed {missed}, mean plan {sum(sizes) / len(sizes):.1f}/{out['scenarios']}; elements {s['elementsLinked']}/{s['elements']}, events {s['eventsLinked']}/{s['events']}")
    # 履歴の回帰（改善のサイクル 2 回目）
    with tempfile.TemporaryDirectory() as tmp:
        sindex = a.sample_index
        if not sindex:
            sindex = os.path.join(tmp, "sample-index.json")
            subprocess.run(["dotnet", "run", "--project", os.path.join(ss, "src", "StateScope.Host"), "--", "export", os.path.join(ss, "sample", "statescope"),
                            "--index", "--out", sindex], check=True, capture_output=True)
        sindex_self = a.index or os.path.join(tmp, "self.json")
        if not a.index:
            subprocess.run(["dotnet", "run", "--project", os.path.join(ss, "src", "StateScope.Host"), "--", "export", os.path.join(ss, "selftest", "statescope"),
                            "--index", "--out", sindex_self], check=True, capture_output=True)
        print("history (self-test definitions):")
        missed += run(ss, a.ledger, sindex_self, HISTORY_SELFTEST, None, tmp, "history-selftest")
        print("history (sample definitions, harness mode):")
        missed += run(ss, a.ledger, sindex, HISTORY_SAMPLE, HARNESS, tmp, "history-sample")
        print("history as working-tree changes (--diff):")
        missed += run_diff(ss, a.ledger, {"self": sindex_self, "sample": sindex}, tmp)
    return 1 if missed else 0


if __name__ == "__main__":
    sys.exit(main())
