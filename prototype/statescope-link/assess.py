#!/usr/bin/env python3
"""StateScope の版ごとに「動作確認は足りていたか」を機械で点検する（試作、使い捨て）。

入力:
  - history.json（history.py の出力）
  - TraceLoop の台帳の索引（trace scan --reverse の後の cache/trace.db: 記号と呼び出し）
  - StateScope のリポジトリ（git grep で、その版の時点の定義・テストを読む。書かない）
  - TraceLoop の CLI（trace impact --file ... --json で、変更したファイルからの影響の候補）
出力（prototype-results/）:
  - assessment.json / assessment.md: 版ごとの判定と、足りないものの一覧
  - import-gaps.yaml: 足りないものを、同じ変更要求の新しいアイテム（未着手）として取り込むファイル
  - test-features.json: テストのファイル → 主に確かめている機能（make_import.py が使う）

点検の観点（版 = 変更要求 1 件ごと）:
  L 層:   変えた機能から求められる確かめの層（単体・自己試験・サンプル・eval・プローブ）が、関門の記録で合格しているか
  K 書き方: 新しく出てきた定義のキーが、サンプル・自己試験の定義（シナリオの水準）で使われているか
  N 画面: デスクトップ画面に足した x:Name が、自己試験の画面・モデル・シナリオで参照されているか
  U 関数: 変えた Core・Host の関数と、その影響の候補（trace impact）に、単体テストから呼び出しで届くか
  R 残り: plan.md の「確かめていないこと」に、その版の項目が残っているか（情報。判定は下げない）
"""
import argparse
import collections
import json
import os
import re
import sqlite3
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
from make_import import feature_of, slug  # noqa: E402

# 機能 → 求める確かめの層（StateScope の CLAUDE.md の「関門」と「自己試験の見直し表」から）
REQUIRED = {
    "core-definitions": {"unit", "sample"},
    "core-judging": {"unit", "sample", "eval"},
    "core-exploring": {"unit"},
    "core-records": {"unit"},
    "core-symbols": {"unit", "sample"},
    "core-drafting": {"unit"},
    "core-misc": set(),
    "host-run": {"unit", "sample", "selftest"},
    "host-cli": {"unit", "selftest"},
    "host-report": {"unit", "selftest"},
    "agent-uia": {"sample", "selftest", "eval"},
    "agent-web": {"sample", "eval"},
    "agent-sources": {"sample"},
    "agent-runtime": {"sample", "selftest"},
    "probe": {"probe", "sample"},
    "desktop": {"selftest"},
    "sample-system": {"sample", "eval"},
}
UNIT_TESTABLE = ("core-", "host-")
FRAMEWORK_CALLBACKS = {"ReadYaml", "WriteYaml", "Accepts", "Main", "Dispose", "ToString", "Equals", "GetHashCode"}
GENERIC_KEYS = {"schema", "name", "kind", "terminal", "scenario", "when", "reason", "pattern", "contains",
                "title", "class", "main", "args", "env", "do", "off", "wait", "max", "allow", "row", "column",
                "until", "command", "id", "type", "value", "values", "text", "path"}
SCENARIO_PATHS = ["sample/statescope", "sample/statescope-lan", "selftest/statescope"]


def sh(*cmd, cwd=None):
    r = subprocess.run(list(cmd), cwd=cwd, capture_output=True, text=True, encoding="utf-8", errors="replace")
    return r.stdout


def git_grep_files(repo, rev, pattern, paths):
    out = sh("git", "-C", repo, "grep", "-l", "-E", pattern, rev, "--", *paths)
    return sorted({line.split(":", 1)[1] for line in out.splitlines() if ":" in line})


def layer_status(gates):
    """関門の記録（1 版または複数版）→ 層ごとの pass / partial / skipped / missing と根拠の文。"""
    st = {}
    if not gates:
        return {k: ("missing", "関門の記録なし") for k in ("unit", "selftest", "sample", "eval", "probe")}
    # 複数の版をまとめたコミットは、最後の版の関門が全体の最終の状態を確かめている
    last = list(gates.items())[-1:]
    for _v, g in last:
        def put(k, s, why):
            order = {"missing": 0, "skipped": 1, "partial": 2, "pass": 3}
            if k not in st or order[s] < order[st[k][0]]:      # 複数版のときは一番弱いもの
                st[k] = (s, why)
        u = g.get("unit", "")
        put("unit", "pass" if re.search(r"\d+\s*合格", u) else "missing", u[:60])
        s = g.get("selftest", "")
        if re.search(r"変えていない", s):
            put("selftest", "skipped", s[:60])
        elif re.search(r"要確認", s) or re.search(r"(\d)\s*/\s*(\d)", s) and not re.search(r"(\d)/\1", s):
            put("selftest", "partial", s[:80])
        elif re.search(r"合格", s):
            put("selftest", "pass", s[:60])
        else:
            put("selftest", "missing", s[:60])
        sm = g.get("sample", "")
        put("sample", "pass" if re.search(r"合格", sm) else ("skipped" if "変えていない" in sm else "missing"), sm[:60])
        e = g.get("eval", "")
        if e.startswith("省") or "省いた" in e[:10] or e.strip() in ("—", "-", ""):
            put("eval", "skipped", e[:80] if e.strip() not in ("—", "-", "") else "記録なし（—）")
        else:
            put("eval", "pass", e[:60])
        note = (u + " " + g.get("note", ""))
        put("probe", "pass" if re.search(r"プローブ.*(テスト|試験).*合格|Python のプローブ", note) else "missing", note[:60])
    return st


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("repo")
    ap.add_argument("--ledger", default=os.path.join(HERE, "prototype-results", "ledger"))
    ap.add_argument("--trace", default="dotnet run --no-build --project " +
                    os.path.normpath(os.path.join(HERE, "..", "..", "src", "TraceLoop.Cli")) + " --")
    ap.add_argument("--from-version", default="1.12A", help="これより前の版は U（関数）と impact を省く（関門の表が無い）")
    ap.add_argument("--test-features", action="store_true", help="test-features.json だけ作って終わる")
    a = ap.parse_args()
    res = os.path.join(HERE, "prototype-results")
    hist = json.load(open(os.path.join(res, "history.json"), encoding="utf-8"))
    db = sqlite3.connect(os.path.join(a.ledger, "cache", "trace.db"))

    # ---- 呼び出しの索引: 単体テストから届く関数（深さつき）
    sym_file = dict(db.execute("select symbol, file from an_symbols where root='ss'"))
    calls = collections.defaultdict(set)
    for s, d in db.execute("select src, dst from an_calls where root='ss'"):
        calls[s].add(d)
    tests = [s for s, f in sym_file.items() if f.startswith("tests/")]
    reach = {}                      # symbol -> 最短の深さ（テストの関数から）
    frontier = [(t, 0) for t in tests]
    for t in tests:
        reach[t] = 0
    while frontier:
        nxt = []
        for s, dep in frontier:
            if dep >= 6:
                continue
            for d in calls.get(s, ()):
                if d not in reach:
                    reach[d] = dep + 1
                    nxt.append((d, dep + 1))
        frontier = nxt

    # テストのファイル → 主な機能（深さ 1〜2 で呼ぶ製品の関数の機能の多数決）
    tf = collections.defaultdict(collections.Counter)
    for t in tests:
        for d in calls.get(t, ()):
            for d2 in {d} | calls.get(d, set()):
                f = feature_of(sym_file.get(d2, ""))
                if f:
                    tf[sym_file[t]][f] += 1
    test_features = {k: v.most_common(1)[0][0] for k, v in tf.items()}
    json.dump(test_features, open(os.path.join(res, "test-features.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    if a.test_features:
        print(f"test-features: {len(test_features)} files")
        return

    def vnum(v):
        m = re.match(r"(\d+)\.(\d+)([A-Z])", v or "")
        return (int(m.group(1)), int(m.group(2)), m.group(3)) if m else (0, 0, "")

    start = vnum(a.from_version)
    results = []
    for c in hist["changes"]:
        r = {"key": c["key"], "sha": c["sha"][:7], "date": c["date"], "subject": c["subject"], "gaps": [], "info": []}
        feats = sorted({feature_of(f["path"]) for f in c["files"] if feature_of(f["path"]) and f["status"] != "D"})
        r["features"] = feats
        req = set().union(*[REQUIRED.get(f, set()) for f in feats]) if feats else set()
        if any(f["path"].startswith("sample/statescope") or f["path"].startswith("sample/eval") for f in c["files"]):
            req.add("sample")
        r["required"] = sorted(req)
        ls = layer_status(c["gates"])
        r["layers"] = {k: list(v) for k, v in ls.items()}
        # L: 層
        for k in sorted(req):
            s, why = ls.get(k, ("missing", ""))
            if s == "missing":
                r["gaps"].append({"kind": "L", "what": f"層 {k} の合格の記録が無い", "detail": why, "item": "影響確認"})
            elif s == "skipped":
                r["gaps"].append({"kind": "L-skip", "what": f"層 {k} を省いた", "detail": why, "item": "影響確認"})
            elif s == "partial":
                r["info"].append(f"層 {k} は一部（{why}）")
        # K: 新しい定義のキー
        rev = c["sha"]
        parent = rev + "^"
        kres = []
        for key in c["new_definition_keys"]:
            if key in GENERIC_KEYS:
                continue
            pat = rf"(^|[ {{,\[-]){key}:"
            before = git_grep_files(a.repo, parent, pat, SCENARIO_PATHS + ["tests"])
            if before:
                continue                      # 前からある書き方（新しいキーではない）
            scen = git_grep_files(a.repo, rev, pat, SCENARIO_PATHS)
            unit = git_grep_files(a.repo, rev, pat, ["tests"])
            spike = git_grep_files(a.repo, rev, pat, ["prototype"])
            scen_head = git_grep_files(a.repo, "HEAD", pat, SCENARIO_PATHS)
            level = "シナリオ" if scen else ("単体のみ" if unit else ("試作のみ" if spike else "なし"))
            kres.append({"key": key, "level": level, "scenario_files": scen, "unit_files": unit,
                         "spike_files": spike, "scenario_files_at_head": scen_head})
            if not scen:
                later = "（後の版で使われた: " + ", ".join(scen_head[:2]) + "）" if scen_head else ""
                r["gaps"].append({"kind": "K", "what": f"定義のキー `{key}` をサンプル・自己試験の定義で使っていない",
                                  "detail": f"確かめの水準: {level}（キーを書いた定義が無い＝既定値でだけ動いた可能性）{later}", "item": "影響確認"})
        r["keys"] = kres
        # N: デスクトップ画面の名前
        nres = []
        for name in c["new_desktop_names"]:
            at = git_grep_files(a.repo, rev, rf"\b{name}\b", ["selftest"])
            head = git_grep_files(a.repo, "HEAD", rf"\b{name}\b", ["selftest"])
            nres.append({"name": name, "selftest_at_version": bool(at), "selftest_at_head": bool(head)})
        missing_names = [n["name"] for n in nres if not n["selftest_at_head"]]
        r["names"] = {"added": len(nres), "in_selftest_at_version": sum(n["selftest_at_version"] for n in nres),
                      "in_selftest_at_head": sum(n["selftest_at_head"] for n in nres), "missing_at_head": missing_names}
        if nres and missing_names and ls.get("selftest", ("missing",))[0] != "missing":
            r["info"].append(f"画面の名前 {len(missing_names)}/{len(nres)} 個は自己試験が参照していない（見た目の要素を含む）")
        # U: 関数と影響の候補（単体テストの届き）
        if c["versions"] and vnum(c["versions"][0]) >= start:
            changed, reached, missing, framework, integ = [], [], [], [], []
            for f in c["files"]:
                p = f["path"]
                fe = feature_of(p)
                if not p.endswith(".cs") or not fe or not fe.startswith(UNIT_TESTABLE) or f["status"] == "D":
                    continue
                syms = [s for s, ff in sym_file.items() if ff == p]
                for fn in f.get("functions", []):
                    hit = [s for s in syms if re.search(rf"\.{re.escape(fn)}(\(|$)", s)]
                    if not hit:
                        continue
                    changed.append(fn)
                    best = min((reach.get(s, 99) for s in hit))
                    label = f"{p.rsplit('/', 1)[-1]}:{fn}"
                    if best <= 4:
                        reached.append(label)
                    elif fn in FRAMEWORK_CALLBACKS:
                        framework.append(label)       # ライブラリが呼ぶ（静的な呼び出しでは追えない）
                    elif REQUIRED.get(fe, set()) & {"sample", "selftest"} and all(
                            ls.get(k, ("missing",))[0] in ("pass", "partial") for k in REQUIRED[fe] & {"sample", "selftest"}):
                        integ.append(label)           # 単体は届かないが、結合の層（サンプル・自己試験）は合格
                    else:
                        missing.append(label)
            r["functions"] = {"changed_found": len(changed), "reached": len(reached), "not_reached": missing,
                              "framework": framework, "integration_only": integ}
            files = [f["path"] for f in c["files"] if f["path"].endswith(".cs") and feature_of(f["path"]) and
                     f["status"] != "D" and any(ff == f["path"] for ff in sym_file.values())]
            if files:
                args = a.trace.split() + ["impact", "--ledger", a.ledger, "--json"]
                for p in files[:12]:
                    args += ["--file", p]
                try:
                    imp = json.loads(sh(*args))
                    cands = [x for x in imp["candidates"] if x["in_budget"]]
                except Exception:
                    cands = []
                prod = [x for x in cands if not x["file"].startswith("tests/") and
                        (feature_of(x["file"]) or "").startswith(UNIT_TESTABLE)]
                hit = [x for x in prod if reach.get(x["symbol"], 99) <= 4]
                tests_in = [x for x in cands if x["file"].startswith("tests/")]
                r["impact"] = {"candidates": len(cands), "unit_testable": len(prod), "reached": len(hit),
                               "tests_in_candidates": len(tests_in),
                               "not_reached": [x["symbol"].split("(")[0].split(".")[-2] + "." +
                                               x["symbol"].split("(")[0].split(".")[-1] for x in prod if x not in hit][:15]}
            if integ:
                r["gaps"].append({"kind": "U-int", "what": f"変えた関数 {len(integ)}/{len(changed)} 個は単体テストが届かず、結合の層（サンプル・自己試験）だけが確かめ（通ったかは記録から分からない）",
                                  "detail": ", ".join(integ[:8]) + (" ほか" if len(integ) > 8 else ""), "item": "影響確認"})
            if framework:
                r["info"].append(f"ライブラリから呼ばれる関数 {len(framework)} 個は静的に追えない: {', '.join(framework[:4])}")
            if missing:
                ratio = len(missing) / max(1, len(changed))
                r["gaps"].append({"kind": "U", "what": f"変えた Core・Host の関数 {len(missing)}/{len(changed)} 個に単体テストが届かない",
                                  "detail": ", ".join(missing[:8]) + (" ほか" if len(missing) > 8 else ""),
                                  "item": "追加テスト", "ratio": ratio})
        # R: 確かめていないこと
        for v, items in c["unverified"].items():
            for it in items:
                r["info"].append(f"確かめていないこと（{v}）: {it[:120]}")
        r["residual"] = sum(len(v) for v in c["unverified"].values())
        # 判定
        hard = [g for g in r["gaps"] if g["kind"] == "L"]
        soft = [g for g in r["gaps"] if g["kind"] in ("K", "L-skip", "U-int") or (g["kind"] == "U" and g.get("ratio", 0) < 0.5)]
        u_big = [g for g in r["gaps"] if g["kind"] == "U" and g.get("ratio", 0) >= 0.5]
        if not c["gates"]:
            r["verdict"] = "記録なし"
        elif hard or u_big:
            r["verdict"] = "不足"
        elif soft:
            r["verdict"] = "一部"
        else:
            r["verdict"] = "十分"
        results.append(r)

    json.dump(results, open(os.path.join(res, "assessment.json"), "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    write_md(results, os.path.join(res, "assessment.md"))
    write_gaps(results, hist, os.path.join(res, "import-gaps.yaml"))
    cnt = collections.Counter(r["verdict"] for r in results)
    print("verdicts:", dict(cnt))


def write_md(results, path):
    L = ["# StateScope の版ごとの動作確認の点検（機械の下書き）", "",
         "| 版 | 日付 | 機能 | 求める層 | 層の記録 | 定義のキー（シナリオで使用/新規） | 関数（単体が届く/変更） | 影響の候補（単体が届く/候補） | 残り | 判定 |",
         "|---|---|---|---|---|---|---|---|---|---|"]
    for r in results:
        lay = " ".join(f"{k}:{'○' if v[0] == 'pass' else '△' if v[0] == 'partial' else '省' if v[0] == 'skipped' else '×'}"
                       for k, v in sorted(r["layers"].items()) if k in r["required"])
        ks = f"{sum(1 for k in r['keys'] if k['level'] == 'シナリオ')}/{len(r['keys'])}" if r["keys"] else "—"
        fn = f"{r['functions']['reached']}/{r['functions']['changed_found']}" if r.get("functions") else "—"
        im = f"{r['impact']['reached']}/{r['impact']['unit_testable']}" if r.get("impact") else "—"
        L.append(f"| {r['key']} | {r['date']} | {len(r['features'])} | {','.join(r['required']) or '—'} | {lay or '—'} | {ks} | {fn} | {im} | {r['residual']} | **{r['verdict']}** |")
    L += ["", "## 足りないもの（版ごと）", ""]
    for r in results:
        if not r["gaps"] and not r["info"]:
            continue
        L.append(f"### {r['key']}（{r['sha']}）{r['subject'][:80]} — {r['verdict']}")
        for g in r["gaps"]:
            L.append(f"- [{g['kind']}] {g['what']} — {g['detail']}")
        if r.get("impact") and r["impact"]["not_reached"]:
            L.append(f"- [impact] 単体テストが届かない影響の候補: {', '.join(r['impact']['not_reached'][:10])}")
        for i in r["info"][:6]:
            L.append(f"- （情報）{i}")
        L.append("")
    open(path, "w", encoding="utf-8").write("\n".join(L) + "\n")


def write_gaps(results, hist, path):
    def q(s):
        return '"' + str(s).replace("\\", "\\\\").replace('"', '\\"').replace("\n", " ") + '"'
    keys = {c["key"]: c for c in hist["changes"]}
    out = ['format: "traceloop-import/1"', 'root: "ss"', "generated:",
           '  by: "prototype/statescope-link/assess.py（動作確認の点検の下書き。足りないものを未着手のアイテムにする）"',
           "changes:"]
    for r in results:
        gaps = [g for g in r["gaps"] if g["kind"] in ("L", "L-skip", "K", "U", "U-int")]
        if not gaps or r["verdict"] == "記録なし":
            continue
        c = keys[r["key"]]
        ckey = slug("v" + c["key"]) if c["versions"] else slug("c-" + c["key"])
        out += [f"  - key: {q(ckey)}", f"    title: {q(c['subject'][:100])}", "    items:"]
        for i, g in enumerate(gaps, 1):
            out += [f"      - key: {q(ckey + '-gap' + str(i))}", f"        kind: {q(g['item'])}",
                    f"        summary: {q(('点検: ' + g['what'])[:200])}", '        status: "未着手"',
                    f"        notes: {q(('推定: ' + g['detail'])[:400])}"]
    open(path, "w", encoding="utf-8").write("\n".join(out) + "\n")


if __name__ == "__main__":
    main()
