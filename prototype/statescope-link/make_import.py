#!/usr/bin/env python3
"""history.json（history.py の出力）から TraceLoop の取り込みファイル（traceloop-import/1）を作る（試作）。

- 機能: StateScope のフォルダ・ファイルの割り当て（FEATURES）。人が付けた名前の代わり
- 変更要求: 版のコミット 1 件 = 1 件（key = 版の名前）。refs にコミットの短いハッシュ
- アイテム: 製品のコード 1 ファイル = 変更箇所 1 件（状態 実装済み）、テストのコード 1 ファイル = 追加テスト 1 件、
  検証の定義（selftest/・sample/statescope/）1 ファイル = 影響確認 1 件、仕様書 1 章 = 文書更新 1 件
  状態: 関門の記録で単体テストが合格と書かれた版のテストは「テスト済み」。それ以外は「実装済み」
使い方: python3 make_import.py [--history prototype-results/history.json] [--out prototype-results/import-history.yaml]
"""
import argparse
import json
import os
import re

HERE = os.path.dirname(os.path.abspath(__file__))

# (key, 名前, 要約, ファイル/フォルダ)。上から順に最初に当たったものに割り当てる
FEATURES = [
    ("core-definitions", "定義の読み込みと検証", "YAML の定義（system・画面・モデル・シナリオ・既知）の型・読み込み・検証",
     ["src/StateScope.Core/Definitions/"]),
    ("core-judging", "判定", "記録とモデルから段階・シナリオの判定（禁止・制約・ダイアログの扱い・時系列）",
     ["src/StateScope.Core/Judging/", "src/StateScope.Core/Verdict.cs"]),
    ("core-exploring", "自動の探索と網羅", "モデルの操作からの探索・網羅の計算", ["src/StateScope.Core/Exploring/"]),
    ("core-records", "記録と出力の形式", "events.jsonl・JUnit", ["src/StateScope.Core/Records/"]),
    ("core-symbols", "状態記号と通信", "状態記号の差分・連番・通信の形・プローブの案内",
     ["src/StateScope.Core/Symbols/", "src/StateScope.Core/Protocol/"]),
    ("core-drafting", "シナリオの下書き", "操作の記録からシナリオの下書き", ["src/StateScope.Core/Drafting/"]),
    ("host-run", "実行（ホスト）", "シナリオの実行・エージェントとの接続・縮小・監視・夜間",
     ["src/StateScope.Host/Runner.cs", "src/StateScope.Host/AgentClient.cs", "src/StateScope.Host/Shrinker.cs",
      "src/StateScope.Host/Watch.cs", "src/StateScope.Host/NightlyRun.cs", "src/StateScope.Host/Explore.cs",
      "src/StateScope.Host/HostCommand.cs", "src/StateScope.Host/LiveSession.cs"]),
    ("host-report", "レポートと仕分け", "report.html・図・AI の仕分け",
     ["src/StateScope.Host/Reporter.cs", "src/StateScope.Host/ReportDiagrams.cs", "src/StateScope.Host/Triage.cs"]),
    ("host-cli", "コマンド（CLI）・確認・MCP", "statescope のコマンド・check・MCP サーバー",
     ["src/StateScope.Host/Cli.cs", "src/StateScope.Host/Program.cs", "src/StateScope.Host/Check.cs",
      "src/StateScope.Host/McpTools.cs", "src/StateScope.Host/"]),
    ("agent-uia", "UIA アダプタ", "WPF/WinForms の画面の読み取りと操作・ダイアログ",
     ["src/StateScope.Agent/UiaAdapter.cs", "src/StateScope.Agent/Win32Dialogs.cs"]),
    ("agent-web", "Web アダプタ", "Playwright での Web の画面の読み取りと操作", ["src/StateScope.Agent/WebAdapter.cs"]),
    ("agent-sources", "ログとデータ源のアダプタ", "ログの行・HTTP のデータ源",
     ["src/StateScope.Agent/LogAdapter.cs", "src/StateScope.Agent/HttpAdapter.cs"]),
    ("agent-runtime", "エージェントの本体", "WebSocket の待ち受け・端末の周期・起動・プローブの口・電源・記録",
     ["src/StateScope.Agent/"]),
    ("probe", "プローブ", "C#・Node・Python のプローブ", ["src/StateScope.Probe/", "probes/"]),
    ("desktop", "デスクトップ画面", "設定・実行・ライブ・見直しの WPF 画面", ["src/StateScope.Desktop/"]),
    ("core-misc", "Core の共通", "版の情報など", ["src/StateScope.Core/"]),
    ("sample-system", "サンプルのシステム", "受付・表示・管理・切り出し・サーバーと仕込みのバグ",
     ["sample/Reception/", "sample/Display/", "sample/Server/", "sample/Shared/", "sample/Cropper/"]),
]

# 検証の資産（機能ではない）。アイテムの種類を決めるだけ
VERIFY_KIND = [
    ("tests/", "追加テスト"),
    ("probes/python/test_", "追加テスト"),
    ("probes/node/test-", "追加テスト"),
    ("selftest/", "影響確認"),
    ("sample/statescope", "影響確認"),
    ("sample/eval.ps1", "影響確認"),
    ("sample/nightly.ps1", "影響確認"),
    ("sample/lan/", "影響確認"),
]


def feature_of(path):
    for key, _name, _sum, prefixes in FEATURES:
        for p in prefixes:
            if path == p or (p.endswith("/") and path.startswith(p)):
                return key
    return None


def kind_of(path):
    for p, k in VERIFY_KIND:
        if path.startswith(p):
            return k
    if path.startswith("docs/spec/"):
        return "文書更新"
    if path.endswith((".cs", ".xaml", ".js", ".py")) and feature_of(path):
        return "変更箇所"
    return None


def q(s):
    s = str(s).replace("\\", "\\\\").replace('"', '\\"').replace("\n", " ")
    return f'"{s}"'


def unit_passed(gates):
    for g in gates.values():
        if re.search(r"\d+\s*合格", g.get("unit", "")):
            return True
    return False


def slug(s):
    return re.sub(r"[^A-Za-z0-9._-]", "-", s)[:40]


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--history", default=os.path.join(HERE, "prototype-results", "history.json"))
    ap.add_argument("--out", default=os.path.join(HERE, "prototype-results", "import-history.yaml"))
    ap.add_argument("--test-features", default=os.path.join(HERE, "prototype-results", "test-features.json"),
                    help="テストのファイル → 機能の対応（assess.py --test-features で作る。無ければ機能なし）")
    a = ap.parse_args()
    hist = json.load(open(a.history, encoding="utf-8"))
    test_feat = json.load(open(a.test_features, encoding="utf-8")) if os.path.exists(a.test_features) else {}

    out = ['format: "traceloop-import/1"', 'root: "ss"', "generated:",
           '  by: "prototype/statescope-link/make_import.py（StateScope の git 履歴と plan.md から機械で作った下書き）"',
           f'  at: "{hist["changes"][-1]["date"]}"',
           f'  sources: ["git log（{hist["repo_head"][:7]} まで）", "docs/plan.md（版ごとの関門の結果・確かめていないこと）"]',
           "", "features:"]
    for key, name, summ, prefixes in FEATURES:
        out += [f"  - key: {q(key)}", f"    name: {q(name)}", f"    summary: {q(summ)}", "    files:"]
        out += [f"      - {q(p)}" for p in prefixes]
    out += ["", "changes:"]
    seen_items = set()
    for c in hist["changes"]:
        ckey = slug("v" + c["key"]) if c["versions"] else slug("c-" + c["key"])
        title = c["subject"][:100]
        feats = sorted({feature_of(f["path"]) for f in c["files"] if feature_of(f["path"])})
        out += [f"  - key: {q(ckey)}", f"    title: {q(title)}", f"    refs: [{q(c['sha'][:7])}]", '    status: "対応中"']
        if feats:
            out.append("    features: [" + ", ".join(q(f) for f in feats) + "]")
        gnote = "; ".join(f"{v}: 単体 {g['unit'][:40]} / 自己試験 {g['selftest'][:40]} / サンプル {g['sample'][:30]} / eval {g['eval'][:30]}"
                          for v, g in c["gates"].items())
        out.append(f"    notes: {q(('関門の記録: ' + gnote) if gnote else '関門の記録: なし（plan.md の表に行が無い）')[:1000]}")
        items = []
        passed = unit_passed(c["gates"])
        n = 0
        for f in c["files"]:
            p = f["path"]
            k = kind_of(p)
            if not k or f["status"] == "D":
                continue
            n += 1
            ikey = f"{ckey}-{n}"
            if ikey in seen_items:
                continue
            seen_items.add(ikey)
            feat = feature_of(p) or test_feat.get(p)
            funcs = [fn for fn in f.get("functions", []) if not fn.endswith("Exception")]
            summ = {"変更箇所": "変更: ", "追加テスト": "テスト: ", "影響確認": "検証の定義: ", "文書更新": "仕様: "}[k]
            summ += p.rsplit("/", 1)[-1] + (f"（{', '.join(funcs[:4])}{' ほか' if len(funcs) > 4 else ''}）" if funcs else "")
            status = "テスト済み" if (k == "追加テスト" and passed and p.startswith("tests/")) else "実装済み"
            lines = [f"      - key: {q(ikey)}", f"        kind: {q(k)}", f"        summary: {q(summ[:200])}"]
            if feat:
                lines.append(f"        feature: {q(feat)}")
            lines.append(f"        status: {q(status)}")
            if k == "文書更新":
                lines += ["        document:", f"          file: {q(p)}"]
            else:
                lines += ["        target:", f"          file: {q(p)}"]
                if funcs and p.endswith(".cs"):
                    lines += [f"          hint: {q(funcs[0])}", '          kind: "関数"']
            items += lines
        if items:
            out.append("    items:")
            out += items
    os.makedirs(os.path.dirname(a.out), exist_ok=True)
    open(a.out, "w", encoding="utf-8").write("\n".join(out) + "\n")
    print(f"features {len(FEATURES)}  changes {len(hist['changes'])}  items {len(seen_items)} -> {a.out}")


if __name__ == "__main__":
    main()
