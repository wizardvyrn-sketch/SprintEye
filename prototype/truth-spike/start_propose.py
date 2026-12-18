#!/usr/bin/env python3
"""起点の提案の実験（R-18、使い捨て）。依頼文（またはコミットメッセージ）→ 起点にする関数の提案、を規則ごとに測る。

問い: 洗い出しの起点を依頼文から自動で取ると関数の網羅が 44%（手選び 63%）に落ちた（R-13）。
語の分割・語幹・同義語（日本語 → 英語の識別子）・語の重み（IDF）・コメント／文字列との照合で、どこまで埋められるか。

前提: run_regression.py（--no-baseline）で作った features（`short`・`ident`・`cmt` を含む版）のフォルダ。
信号の計算は human_loop.Case（truth-spike の特徴量と一致を確認済み）を再利用する。

使い方: python start_propose.py --feat <features> --repo <git のリポジトリ> --cases <cases-*.json> [--texts <依頼文のフォルダ>]
出力に関数名は含めない（件数と割合だけ）。--show で提案の一覧（関数名）を端末に出す（リポジトリには入れない）。
"""
import argparse
import json
import math
import pathlib
import re
import subprocess
import sys

HERE = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(HERE))
import analyze_signals as A  # noqa: E402
import commit_ids  # noqa: E402
import human_loop as H  # noqa: E402

W = H.W

# 日本語 → 英語の識別子の語幹（一般的なソフトウェア用語。題材ごとに調整しない。実験の前に固定した）
GLOSSARY = {
    "開始": "start begin", "終了": "end finish stop exit quit", "停止": "stop halt", "中断": "interrupt suspend abort pause", "再開": "resume restart",
    "復帰": "resume restore recover", "復元": "restore recover", "回復": "recover restore", "保存": "save store persist", "読込": "load read", "読み込": "load read",
    "書き込": "write", "書出": "export write", "出力": "output export write print", "入力": "input read", "削除": "delete remove clear", "追加": "add append insert",
    "更新": "update refresh", "変更": "change modify set", "設定": "setting config option preference", "表示": "show display render view", "非表示": "hide",
    "画面": "screen window view page", "画像": "image picture", "通知": "notify notification alert toast", "警告": "warn warning", "確認": "confirm check verify",
    "検索": "search find query", "一覧": "list", "履歴": "history log", "記録": "record log", "時間": "time duration timer", "日時": "date time", "日付": "date",
    "期限": "deadline due expire", "タイマー": "timer", "計測": "measure count track", "集計": "aggregate summary total count", "統計": "stat statistic",
    "選択": "select choose pick", "切替": "switch toggle", "切り替": "switch toggle", "有効": "enable valid", "無効": "disable invalid", "実行": "run execute invoke",
    "起動": "start launch boot", "例外": "exception error", "エラー": "error fail", "失敗": "fail error", "成功": "success ok", "初期": "init initial default",
    "初期化": "init reset", "作成": "create make build new", "生成": "generate create build", "解析": "parse analyze", "変換": "convert transform map",
    "比較": "compare diff", "検証": "validate verify check", "判定": "judge decide detect check", "検出": "detect find", "監視": "watch monitor observe",
    "同期": "sync", "通信": "network send request", "送信": "send post", "受信": "receive", "接続": "connect", "認証": "auth login", "ログ": "log",
    "ログイン": "login", "暗号": "crypt encrypt cipher", "復号": "decrypt decode", "パスワード": "password", "ファイル": "file", "フォルダ": "folder directory dir",
    "パス": "path", "名前": "name", "一時": "temp temporary", "定期": "periodic interval schedule", "予定": "schedule plan event", "計画": "plan", "次": "next",
    "前": "prev previous", "戻る": "back return undo", "取消": "cancel undo", "キャンセル": "cancel", "完了": "complete done finish", "状態": "state status",
    "状況": "status state", "項目": "item entry field", "要素": "element item", "ボタン": "button", "メニュー": "menu", "ダイアログ": "dialog", "ウィンドウ": "window",
    "タブ": "tab", "トレイ": "tray", "ホットキー": "hotkey shortcut", "ショートカット": "shortcut hotkey", "キー": "key", "クリック": "click", "ドラッグ": "drag",
    "テーマ": "theme", "色": "color colour", "フォント": "font", "サイズ": "size", "位置": "position location pos", "幅": "width", "高さ": "height",
    "音声": "audio sound voice", "再生": "play playback", "録音": "record audio", "文字": "char text string", "文言": "text message label", "メッセージ": "message",
    "言語": "language locale", "翻訳": "translate locale", "件数": "count", "上限": "max limit", "下限": "min", "範囲": "range", "優先": "priority", "並び": "sort order",
    "集中": "focus concentrate", "作業": "task work job", "タスク": "task", "ユーザー": "user", "データ": "data", "クラッシュ": "crash", "ウィンドウ配置": "window layout",
}
STOP_EN = {"the", "and", "for", "with", "from", "into", "that", "this", "not", "are", "feat", "fix", "docs", "build", "test", "chore", "refactor", "add", "use", "can", "will", "should", "when", "then", "also", "have", "has", "but"}


def stem(w):
    w = w.lower()
    if len(w) > 4 and w.endswith("ies"):
        w = w[:-3] + "y"
    elif len(w) > 5 and w.endswith("ing"):
        w = w[:-3]
    elif len(w) > 4 and w.endswith("ed"):
        w = w[:-2]
    elif len(w) > 3 and w.endswith("s") and not w.endswith("ss"):
        w = w[:-1]
    if len(w) > 3 and w.endswith("e"):
        w = w[:-1]
    return w


def split_ident(s):
    """camelCase・snake_case・数字で語に分ける（StartMode → start, mode）。"""
    parts = re.findall(r"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[0-9]+", s)
    return [p.lower() for p in parts if len(p) >= 2]


def en_terms(text):
    ws = []
    for m in re.findall(r"[A-Za-z][A-Za-z0-9_]+", text):
        ws += split_ident(m)
    return {stem(w) for w in ws if w not in STOP_EN and len(w) >= 3}


def glossary_terms(text):
    out = set()
    for jp, en in GLOSSARY.items():
        if jp in text:
            out |= {stem(x) for x in en.split()}
    return out


CJK = r"[一-鿿゠-ヿー]{2,}"


def jp_bigrams(text):
    out = set()
    for run in re.findall(CJK, text):
        for i in range(len(run) - 1):
            out.add(run[i:i + 2])
    return out


class Doc:
    """1 関数の素材。フィールドごとに語の集合を持つ。"""

    def __init__(self, m):
        t, _, rest = m["short"].partition(".")
        mth = rest if rest else t
        self.method = {stem(w) for w in split_ident(mth.split("(")[0])}
        self.type = {stem(w) for w in split_ident(t)} if rest else set()
        body = set()
        lit_text = []
        for tok in m.get("ident", []):
            if tok[0] in "\"$@":
                lit_text.append(tok)
                body |= {stem(w) for x in re.findall(r"[A-Za-z][A-Za-z0-9_]+", tok) for w in split_ident(x)}
            else:
                body |= {stem(w) for w in split_ident(tok)}
        self.body = body
        self.jp = jp_bigrams(m.get("cmt", "") + " " + " ".join(lit_text))
        cm = m.get("cmt", "")
        self.cmt_en = {stem(w) for x in re.findall(r"[A-Za-z][A-Za-z0-9_]+", cm) for w in split_ident(x)}


def idf_tables(docs):
    n = len(docs)
    df = {}
    for d in docs:
        for term in d.method | d.type | d.body | d.cmt_en:
            df[term] = df.get(term, 0) + 1
    jdf = {}
    for d in docs:
        for b in d.jp:
            jdf[b] = jdf.get(b, 0) + 1
    return (lambda t: math.log(1 + n / df[t]) if t in df else 0.0), (lambda b: math.log(1 + n / jdf[b]) if b in jdf else 0.0)


FIELD_W = dict(method=3.0, type=2.0, body=1.0, cmt=1.0, jp=1.0)


def propose(case, docs, idf, jidf, text, use_gloss, use_jp, w=FIELD_W):
    terms = en_terms(text)
    if use_gloss:
        terms |= glossary_terms(text)
    bis = jp_bigrams(text) if use_jp else set()
    sc = []
    for d in docs:
        s = 0.0
        for t in terms:
            f = max(w["method"] if t in d.method else 0, w["type"] if t in d.type else 0, w["body"] if t in d.body else 0, w["cmt"] if t in d.cmt_en else 0)
            if f:
                s += f * idf(t)
        if bis:
            hit = bis & d.jp
            s += w["jp"] * sum(jidf(b) for b in hit) / math.sqrt(max(1, len(bis)))   # 依頼文の長さで割り負けないよう平方根で緩める
        sc.append(s)
    return sc, terms, bis


def top_k(case, sc, k):
    idx = [i for i in range(len(sc)) if sc[i] > 0]
    idx.sort(key=lambda i: (-sc[i], case.ms[i]["tie"]))
    return idx[:k]


def evaluate(case, S, S_body=()):
    """起点 S（関数の添字）から、手置きの重みで順位をつけ、予算の上位に正解がどれだけ入るか。"""
    if not S and not S_body:
        return 0, 0.0, (0, sum(1 for i, m in enumerate(case.ms) if case.truth[i] and m.get("cls") in ("core", "removed")))
    allS = list(set(S) | set(S_body))
    f = case.feats(allS)
    Sn, Sb = set(S), set(S_body)
    ms = case.ms
    sc = []
    for i, m in enumerate(ms):
        mm = {**m, **f[i], "name": i in Sn, "body": i in Sb and i not in Sn}
        sc.append(sum(A.contributions(mm, W).values()))
    order = sorted(range(len(ms)), key=lambda i: (-sc[i], ms[i]["tie"]))[:case.budget]
    t = sum(case.truth)
    tf = {ms[i]["file"] for i in range(len(ms)) if case.truth[i]}
    hit = sum(case.truth[i] for i in order)
    fhit = len(tf & {ms[i]["file"] for i in order})
    req_t = sum(1 for i in range(len(ms)) if case.truth[i] and ms[i].get("cls") in ("core", "removed"))
    req_h = sum(1 for i in order if case.truth[i] and ms[i].get("cls") in ("core", "removed"))
    return hit, fhit / len(tf), (req_h, req_t)


def relevant_set(case):
    """「関連する起点」= 正解の関数、またはそれに呼び出しで直接つながる関数（人が見れば関連すると判断できるもの）。"""
    rel = {i for i in range(len(case.ms)) if case.truth[i]}
    for i in list(rel):
        rel |= case.nb[i]
    return rel


def load_cases(feat, repo, cfg):
    out = []
    for c in cfg["cases"]:
        p = pathlib.Path(feat) / f"{c['sha']}.json"
        if not p.exists():
            continue
        case = H.Case(feat, repo, c["sha"])
        if sum(case.truth) == 0:
            continue
        out.append((c, case))
    return out


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--feat", required=True)
    ap.add_argument("--repo", required=True)
    ap.add_argument("--cases", required=True)
    ap.add_argument("--texts")
    ap.add_argument("--show", action="store_true")
    ap.add_argument("--ks", default="3,5,8,12,20")
    a = ap.parse_args()
    cfg = json.loads(pathlib.Path(a.cases).read_text(encoding="utf-8"))
    cases = load_cases(a.feat, a.repo, cfg)
    ks = [int(x) for x in a.ks.split(",")]

    def text_of(c):
        if c.get("auto") == "request":
            return commit_ids.request_text(a.texts, c["sha"])
        return subprocess.run(["git", "-C", a.repo, "log", "-1", "--format=%B", commit_ids.rev(c["sha"])], capture_output=True, text=True, encoding="utf-8").stdout

    prep = []
    for c, case in cases:
        docs = [Doc(m) for m in case.ms]
        idf, jidf = idf_tables(docs)
        prep.append((c, case, docs, idf, jidf, text_of(c)))

    def report(label, picker):
        fh, ft, fl, rh, rt, n_s, nrel, nprop = 0, 0, [], 0, 0, 0, 0, 0
        pc = []
        for c, case, docs, idf, jidf, text in prep:
            S = picker(c, case, docs, idf, jidf, text)
            hit, fcov, (qh, qt) = evaluate(case, S)
            fh += hit; ft += sum(case.truth); fl.append(fcov); rh += qh; rt += qt
            pc.append(hit / sum(case.truth))
            n_s += len(S)
            rel = relevant_set(case)
            nrel += sum(1 for i in S if i in rel); nprop += len(S)
        print(f"  {label:46} 関数 合計 {100 * fh / ft:5.1f}% 平均 {100 * sum(pc) / len(pc):5.1f}% 最低 {100 * min(pc):3.0f}% | ファイル 平均 {100 * sum(fl) / len(fl):5.1f}% | 要望側 {100 * rh / max(1, rt):4.0f}% | 起点 平均 {n_s / len(prep):4.1f} 件・関連 {100 * nrel / max(1, nprop):3.0f}%")
        return pc

    print(f"件数 {len(prep)}（正解の合計 {sum(sum(c.truth) for _, c, *_ in prep)}）。予算 = 全体の 20% かつ 60 件以下。関連 = 起点のうち正解またはその呼び出しの隣")
    print("列: 関数の網羅（合計）・平均・最低｜ファイルの網羅（平均）｜要望側（core + removed）｜起点の件数と関連の割合\n")

    print("[基準] 今の自動の規則（R-13: 語を部分一致、合う件数 1〜25 の語を少ない順に最大 12）")
    report("現行（名前・本文の部分一致）", lambda c, case, *_: case.base)

    def mk(use_gloss, use_jp):
        def f(k):
            def g(c, case, docs, idf, jidf, text):
                sc, _, _ = propose(case, docs, idf, jidf, text, use_gloss, use_jp)
                return top_k(case, sc, k)
            return g
        return f

    for label, ug, uj in (("V1 語の分割+語幹+IDF", False, False), ("V2 = V1 + 同義語（日→英）", True, False), ("V3 = V2 + コメント・文字列（日本語の 2 文字組）", True, True), ("V3' = V1 + 日本語のみ（同義語なし）", False, True)):
        print(f"\n[{label}] 上位 K 件を起点に")
        for k in ks:
            report(f"K={k}", mk(ug, uj)(k))

    print("\n[手の込んだ選別] 提案の上位 M 件から、人が「関連する」ものだけを残す場合（oracle: 正解またはその隣だけ残す。人の判断の上限）")
    for ug, uj, lab in ((True, True, "V3"),):
        for m in (5, 10, 20):
            def pick(c, case, docs, idf, jidf, text, m=m, ug=ug, uj=uj):
                sc, _, _ = propose(case, docs, idf, jidf, text, ug, uj)
                rel = relevant_set(case)
                return [i for i in top_k(case, sc, m) if i in rel]
            report(f"{lab} 上位 {m} 件から関連だけ", pick)

    print("\n[ランダム対照] 同じ件数の起点をランダム（正解と無関係）に選ぶ。下限の目安（8 回の平均）")
    import random
    for k in (5, 12):
        vals = []
        for seed in range(8):
            r = random.Random(seed)
            fh = ft = 0
            for c, case, *_ in prep:
                S = r.sample(range(len(case.ms)), min(k, len(case.ms)))
                hit, *_x = evaluate(case, S)
                fh += hit; ft += sum(case.truth)
            vals.append(fh / ft)
        print(f"  ランダム K={k}: 関数 合計 {100 * sum(vals) / len(vals):.1f}%（{100 * min(vals):.0f}〜{100 * max(vals):.0f}%）")

    if a.show:
        print("\n[提案の一覧（端末のみ）] V3 K=8")
        for c, case, docs, idf, jidf, text in prep:
            sc, terms, bis = propose(case, docs, idf, jidf, text, True, True)
            S = top_k(case, sc, 8)
            rel = relevant_set(case)
            print(f"-- {c['version']}  語 {len(terms)}・2 文字組 {len(bis)}")
            for i in S:
                print(f"   {'T' if case.truth[i] else ('r' if i in rel else ' ')} {sc[i]:5.1f} {case.ms[i]['short'][:70]}")


if __name__ == "__main__":
    main()
