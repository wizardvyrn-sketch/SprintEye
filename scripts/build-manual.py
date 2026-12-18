"""画面の画像つきの操作手順書（自己完結の HTML 1 枚）を作る。

使い方:
    TraceLoop.exe shots --out dist/shots          # 画面を手順どおりに操作して PNG を作る（窓は画面の外。デスクトップは操作しない）
    python scripts/build-manual.py [--shots dist/shots] [--out dist/TraceLoop-manual.html]

画像は HTML に埋め込む（base64。ファイル 1 枚で配れる）。画像の名前は src/TraceLoop.App/ui/src/shots.ts と対応する。
手順の文は、画面の文言（日本語）と合わせてある。画面を変えたら、画像を撮り直し、ここの文も見直す。
"""
from __future__ import annotations

import argparse
import base64
import html
import pathlib
import re
import sys
from datetime import date

ROOT = pathlib.Path(__file__).resolve().parent.parent


def version() -> str:
    m = re.search(r"<DisplayVersion>([^<]+)</DisplayVersion>", (ROOT / "src/Directory.Build.props").read_text(encoding="utf-8"))
    return m.group(1) if m else "?"


# (画像の名前, 見出し, 手順の文（<b> で画面の文言を強調してよい）, 補足)
STEPS: list[dict] = [
    dict(
        id="s1", title="1. プロジェクトを作る", intro="ソースのあるフォルダを選んで、台帳（この PC の記録の置き場所）を作ります。ソースには何も書きません（読むだけ）。",
        figs=[
            dict(img="01-start", cap="最初の画面（台帳がまだ無いとき）。「はじめる」だけが出ます",
                 items=["スタートメニューの <b>TraceLoop</b>（または <code>TraceLoop.exe</code>）を起動します",
                        "上の帯に「台帳がありません」と出て、<b>新しいプロジェクトを作る</b>の欄が開いています"]),
            dict(img="02-folder", cap="フォルダを選ぶと、プロジェクト名が自動で入ります",
                 items=["<b>フォルダを選ぶ…</b>を押し、Windows のフォルダ選択で、ソースのあるフォルダ（例 <code>D:\\work\\MyApp</code>）を選びます",
                        "<b>プロジェクト名</b>にフォルダ名が入ります。必要なら直します",
                        "<b>台帳を作る</b>を押します（<b>詳しい設定</b>のソースの名前は、ふつう <code>app</code> のままで構いません）"]),
        ],
        note="台帳は、この PC の <code>%LOCALAPPDATA%\\TraceLoop\\ledgers\\プロジェクト名</code> に作られます（画像の <code>C:\\TraceLoopDemo</code> は、手順書用の例です）。ソースのフォルダの中には作れません。",
    ),
    dict(
        id="s2", title="2. 別の Claude に渡す指示を作る", intro="ソースを読める別のアカウントの Claude（Claude Code など）に、取り込みファイルを作らせるための指示を作ります。",
        figs=[
            dict(img="03-prompt", cap="台帳を作ると、自動で手順 2 に進みます。作成の指示がもう出ています",
                 items=["上の帯に、作ったプロジェクト名とソース（root）が出ます", "<b>作成の指示</b>の本文に、プロジェクト名・ソースの場所・出力するファイル名が入っています"]),
            dict(img="04-manual", cap="手作業の資料と、追加の観点を指定します",
                 items=["<b>資料を追加…</b>を押して、手作業で整理した開発タスク・影響個所の資料（Excel・Markdown など）を選びます。複数選べます。名前が指示に入り、相手の Claude が読みます",
                        "<b>相手が作るファイルの名前</b>は、そのままで構いません",
                        "見てほしい観点があれば、<b>追加の観点</b>に 1 行に 1 つ書きます（例 帳票への影響も探す）"]),
            dict(img="05-copied", cap="コピーして、別の Claude に貼ります",
                 items=["<b>クリップボードにコピー</b>を押します（「コピーしました ✓」と出ます）。コピーできないときは<b>ファイルに保存…</b>（UTF-8 で保存されます）",
                        "ソースと資料のあるフォルダで開いた Claude に、貼り付けて実行させます。Claude が取り込みファイル（<code>.yml</code>）を作ります"]),
            dict(img="06-check-prompt", cap="できあがったファイルは、点検の指示で点検させます",
                 items=["<b>点検の指示</b>に切り替えて、同じようにコピーし、Claude に貼ります",
                        "Claude がソースと資料に照らして点検し、直したファイル（<code>….fixed.yml</code>）と報告を出します。できたファイルを、この PC に持ってきます"]),
        ],
        note="<b>会社の規則に従ってください</b>: 別の Claude に渡すもの（ソース・資料）と、持ち込むファイルは、会社の規約・承認の範囲で扱います。TraceLoop 自体は、何も外へ送りません。",
    ),
    dict(
        id="s3", title="3. 取り込みファイルを検査する", intro="できたファイルを選んで検査します。形式・参照・ソースとの照合を調べるだけで、台帳には何も書きません。",
        figs=[
            dict(img="07-check-empty", cap="<b>ファイルができた → 次へ（検査する）</b>で、この画面に来ます",
                 items=["<b>取り込みファイルを選ぶ…</b>を押し、持ってきた <code>.yml</code> を選びます。選ぶと自動で検査が始まります"]),
            dict(img="08-check-error", cap="エラーがあるとき（取り込めません）",
                 items=["<b>エラー</b>の件数と、指摘の一覧が出ます。各行に、内容・種類（<code>E_REF</code> など）・何行目・どの項目かが出ます",
                        "ファイルを直して<b>もう一度検査する</b>を押します。直すのが難しいときは、<b>指示へ戻る</b>で点検の指示を作り、別の Claude に直させます"]),
            dict(img="09-check-ok", cap="エラーが無くなったとき",
                 items=["<b>エラーはありません</b>と出ます。警告は取り込みを止めません。1 件ずつ見て、直すか、このままでよいか決めます",
                        "<b>結び付いたのは …%</b>は、ソースのうち機能・アイテムに入っているファイルの割合です。入っていないフォルダがあれば、別の Claude に足させます",
                        "<b>次へ（取り込む）</b>を押します"]),
        ],
        note="エラーの例: 存在しない機能の参照（<code>E_REF</code>）、使えない状態の語（<code>E_RULE</code>。完了・確認済みは取り込み後に台帳で付けます）、ファイルの書式の誤り（<code>E_YAML</code>・<code>E_SCHEMA</code>）。",
    ),
    dict(
        id="s4", title="4. 取り込む", intro="何が増えるかを確かめて、台帳に取り込みます。",
        figs=[
            dict(img="10-import", cap="取り込みの予行",
                 items=["種類ごとに、<b>新しく入る</b>件数と、<b>すでにあって飛ばす</b>件数が出ます。同じ名前（key）のものは台帳側を優先し、上書きしません",
                        "<b>新しく入るものの一覧</b>を開くと、中身が見えます",
                        "<b>取り込む</b>を押します（1 回の取り込みは、全部入るか、何も入らないかのどちらかです）"]),
        ],
        note="取り込んだものは<b>下書き</b>です（履歴に「取り込み」と残ります）。状態の確定や協議の決定は、あとで人が行います。",
    ),
    dict(
        id="s5", title="5. 確かめる", intro="取り込んだ内容が正しいか、画面で確かめます。",
        figs=[
            dict(img="11-done", cap="取り込みが済んだ画面", items=["取り込んだ件数が出ます。<b>台帳の概要を見る</b>・<b>システムマップを見る</b>・<b>未決一覧を見る</b>から、確かめたい画面へ進みます",
                                                                   "別のファイルも取り込むときは<b>別のファイルも取り込む</b>を押します"]),
            dict(img="12-overview", cap="台帳の概要", items=["機能・検査事項・変更要求・協議事項の件数と、台帳の点検（記録どうしの食い違い・放置）が出ます"]),
            dict(img="13-map", cap="システムマップ", items=["機能（泡）と、変更要求のアイテム・未決の協議（衛星）の状態が地図で見えます。右の「要注意」から、手が要るものを順に見られます",
                                                          "ソースを解析していないときは、泡の大きさ・データ・線は出ません（アルファでは、解析は別の Claude が行います）"]),
            dict(img="14-discussions", cap="未決一覧", items=["取り込んだ協議事項（未回答）が並びます。回答・決定・保留・取り下げ・案の追加ができます"]),
        ],
        note="機能の分け方・影響個所が正しいかを、必ず人が確かめて、直してください（取り込みは下書きです）。",
    ),
    dict(
        id="s6", title="6. 変更要求を進める（画面）", intro="取り込んだあとの進捗は、左の帯の<b>変更要求</b>で管理します。一覧から変更要求を 1 件選ぶと、タブごとに操作できます（この章には、まだ画面の画像がありません）。",
        figs=[],
        body="""<table>
<thead><tr><th>タブ</th><th>できること</th></tr></thead>
<tbody>
<tr><td style="white-space:nowrap"><b>開発アイテム</b></td><td><ol class="fig-items">
<li>進めたいアイテムの左の四角にチェックを付けます。<b>未完了を選ぶ</b>で、終わっていないものを一度に選べます</li>
<li><b>状態を変える</b>（未着手・実装済み・テスト済み・対象外）か<b>確認済みにする</b>（確認方法 実機・レビュー・その他・整理）を選びます。対象外は理由が必須です（空の間はボタンが押せません）</li>
<li><b>選んだアイテムに適用</b>を押します。1 件でもできないものがあれば、全体を断って理由を出します（何も変わりません）</li></ol></td></tr>
<tr><td style="white-space:nowrap"><b>振り分け</b></td><td><ol class="fig-items">
<li>洗い出しの候補（関数）が、順位・理由つきで並びます。<b>ソースを解析した台帳でだけ</b>使えます（<code>trace scan --reverse</code>。.NET SDK が要ります）</li>
<li>候補にチェックを付け、<b>対象</b>（開発アイテムの番号を振ります）・<b>対象外</b>（理由が必須）・<b>要調査</b>を選んで<b>選んだ候補に適用</b>。決定は<b>未決に戻す</b>で取り消せます（番号を振ったものは、開発アイテムの状態で直します）</li>
<li>上の<b>起点: …</b>を開くと、洗い出しの起点（語・機能）を足したり外したりできます。札に合う関数の件数が出て、多すぎる語には警告が出ます。依頼文から語の提案も受けられます。<b>この起点で洗い出す</b>を押すと、変更要求の起点もその起点に置き換わります（履歴に残ります）</li></ol></td></tr>
<tr><td style="white-space:nowrap"><b>完了・中止</b></td><td><ol class="fig-items">
<li>完了の条件（全アイテムが確認済みか対象外・紐づく協議がすべて決定）を満たしていれば<b>完了にする</b></li>
<li>満たしていなければ、止めているものが 1 行ずつ出ます。<b>持ち越して閉じる</b>（持ち越し先は既存の変更要求の ID か、新しい題名）か、<b>強制して閉じる</b>（理由が必須）。いつでも<b>中止する</b>（理由が必須）</li>
<li>閉じた変更要求は、同じタブで<b>開き直せます</b>（理由が必須）</li></ol></td></tr>
<tr><td style="white-space:nowrap"><b>動作確認</b></td><td>StateScope の定義と照らして、流すシナリオと足りない確認を出します（<code>local.yml</code> の <code>verify.statescope</code> が要ります。試行では使わなくて構いません）</td></tr>
</tbody></table>""",
        note="画面の操作も、コマンド（<code>trace item bulk-status</code>・<code>trace screen</code>・<code>trace cr close</code> など）と同じ規則で動きます。どちらで行っても台帳の結果は同じです。",
    ),
]

AFTER = """
<h2 id="after">取り込んだあとの進め方</h2>
<table>
<thead><tr><th>やりたいこと</th><th>方法</th></tr></thead>
<tbody>
<tr><td>協議の回答・決定</td><td>画面の「未決一覧」</td></tr>
<tr><td>アイテムの状態を進める・確認済みにする</td><td>画面の「変更要求」→「開発アイテム」タブ（6 章）。コマンドなら <code>trace item status C2611_001-01 実装済み</code>・<code>trace item verify C2611_001-01 --method レビュー</code></td></tr>
<tr><td>洗い出しの候補を振り分ける</td><td>画面の「変更要求」→「振り分け」タブ（解析した台帳だけ）。コマンドなら <code>trace screen C2611_001 --rank 1 --decision 対象</code></td></tr>
<tr><td>変更要求を完了・持ち越し・中止・開き直す</td><td>画面の「変更要求」→「完了・中止」タブ。コマンドなら <code>trace cr close C2611_001</code> / <code>--carry-over "次の開発"</code> / <code>trace cr cancel C2611_001 --reason …</code> / <code>trace cr reopen C2611_001 --reason …</code></td></tr>
<tr><td>未了の一覧</td><td><code>trace backlog</code></td></tr>
<tr><td>保守資料（HTML・Markdown）</td><td><code>trace report --out D:\\work\\report</code></td></tr>
<tr><td>台帳の点検</td><td>画面の「台帳の概要」、または <code>trace check</code> / <code>trace sweep</code></td></tr>
</tbody></table>
<p class="muted">コマンドは、スタートメニュー登録（<code>setup.cmd</code>）のあとに新しく開いたターミナルで使えます。詳しくは同梱の <code>TRIAL-GUIDE.md</code>。</p>

<h2 id="trouble">困ったとき</h2>
<table>
<thead><tr><th>症状</th><th>対処</th></tr></thead>
<tbody>
<tr><td>窓が開かない・「WebView2 Runtime が見つからない」</td><td>Windows 11 には標準で入っています。無い PC では Microsoft の WebView2 Evergreen Runtime を入れてください。コマンド（<code>trace</code>）だけなら不要です</td></tr>
<tr><td>「台帳を作る」が押せない</td><td>ソースのフォルダとプロジェクト名の両方が要ります</td></tr>
<tr><td>「ソースの中には置けません」</td><td>台帳の場所は既定の置き場所です。ソースのフォルダの中を指していないか確認してください</td></tr>
<tr><td>コピーできない</td><td>他のプログラムがクリップボードを使っています。<b>ファイルに保存…</b>を使ってください</td></tr>
<tr><td>検査で「root が台帳にありません」</td><td>取り込みファイルの <code>root:</code> が、台帳のソースの名前（ふつう <code>app</code>）と違います。作成の指示を作り直して Claude に直させてください</td></tr>
<tr><td>「ファイルを読めません」</td><td>Excel などで開いたままになっていないか確認してください</td></tr>
<tr><td>上記以外</td><td><code>trace diag</code>、<code>trace check</code>。連絡するときは <code>trace diag --bundle diag.zip</code> を添えます（中身は含みません）</td></tr>
</tbody></table>
"""

CSS = """
:root{--bg:#f6f8fb;--panel:#fff;--text:#1b2433;--muted:#5d6b82;--line:#cfd8e6;--accent:#0b7f95;--warn:#a96b00;--code:#eef1f7}
@media (prefers-color-scheme:dark){:root{--bg:#12151c;--panel:#1a1f2a;--text:#dfe3ee;--muted:#9aa6bc;--line:#394156;--accent:#4cc3d9;--warn:#e8b04b;--code:#222938}}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:15px/1.75 'Yu Gothic UI','Meiryo',sans-serif}
.wrap{max-width:1020px;margin:0 auto;padding:24px 20px 60px}
h1{font-size:26px;margin:.2em 0}h2{font-size:21px;margin:2.2em 0 .5em;padding-bottom:6px;border-bottom:3px solid var(--accent)}
.muted{color:var(--muted);font-size:13px}code{background:var(--code);padding:1px 6px;border-radius:4px;font-family:Consolas,'Cascadia Mono',monospace;font-size:.92em}
nav.toc{background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:10px 18px;margin:16px 0}nav.toc ul{margin:6px 0;padding-left:4px;list-style:none}nav.toc a{color:var(--accent);text-decoration:none}
figure{margin:18px 0;background:var(--panel);border:1px solid var(--line);border-radius:10px;padding:12px}
figure img{width:100%;height:auto;border:1px solid var(--line);border-radius:6px;display:block}
figcaption{margin-top:8px;font-weight:700}
.fig-items{margin:6px 0 2px;padding-left:22px;font-weight:400}.fig-items li{margin:3px 0}
.note{border-left:4px solid var(--warn);background:var(--panel);padding:8px 14px;border-radius:0 8px 8px 0;margin:12px 0}
.flow{display:flex;flex-wrap:wrap;gap:6px;margin:12px 0;padding:0;list-style:none}.flow li{background:var(--panel);border:1px solid var(--line);border-radius:999px;padding:3px 14px;font-size:13px}
.flow li b{color:var(--accent)}
table{border-collapse:collapse;width:100%;margin:10px 0;font-size:14px;background:var(--panel)}th,td{border:1px solid var(--line);padding:6px 10px;text-align:left;vertical-align:top}th{background:var(--code)}
footer{margin-top:40px;font-size:12px;color:var(--muted);border-top:1px solid var(--line);padding-top:10px}
@media print{body{background:#fff;color:#000}figure{break-inside:avoid}.wrap{max-width:none}nav.toc{display:none}}
"""


def data_uri(p: pathlib.Path) -> str:
    return "data:image/png;base64," + base64.b64encode(p.read_bytes()).decode("ascii")


def build(shots: pathlib.Path) -> str:
    missing = [f["img"] for s in STEPS for f in s["figs"] if not (shots / f"{f['img']}.png").exists()]
    if missing:
        sys.exit("画像がありません（先に TraceLoop.exe shots を実行してください）: " + ", ".join(missing))
    v = version()
    out: list[str] = []
    w = out.append
    w(f'<!doctype html><html lang="ja"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">'
      f'<title>TraceLoop 操作手順書</title><style>{CSS}</style></head><body><div class="wrap">')
    w(f'<h1>TraceLoop（SprintEye）アルファ版 操作手順書</h1><p class="muted">版 {html.escape(v)}・作成 {date.today():%Y-%m-%d}・画面の画像は実際の画面から自動で作っています</p>')
    w('<p>C# のプロジェクトの台帳を作り、別のアカウントの Claude が解析した結果を取り込んで、進捗と未決・決定を管理するための手順書です。'
      '<b>TraceLoop は AI を呼ばず、外へ何も送りません。</b>コードの解析は、あなたが別のアカウントの Claude（会社契約）に指示を貼って行わせ、できたファイルを持ち込みます。</p>')
    w('<ul class="flow"><li><b>1</b> プロジェクトを作る</li><li><b>2</b> 別の Claude に渡す指示</li><li><b>3</b> ファイルを検査</li><li><b>4</b> 取り込む</li><li><b>5</b> 確かめる</li><li><b>6</b> 変更要求を進める</li></ul>')
    w('<nav class="toc"><b>目次</b><ul>' + "".join(f'<li><a href="#{s["id"]}">{html.escape(s["title"])}</a></li>' for s in STEPS)
      + '<li><a href="#after">取り込んだあとの進め方</a></li><li><a href="#trouble">困ったとき</a></li></ul></nav>')
    w('<h2 id="prep">はじめる前に</h2><ul><li>配布の zip を好きなフォルダに解凍します（管理者権限・インストーラーは不要）。<code>setup.cmd</code> を 1 回実行すると、スタートメニューに「TraceLoop」ができます</li>'
      '<li>手作業で整理した開発タスク・影響個所の資料（形式は問いません）を用意します</li>'
      '<li>フォルダ選択・ファイル選択は Windows 標準のダイアログです（この手順書には画像を載せていません）。パスを手入力する必要はありません</li></ul>')
    for s in STEPS:
        w(f'<h2 id="{s["id"]}">{html.escape(s["title"])}</h2><p>{s["intro"]}</p>')
        for f in s["figs"]:
            items = "".join(f"<li>{i}</li>" for i in f["items"])
            w(f'<figure><img alt="{html.escape(re.sub("<[^>]+>", "", f["cap"]))}" src="{data_uri(shots / (f["img"] + ".png"))}">'
              f'<figcaption>{f["cap"]}<ol class="fig-items">{items}</ol></figcaption></figure>')
        if s.get("body"):
            w(s["body"])
        if s.get("note"):
            w(f'<div class="note">{s["note"]}</div>')
    w(AFTER)
    w(f'<footer>TraceLoop {html.escape(v)}。この手順書は <code>scripts/build-manual.py</code> が、<code>TraceLoop.exe shots</code> で撮った画面から作っています（版が変わったら作り直します）。'
      '画像のパス（C:\\TraceLoopDemo）は例です。</footer></div></body></html>')
    return "".join(out)


def main() -> None:
    ap = argparse.ArgumentParser()
    ap.add_argument("--shots", default=str(ROOT / "dist" / "shots"))
    ap.add_argument("--out", default=str(ROOT / "dist" / "TraceLoop-manual.html"))
    a = ap.parse_args()
    out = pathlib.Path(a.out)
    out.parent.mkdir(parents=True, exist_ok=True)
    text = build(pathlib.Path(a.shots))
    out.write_text(text, encoding="utf-8", newline="\n")
    print(f"{out} ({len(text) / 1024 / 1024:.1f} MB)")


if __name__ == "__main__":
    main()
