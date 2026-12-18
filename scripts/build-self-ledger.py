#!/usr/bin/env python3
"""SprintEye（TraceLoop）自身の実開発の残件を、台帳にする（自分のツールで自分の開発を追う）。

製品の CLI（`trace`）だけで作る: ledger.yml を書く → `scan --reverse` で src を解析 → `features accept` で機能を確定 →
`cr new` / `item add` / `item status` で変更要求と開発アイテム（実装済みと残件）→ Q&A 表（仕様書の未決事項）を `qa import` → `qa link` / `qa wait`。
使い方: python scripts/build-self-ledger.py <台帳のフォルダ>   （既にあれば作り直す。台帳は実データなのでコミットしない）
作ったあと: TraceLoop.exe open --ledger <台帳のフォルダ>
"""
import csv
import io
import pathlib
import re
import shutil
import subprocess
import sys

ROOT = pathlib.Path(__file__).resolve().parent.parent
CLI = next((ROOT / "src" / "TraceLoop.Cli").glob("bin/Release/*/trace.dll"), None)
if len(sys.argv) < 2:
    sys.exit(__doc__)
LEDGER = pathlib.Path(sys.argv[1]).resolve()
sys.stdout.reconfigure(encoding="utf-8")


def trace(*args, check=True):
    if CLI is None:
        raise SystemExit("先に dotnet build -c Release src/TraceLoop.Cli")
    r = subprocess.run(["dotnet", str(CLI), *args, "--ledger", str(LEDGER)] if args[0] not in ("--help",) else ["dotnet", str(CLI), *args],
                       capture_output=True, text=True, encoding="utf-8", errors="replace", env={**__import__("os").environ, "TRACELOOP_LOG": "off", "TRACELOOP_USER": "sample-user"})
    if check and r.returncode != 0:
        raise SystemExit(f"失敗: trace {' '.join(args[:3])}\n{r.stdout}\n{r.stderr}")
    return r.stdout


def first(pattern, text):
    m = re.search(pattern, text)
    if not m:
        raise SystemExit(f"出力から {pattern} を読めません:\n{text}")
    return m.group(1)


# ---- 1. 台帳を作る ----
if LEDGER.exists():
    shutil.rmtree(LEDGER)
LEDGER.mkdir(parents=True)
(LEDGER / "ledger.yml").write_text('schema: 1\nsystem: "SprintEye（TraceLoop）の実開発"\nmode: "単独"\nroots:\n  - name: "app"\n    scm: "git"\n    lang: ["csharp"]\n    exclude: ["**/bin/**", "**/obj/**", "**/node_modules/**", "**/dist/**"]\n', encoding="utf-8")
src = (ROOT / "src").as_posix()
(LEDGER / "local.yml").write_text(f'user:\n  name: "sample-user"\nroots:\n  app: "{src}"\n', encoding="utf-8")
print("解析:", trace("scan", "--reverse").strip().splitlines()[-1])

# ---- 2. 機能（自分のコードの型を、まとまりごとに確定する）----
FEATURES = [
    ("台帳の読み書きと検査", "YAML の読み書き・型付きの記録・検査（spec 03 §3.6）", ["YamlCodec", "YReader", "YBuilder", "LedgerCodec", "LedgerStore", "LedgerValidator", "LedgerLocator", "Ids", "Jp"]),
    ("台帳の書き込み（ジャーナル・採番・ロック）", "1 操作 = 1 トランザクション（spec 03 §3.6.13）", ["LedgerFileStore", "LedgerSession", "OpPlan", "IdAllocator", "LedgerOps", "ItemOps", "SharedIo"]),
    ("索引（SQLite）", "YAML の索引・解析結果・洗い出しの候補の控え（spec 03 §3.6.15）", ["LedgerIndex", "IndexExtractor", "RootScanner"]),
    ("ログと診断", "JSONL ログ・型で中身を書けない作り・diag（spec 08）", ["TraceLog", "LogWriter", "LogEvent", "DiagCommand", "LogLine"]),
    ("ソースの解析（C#）", "Roslyn による記号・呼び出し・データ・入口・分岐の抽出（spec 02 §2.5）", ["CSharpAnalyzer", "InputBuilder", "SourceScope", "AnalysisResult"]),
    ("洗い出しと振り分け", "起点から候補を順位づけ、対象・対象外・要調査に振り分けて附番（spec 04 §4.3）", ["ImpactEngine", "GitCochange", "StartAdvisor", "ImpactOps", "ImpactCommand", "ScreenCommand"]),
    ("機能候補の確定", "型ごとの候補を人が名前を付けて機能 F にする（spec 04 §4.2）", ["FeatureCandidates", "FeatureOps", "FeaturesCommand"]),
    ("協議（Q&A）の取り込みと未決", "Excel/CSV の Q&A 表から協議事項と案を作り、決める（spec 04 §4.4）", ["QaTableReader", "QaProfile", "QaImporter", "QaOps", "QaCommand"]),
    ("画面の契約とシステムマップの導出", "画面と Core をつなぐ JSON の契約・地図 1 枚分の導出（spec 05 §5.7・§5.5）", ["Bridge", "AppHandlers", "MapBuilder", "TsGen", "Contract"]),
    ("画面の窓（WPF + WebView2）", "窓・外向きの通信の遮断・見本の台帳・自己検査", ["HostWindow", "Hardening", "DemoLedger"]),
    ("CLI の入口とシナリオ検査", "trace の入口・終了コード・シナリオ（.scn）による headless 検証（spec 05 §5.3・08 §8.2）", ["TraceApp", "Commands", "CmdCtx", "ScenarioRunner", "ItemCommand"]),
]
listing = trace("features", "propose", "--all")
numbers = {}
for line in listing.splitlines():
    m = re.match(r"\s*(\d+)\. \[[^\]]+\] (.+?)  関数 \d+", line)
    if m:
        numbers.setdefault(re.sub(r"（.+）$", "", m.group(2)).strip(), []).append(m.group(1))
feat_id = {}
for name, summary, types in FEATURES:
    nums = [n for t in types for n in numbers.get(t, [])]
    if not nums:
        print("候補なし:", name)
        continue
    out = trace("features", "accept", "--cand", ",".join(nums), "--name", name, "--summary", summary)
    feat_id[name] = first(r"(F\d{4}_\d{3})", out)
    print(f"機能 {feat_id[name]} {name}（候補 {len(nums)}）")


def F(name):
    return feat_id.get(name)


# ---- 3. 変更要求と開発アイテム（実装済みの記録と、残件）----
def cr(title, background, status="対応中", feature=None):
    args = ["cr", "new", title, "--background", background]
    if feature:
        args += ["--from", feature]
    cid = first(r"(C\d{4}_\d{3})", trace(*args))
    if status != "起票":
        trace("cr", "status", cid, status, "--reason", "実開発の残件として登録")
    return cid


def item(c, summary, feat, status=None, kind=None):
    args = ["item", "add", c, summary]
    if feat and F(feat):
        args += ["--feature", F(feat)]
    if status:
        args += ["--status", status]
    if kind:
        args += ["--kind", kind]
    return first(r"(C\d{4}_\d{3}-\d{2})", trace(*args))


crs = {}
items = {}

crs["done"] = cr("MVP 順 1〜5 の実装（済み）", "台帳・索引・洗い出し・機能候補・Q&A 取り込み・最初の画面・システムマップ v0。docs/Version.md の 0.41A〜0.52A。", feature=F("台帳の読み書きと検査"))
for key, summary, feat in [
    ("ledger", "台帳の読み取り・検査・書き込み（ジャーナル・採番・ロック）", "台帳の書き込み（ジャーナル・採番・ロック）"),
    ("index", "SQLite の索引（YAML・解析結果・候補）と trace scan", "索引（SQLite）"),
    ("log", "JSONL ログと診断（型で中身を書けない作り）", "ログと診断"),
    ("analyzer", "C# の解析部品と trace scan --reverse", "ソースの解析（C#）"),
    ("impact", "洗い出し・振り分け・附番（trace impact / screen）", "洗い出しと振り分け"),
    ("features", "機能候補の確定（trace features）", "機能候補の確定"),
    ("qa", "Q&A 表の取り込みと未決一覧（trace qa）", "協議（Q&A）の取り込みと未決"),
    ("bridge", "画面の契約・窓・最初の画面・システムマップ v0", "画面の契約とシステムマップの導出"),
]:
    items["done_" + key] = item(crs["done"], summary, feat, "実装済み")

crs["tests"] = cr("検査事項の生成と確認の状態（spec 04 §4.2 手順 6）", "地図の外周リングの「検査事項・テスト結果・人の確認」の元になる機能。要確認（コードが変わった）の計算もここ。", feature=F("機能候補の確定"))
items["t_role"] = item(crs["tests"], "解析部品が関数の role（テスト）を返す（U-02-4）", "ソースの解析（C#）")
items["t_gen"] = item(crs["tests"], "分岐の一覧から検査事項 T の候補を出す（関数単位・13 分岐以上は展開 [仮案-38]）", "機能候補の確定")
items["t_match"] = item(crs["tests"], "既存テストとの対応づけ（名前の一致を推定で）", "機能候補の確定")
items["t_result"] = item(crs["tests"], "自動のテスト結果（TRX・JUnit）の取り込みと置き場所（U-03-5）", "索引（SQLite）")
items["t_human"] = item(crs["tests"], "人の確認（verified）を記録する操作", "台帳の書き込み（ジャーナル・採番・ロック）")
items["t_review"] = item(crs["tests"], "「要確認」（コードが変わった・見失い・協議の再確認待ち）の計算 [仮案-24・29]", "台帳の読み書きと検査")
items["t_ref"] = item(crs["tests"], "コメント・コミットメッセージ・テストの属性に書かれた ID の収集（FN-02）", "台帳の読み書きと検査")
items["t_auto"] = item(crs["tests"], "コミット・テスト結果でアイテムの状態を進める（FN-07。同じ ID のコミットで anchor の基準も更新）", "台帳の書き込み（ジャーナル・採番・ロック）")
items["t_anchor"] = item(crs["tests"], "anchor の追跡（シグネチャ変更・改名・移動の後継を探して付け替えを提案。R-05）", "台帳の読み書きと検査")

crs["map"] = cr("システムマップの続き（spec 05 §5.5）", "v0 は泡・データ・衛星・協議・絞り込み・右パネル。残りは軸・レーン・操作・履歴・検索・規模。", feature=F("画面の契約とシステムマップの導出"))
items["m_axes"] = item(crs["map"], "機能軸・格子の配置と軸の選択、レーン見出し（U-05-7）", "画面の契約とシステムマップの導出")
items["m_ops"] = item(crs["map"], "地図の上で状態を進める・案を決める操作（右パネルから）", "画面の契約とシステムマップの導出")
items["m_hist"] = item(crs["map"], "関連履歴パネルと Ctrl K の検索", "画面の契約とシステムマップの導出")
items["m_gauge"] = item(crs["map"], "全体指標のゲージと検査事項の菱形（検査事項 T ができてから）", "画面の契約とシステムマップの導出")
items["m_zoom"] = item(crs["map"], "ズーム階層・近傍展開（泡が 50〜100 になったときの読みやすさ。U-05-4）", "画面の契約とシステムマップの導出")
items["m_pos"] = item(crs["map"], "泡の位置を台帳に保存するか（U-05-6）", "画面の契約とシステムマップの導出")

crs["screens"] = cr("振り分け・変更要求の画面（spec 05 §5.6）", "trace impact / screen / cr の画面版。MVP の 5 画面のうち未着手の 2 つ。", feature=F("洗い出しと振り分け"))
items["s_screen"] = item(crs["screens"], "洗い出しの振り分け画面（候補・理由・対象/対象外/要調査・キーボード・一括・取り消し）", "洗い出しと振り分け")
items["s_cr"] = item(crs["screens"], "変更要求の画面（状態・完了判定・開発アイテム・強制して閉じる）", "洗い出しと振り分け")
items["s_close"] = item(crs["screens"], "完了判定と trace cr close（完了・中止の操作）", "台帳の書き込み（ジャーナル・採番・ロック）")
items["s_start"] = item(crs["screens"], "起点の指定の画面（--suggest の提案から選ぶ。3〜8 件の目安と警告）", "洗い出しと振り分け")

items["s_cand"] = item(crs["screens"], "機能候補の確定画面の残り: 関数を外す（scope.exclude）・到達範囲の規則の調整・廃止/統合/分割・文書との照合", "機能候補の確定")
items["s_qaui"] = item(crs["screens"], "未決一覧の画面からの Q&A 取り込み（列の対応・案の書き方・状態のプレビュー）と紐づけ候補の確定", "協議（Q&A）の取り込みと未決")
items["s_file"] = item(crs["screens"], "trace impact の --file 起点の記録と、--fn の起点 3 件までの制限の解消", "洗い出しと振り分け")
items["s_stale"] = item(crs["screens"], "「洗い出しが古い」の表示（実行の source.tree が現在のソースと違うとき）", "洗い出しと振り分け")
items["s_rules"] = item(crs["screens"], "順位づけの重み・予算・距離を設定で変える口（rules.params が変わる）", "洗い出しと振り分け")

crs["qa"] = cr("Q&A 取り込みの拡張（spec 04 §4.4）", "Excel/CSV の取り込みは済み。メモ・議事録・案の再取り込み・紐づけ候補・書き戻し。", feature=F("協議（Q&A）の取り込みと未決"))
items["q_memo"] = item(crs["qa"], "テキスト・Markdown のメモ（行頭の印 Q: A: 決定: 保留: 宿題:）の取り込み", "協議（Q&A）の取り込みと未決")
items["q_alt"] = item(crs["qa"], "再取り込みでの案の追加・変更", "協議（Q&A）の取り込みと未決")
items["q_cand"] = item(crs["qa"], "紐づけの候補（機能名・キーワード）を出して人が確定する", "協議（Q&A）の取り込みと未決")
items["q_long"] = item(crs["qa"], "一定日数を超えた未決を trace check の指摘にする（U-04-4）", "台帳の読み書きと検査")
items["q_back"] = item(crs["qa"], "元の表の「状態」「関連 ID」列への書き戻し（FN-22。設定で ON のときだけ）", "協議（Q&A）の取り込みと未決")
items["q_word"] = item(crs["qa"], "議事録（Word）の段落の印と ID の読み取り（拡張 1）", "協議（Q&A）の取り込みと未決")
items["q_handle"] = item(crs["qa"], "案の無い協議の扱い（回答・追加回答なしで進める・保留・取り下げ・案の追加）の画面と CLI [仮案-45]（0.57A）", "協議（Q&A）の取り込みと未決", "実装済み")
items["q_reopen"] = item(crs["qa"], "取り下げ・保留した協議を未回答に戻す（再開）操作", "協議（Q&A）の取り込みと未決", "実装済み")

crs["out"] = cr("出力と影響範囲（MVP 順 6）", "対応表・検査事項表・関係図の HTML/Excel と、変更範囲から関わる機能・やり直す検査を出す。", status="洗い出し中", feature=F("索引（SQLite）"))
items["o_tables"] = item(crs["out"], "対応表・検査事項表の Excel/HTML 出力", "索引（SQLite）")
items["o_graph"] = item(crs["out"], "関係図（機能 × 機能・機能 × データ）の HTML/Mermaid 出力", "索引（SQLite）")
items["o_check"] = item(crs["out"], "trace check の仕上げ（検査の追加・指摘の見せ方）", "台帳の読み書きと検査")
items["o_nogit"] = item(crs["out"], "構成管理なし（フォルダの前後比較）での変更範囲（FN-12）", "洗い出しと振り分け")
items["o_xddp"] = item(crs["out"], "XDDP 形式の出力（変更要求仕様書・トレーサビリティマトリクスの Excel。FN-21。拡張 1）", "索引（SQLite）")
items["o_impact"] = item(crs["out"], "影響範囲（FN-08）: コミット範囲から関わる機能とやり直す検査事項", "洗い出しと振り分け")

crs["ship"] = cr("実データでの検証と配布", "実案件での使い心地の確認（利用者の準備待ち）、配布の形、社内承認、台帳の初期化。", feature=F("CLI の入口とシナリオ検査"))
items["r_real"] = item(crs["ship"], "実案件で scan --reverse → impact --suggest → screen を試し、取りこぼしとノイズの感触を聞く", "洗い出しと振り分け", kind="影響確認")
items["r_init"] = item(crs["ship"], "台帳の初期化コマンド（trace init。今は ledger.yml を手で書く）", "CLI の入口とシナリオ検査")
items["r_pub"] = item(crs["ship"], "配布の形（publish / setup スクリプト・自己完結の配布）", "画面の窓（WPF + WebView2）")
items["r_ok"] = item(crs["ship"], "社内承認の確認（AI 補助・配布。U-06-1）", "CLI の入口とシナリオ検査", kind="文書更新")
items["r_line"] = item(crs["ship"], "合格ライン（U-07-3）を第 2 題材の結果（関数 57.3%・ファイル 85.5%）を受けて見直すか、題材を足して決める", "洗い出しと振り分け", kind="影響確認")
items["r_net"] = item(crs["ship"], "ネットワークドライブ上の台帳・書き込み中の電源断の確認（未試験）", "台帳の書き込み（ジャーナル・採番・ロック）", kind="影響確認")
items["r_actions"] = item(crs["ship"], "GitHub Actions の Node 20 非推奨対応と、actions の版の固定", "画面の窓（WPF + WebView2）")
items["r_doc"] = item(crs["ship"], "利用者向けの文書（使い方の手引き・HTML マニュアルの生成・配布物の README）", "CLI の入口とシナリオ検査", kind="文書更新")
items["r_dup"] = item(crs["ship"], "試作（window-spike・bridge-core）と製品の二重化の解消（契約クライアントの適合テストを製品へ）", "画面の契約とシステムマップの導出")
items["r_ts"] = item(crs["ship"], "画面側（TypeScript）も解析してマップに出す（今の解析は C# のみ）", "ソースの解析（C#）")
items["r_uierr"] = item(crs["ship"], "画面のエラーのログ（ui.error。window.onerror・unhandledrejection を契約で送る）", "画面の窓（WPF + WebView2）")
items["r_fuse"] = item(crs["ship"], "FocusCoach の機能との融合・連携（複雑になりすぎるため考慮しない。FocusCoach は検証題材と架空サンプルの材料に限る）", "CLI の入口とシナリオ検査")
trace("item", "status", items["r_fuse"], "対象外", "--reason", "複雑になりすぎるため考慮しない（2026-11-08 利用者決定）")
items["r_draft"] = item(crs["ship"], "仮案（[仮案-20・37・40・43・44] ほか）を実データで確かめて確定する", "CLI の入口とシナリオ検査", kind="影響確認")
items["r_ci"] = item(crs["ship"], "Windows の CI の自己検査が時々落ちる件の対処", "画面の窓（WPF + WebView2）")

crs["lang"] = cr("解析部品の拡張", "C# の解析の入力の再現の残り（R-02）と、他の言語。", status="起票", feature=F("ソースの解析（C#）"))
items["l_input"] = item(crs["lang"], "入力の再現の残り（中央管理のパッケージ・Compile の Include/Remove・複数 TFM・旧形式 csproj）", "ソースの解析（C#）")
items["l_multi"] = item(crs["lang"], "他の言語の解析（Java・Rust・Python。方式は U-07-2）", "ソースの解析（C#）")

crs["ai"] = cr("AI 補助（拡張 1）（spec 06）", "社内承認ののちに着手。変更案・名前の提案・起点の提案など。", status="起票", feature=F("機能候補の確定"))
items["a_name"] = item(crs["ai"], "機能候補の説明・名前・検査観点の AI 提案（FN-20。設定で ON のときだけ）", "機能候補の確定")
items["a_cli"] = item(crs["ai"], "claude -p を切り離して呼ぶ小さな試作（U-06-2）", "機能候補の確定", kind="追加テスト")
items["a_schema"] = item(crs["ai"], "変更案の JSON スキーマ（台帳への差分の表現。U-06-3）", "台帳の読み書きと検査")

crs["share"] = cr("共有モード（複数人で台帳を共有）", "仮 ID の差し替え・同じファイルへの別々の追記のマージ・共有する場所。設計は spec 03 §3.1・§3.6.9 にあるが、実装は未着手。", status="起票", feature=F("台帳の書き込み（ジャーナル・採番・ロック）"))
items["sh_tmp"] = item(crs["share"], "仮 ID（F2611_t3a9）から正式 ID への差し替え（公開の操作）と、seq の temp_ids", "台帳の書き込み（ジャーナル・採番・ロック）")
items["sh_merge"] = item(crs["share"], "履歴の「共有反映」と、同じファイルへの別々の追記を at 順に残すマージ", "台帳の読み書きと検査")
items["sh_where"] = item(crs["share"], "共有する場所・構成管理への登録（外部送信は既定 OFF）", "台帳の書き込み（ジャーナル・採番・ロック）")

crs["ext2"] = cr("拡張 2（SVN・CI・PR・MCP）", "MVP の後。外部に出すものは設定で ON のときだけ（spec 02 §2.3）。", status="起票", feature=F("洗い出しと振り分け"))
items["e_svn"] = item(crs["ext2"], "SVN 対応（リビジョン範囲の影響範囲・svn log からの状態更新。FN-30）", "洗い出しと振り分け")
items["e_ci"] = item(crs["ext2"], "CI での検査・PR への書き込み・AI 向けの出力（MCP）（FN-32）", "CLI の入口とシナリオ検査")

crs["sweep"] = cr("台帳の点検と、解決済みの情報からの波及の支援（spec 04 §4.6）", "台帳全体の再スキャン・整合性チェック（trace sweep）と、決定・回答のたびの波及先の確認。段階 A は 0.59A で済。設計は docs/review/ledger-sweep-2026-11-08.md。", feature=F("台帳の読み書きと検査"))
items["w_a"] = item(crs["sweep"], "段階 A: 点検の指摘 14 種と trace sweep、概要の「点検」（0.59A）", "台帳の読み書きと検査", "実装済み")
items["w_b"] = item(crs["sweep"], "段階 B: 協議の related[]（関連・付随解決・重複・派生・関係なし）と、決定のたびの波及先の確認（同じ機能・データでつながる機能の未決とアイテム）", "協議（Q&A）の取り込みと未決", "実装済み")
items["w_c"] = item(crs["sweep"], "段階 C: 決定したのに反映アイテムが無いときの追加の提案と、決定のやり直し・取り下げで decided_by のアイテムを要確認にする", "台帳の読み書きと検査", "実装済み")
items["w_d"] = item(crs["sweep"], "段階 D: 意味の近さによる付随解決・案・新しい事項の候補と下書き（AI 補助。ON のときだけ。設計のみ）", "協議（Q&A）の取り込みと未決", kind="文書更新")

crs["trial"] = cr("業務試行（アルファ）の準備（C# のみ・別アカウントの Claude で解析）", "業務の PC での試行に向けた取り込み経路・終了とバックログ・保守資料・配布。spec 04 §4.7・§4.8、手順書 docs/trial/TRIAL-GUIDE.md。実台帳には新しい trace import で入れた（0.63A）。", feature=F("CLI の入口とシナリオ検査"))
items["t_imp"] = item(crs["trial"], "取り込みファイル traceloop-import/1 と trace import / init / prompt（0.62A）", "CLI の入口とシナリオ検査", "実装済み")
items["t_close"] = item(crs["trial"], "変更要求の完了・持ち越し・中止、確認済み、バックログ、保守資料（0.63A）", "台帳の読み書きと検査", "実装済み")
items["t_dist"] = item(crs["trial"], "配布（publish.ps1・setup・試行の手順書）（0.63A）", "画面の窓（WPF + WebView2）", "実装済み")
items["t_wizard"] = item(crs["trial"], "ワークフロー「はじめる」（台帳の作成 → 指示 → 検査 → 取り込み → 確認を画面で。ダイアログ・クリップボード。0.64A）", "画面の窓（WPF + WebView2）", "実装済み")
items["t_notice"] = item(crs["trial"], "配布物の THIRD-PARTY-NOTICES（elkjs は EPL-2.0、WebView2 の配布条件）を作って同梱する", "画面の窓（WPF + WebView2）", kind="文書更新")
items["t_onsite"] = item(crs["trial"], "実機（業務 PC）での動作確認と、会社の規則・社内承認（U-06-1）の確認", "CLI の入口とシナリオ検査", kind="影響確認")
items["t_bind"] = item(crs["trial"], "取り込み後の symbol・hash の結び付け（trace scan --reverse のあと、locator と解析の記号を突き合わせて anchor を確定する）", "ソースの解析（C#）")
items["t_ui"] = item(crs["trial"], "画面からの取り込み・完了・持ち越し・保守資料の出力（今はコマンドだけ）", "画面の窓（WPF + WebView2）")
items["t_states"] = item(crs["trial"], "完了・確認済みの状態の取り込み、既存記録の更新の取り込み（試行の結果を見て）", "CLI の入口とシナリオ検査")

# ---- 4. 協議（仕様書の未決事項）を Q&A 表にして取り込む ----
# 質問 No ごとに、関連する機能・止めているアイテム・変更要求を決めておく
QS = [
    # (key, 日付, 質問, 回答者, 回答, 状態, 機能名, [案], 変更要求, 止めるアイテム)
    ("U-03-5", "2026-11-05", "自動のテスト結果の置き場所は、SQLite・YAML・別の追記ファイルのどれか", "", "", "案提示・決定待ち", "索引（SQLite）",
     [("SQLite に置く", "作り直せる控えと同じ場所で扱いやすい", "結果ファイルが消えると失う（根拠が薄れる）"), ("YAML に残す", "失わない・差分で追える", "件数が多いとノイズになる"), ("別の追記ファイル", "台帳と分けて失わない", "置き場所が増える")], "tests", "t_result"),
    ("U-05-6", "2026-11-06", "システムマップの泡の位置を台帳に保存するか", "", "", "案提示・決定待ち", "画面の契約とシステムマップの導出",
     [("保存しない（表示のたびに計算）", "台帳が汚れない・共有しやすい", "再解析のたびに動く"), ("保存する", "位置が安定する", "共有時に差分のノイズ")], "map", "m_pos"),
    ("U-05-4", "2026-11-06", "泡が 50〜100 になったときの読みやすさ。ズーム階層か近傍展開か", "", "", "案提示・決定待ち", "画面の契約とシステムマップの導出",
     [("ズーム階層（機能グループ → 機能）", "全体から掘れる", "グループの切り方が要る"), ("選んだ泡の近傍だけ展開", "実装が小さい", "全体の把握が弱い")], "map", "m_zoom"),
    ("U-02-2", "2026-11-04", "配布範囲（自分だけ／社内配布）と対象 OS（Windows のみ／他も）", "", "", "案提示・決定待ち", "画面の窓（WPF + WebView2）",
     [("自分だけ・Windows のみ", "最小。WebView2 前提のまま", "他の人に使ってもらえない"), ("社内配布・Windows のみ", "使う人が増える", "配布・更新・サポートが要る"), ("他の OS も", "広く使える", "WebView2 を捨てる設計変更")], "ship", "r_pub"),
    ("U-04-4", "2026-11-05", "一定日数を超えた未決の既定の日数は何日か", "", "", "案提示・決定待ち", "協議（Q&A）の取り込みと未決",
     [("14 日", "早く気づく", "うるさいかもしれない"), ("30 日", "ゆるい", "遅れる")], "qa", "q_long"),
    ("U-07-2", "2026-11-04", "多言語の解析方式は、言語サーバー（LSP）か tree-sitter か", "", "", "案提示・決定待ち", "ソースの解析（C#）",
     [("言語サーバー（LSP）", "意味解決が正確", "言語ごとに重い"), ("tree-sitter", "軽い・構文だけで広く使える", "型の解決ができない")], "lang", "l_multi"),
    ("U-02-4", "2026-11-07", "解析結果にテスト関数の role を持たせるか（xUnit の属性・*Tests.cs・テスト SDK の参照）", "", "", "未回答", "ソースの解析（C#）", [], "tests", "t_role"),
    ("U-03-7", "2026-11-06", "人が「候補を見送った」記録（機能候補の却下など）の置き場所。逆解析の候補はどうするか", "", "", "未回答", "機能候補の確定", [], "tests", None),
    ("U-06-1", "2026-11-03", "社内承認で確かめる事項: 適用される規約・送ってよい範囲・送信記録の要件・自分のサブスクリプションの CLI の利用", "", "", "未回答", "機能候補の確定", [], "ai", "r_ok"),
    ("R-01", "2026-11-08", "実案件で試すのはいつ・どの案件か（利用者に確認。顧客のコードは台帳の外で扱う）", "", "", "未回答", "洗い出しと振り分け", [], "ship", "r_real"),
    ("U-05-7", "2026-11-06", "「主に触るデータ」「機能の層」の算出規則（同じ強さで複数のデータを触る機能・推定の呼び出しを層に含めるか）", "", "", "未回答", "画面の契約とシステムマップの導出", [], "map", "m_axes"),
    ("U-07-3", "2026-11-08", "合格ラインを、第 2 題材（SprintEye 自身: 関数 57.3%・ファイル 85.5%）を受けて見直すか。題材を足して決めるか", "", "", "案提示・決定待ち", "洗い出しと振り分け",
     [("据え置き（60%/85%）で第 3 題材を足して確かめる", "線を動かさず根拠を増やせる", "決まるまで時間がかかる"), ("関数の線を 55% に下げる", "今の結果で合格になる", "線を結果に合わせた形になる"), ("起点を人が選ぶ場合と自動の場合で別の線", "実際の使い方に合う", "線が 2 つになり説明が増える")], "ship", "r_line"),
    ("U-05-8", "2026-11-06", "未完了事項・関係する変更要求・関連履歴の範囲（保留の協議を含めるか・関係の判定が広すぎないか・コミットとテスト結果を履歴に載せるか）", "", "", "未回答", "画面の契約とシステムマップの導出", [], "map", "m_hist"),
    ("U-05-5", "2026-11-06", "システムマップの表現の見直し: 泡の大きさの意味（関数の数／変更頻度・重要度）・色の数・衛星の押しやすさ・公転の既定", "", "", "未回答", "画面の契約とシステムマップの導出", [], "map", None),
    ("U-04-2", "2026-11-05", "洗い出しで表示する深さ（距離）の既定値と、候補の件数上限（予算 20%・60 件で足りるか）", "", "", "未回答", "洗い出しと振り分け", [], "screens", "s_rules"),
    ("U-08-4", "2026-11-05", "ログの FileName を顧客のフォルダ構成まで含めて出してよいか（既定はファイル名のみ）", "", "", "未回答", "ログと診断", [], "ship", None),
    ("U-05-3", "2026-11-06", "画面の言語（日本語のみ／英語切り替え）", "", "", "未回答", "画面の窓（WPF + WebView2）", [], "ship", None),
    ("U-03-2", "2026-11-04", "ID 細則の確定（登録年月・子 ID の形・999 超で 4 桁・仮 ID）", "", "", "未回答", "台帳の書き込み（ジャーナル・採番・ロック）", [], "share", "sh_tmp"),
    ("U-03-6", "2026-11-05", "データ（共有変数・DB の表・設定キー）に ID を振るか。今は kind + name で指す", "", "", "未回答", "画面の契約とシステムマップの導出", [], "map", None),
    ("U-06-2", "2026-11-03", "claude -p を切り離して呼ぶ具体策（専用の作業フォルダ・--allowedTools の最小集合・設定の読み込み抑止）を小さな試作で確かめる", "", "", "未回答", "機能候補の確定", [], "ai", "a_cli"),
    ("U-06-3", "2026-11-03", "変更案の JSON スキーマ（台帳への差分の表現）。03 章の項目定義が決まったので着手できる", "", "", "未回答", "台帳の読み書きと検査", [], "ai", "a_schema"),
    ("U-01-2", "2026-11-04", "正式名称（仮称 TraceLoop、フォルダ名 SprintEye）。名前空間・exe 名・CLI 名に影響する", "", "", "未回答", "CLI の入口とシナリオ検査", [], None, None),
]
buf = io.StringIO()
w = csv.writer(buf, lineterminator="\n")
w.writerow(["No", "日付", "質問者", "質問", "回答者", "回答", "状態", "関連ID"])
for i, (key, at, q, who, ans, st, fname, alts, _cr, _it) in enumerate(QS, 1):
    w.writerow([i, at, "開発", f"{q}（{key}）", who, ans, st, F(fname) or ""])
    for letter, (summary, pros, cons) in zip("ABCDE", alts):
        w.writerow([f"{i}-{letter}", "", "開発", f"（案）{summary}", "", f"メリット: {pros}／デメリット: {cons}／結果: 未決", "", ""])
csv_path = LEDGER.parent / (LEDGER.name + "-questions.csv")
csv_path.write_bytes(b"\xef\xbb\xbf" + buf.getvalue().encode("utf-8"))
profile = LEDGER / "profiles" / "self-qa.yml"
profile.parent.mkdir(exist_ok=True)
profile.write_text('format: 1\nencoding: "auto"\nsheets:\n  - name: "x"\n    header_row: 1\n    columns: { no: "No", asked_at: "日付", asked_by: "質問者", question: "質問", answered_by: "回答者", answer: "回答", status: "状態", refs: "関連ID" }\n    alternatives: { style: "branch-rows" }\n', encoding="utf-8")
print(trace("qa", "import", str(csv_path), "--profile", "self-qa").strip().splitlines()[1])
qid = {}
n = 0
for key, *_ in QS:
    n += 1
    qid[key] = f"Q{__import__('datetime').date.today():%y%m}_{n:03d}"
for key, at, q, who, ans, st, fname, alts, c, it in QS:
    if c:
        trace("qa", "link", crs[c], qid[key])
    if it:
        trace("qa", "wait", items[it], qid[key])

# ---- 5. 2026-11-08 に利用者が画面で決めた協議（採用案）を反映する。台帳を作り直しても決定が消えないように、ここに残す ----
DECISIONS = {"U-03-5": "A", "U-05-6": "A", "U-05-4": "A", "U-02-2": "B", "U-04-4": "A", "U-07-2": "A", "U-07-3": "A"}
for key, alt in DECISIONS.items():
    trace("qa", "decide", qid[key], "--alt", alt, "--by", "sample-user", "--at", "2026-11-08")
trace("qa", "release")
trace("item", "status", items["m_pos"], "対象外", "--reason", "保存しない（協議 U-05-6 で決定）")
item(crs["ship"], "社内配布の準備（自己完結の配布フォルダ・setup・更新の手順・問い合わせ先。Windows のみ。U-02-2 の決定）", "画面の窓（WPF + WebView2）")
item(crs["ship"], "第 3 の題材を選んで洗い出しを測る（合格ラインは 60%/85% のまま。U-07-3 の決定）", "洗い出しと振り分け", kind="影響確認")
item(crs["map"], "機能グループの切り方を決める（ズーム階層の前提。U-05-4 の決定）", "画面の契約とシステムマップの導出")
item(crs["lang"], "言語サーバー（LSP）を使う解析部品の設計（言語ごとの起動・解決・analysis/1 への写し。U-07-2 の決定）", "ソースの解析（C#）")
item(crs["done"], "画面の言語切り替え（日本語・英語。台帳の記載事項は翻訳せず、どの言語でも入力・保存・表示できる。spec 05 §5.8）", "画面の契約とシステムマップの導出", "実装済み")
item(crs["ship"], "本体（Core・CLI）のメッセージの多言語化（メッセージの識別子 + 言語ごとの文。今は日本語のまま）", "CLI の入口とシナリオ検査")

print(trace("check", "--min", "warning").strip().splitlines()[-1])
print("完了。TraceLoop.exe open --ledger", LEDGER)
