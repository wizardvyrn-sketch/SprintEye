# 08. デバッグ性を考慮した設計・ログ設計方針

**確定**（0.30A、R-10）。ログの項目（U-08-1）・シナリオの記法と解析の golden（U-08-2）・画面のエラーの経路（U-08-3）を決めた。別の自作ツール のデバッグ・ログ仕様（`docs/10`、ADR-0007）と FocusCoach の `fc`（シナリオ DSL・replay・diag）の作りを流用する。**実装は MVP 順 1c（0.43A）で始まった**（§8.5。ログ・シナリオ・診断。`src/TraceLoop.Core/Logging`・`src/TraceLoop.Cli`）。試作で確かめた部分は各節に書く。

設計の柱は 3 つ:

1. **ログは中身を書けない作りにする**（書かない決まりではなく、型で書けなくする。§8.1.3）
2. **同じ要求は画面・C#・台帳の履歴で 1 つの ID で突き合わせる**（§8.1.2）
3. **正しさは画面を見ずに確かめる**（シナリオ・golden・記録の再生。§8.2）

## 8.1 ログ

### 8.1.1 基本

- 形式は **JSONL**（1 行 1 イベント、UTF-8 BOM なし）
- 置き場所は `%LOCALAPPDATA%/TraceLoop/logs/`（**台帳フォルダの外**。台帳の既定の場所 [仮案-27] と同じ親）。`trace-YYYYMMDD.jsonl`、日ごとに分け、**起動時に 14 日より古いもの、または合計 50 MB を超える分を古い順に削除**する [仮案-33]。リポジトリには決してコミットしない
- 起動時に `ev:"start"` を 1 行出す（版・契約の版・台帳の schema・OS・WebView2 Runtime の版・外部送信の設定の状態）
- 既定は info。`--verbose`（設定 `log.verbose`）で `*.detail` の細かいイベントも出す（**中身を書けないことは変わらない**）

### 8.1.2 共通の項目と突き合わせ

| キー | 意味 |
|---|---|
| `t` | 日時（ISO 8601、ミリ秒、`+09:00`） |
| `ev` | イベントの種類（下の一覧。**閉じた一覧**で、未知の `ev` は書けない） |
| `lvl` | `info` / `warn` / `error` |
| `src` | 出どころ: `cli` / `app`（C# の窓のプロセス）/ `ui`（画面。`client.log` 経由）/ `worker` |
| `run` | プロセスの起動ごとの ID（16 進 8 桁）。1 回の起動のログをまとめる |
| `req` | **要求の ID**。画面からの要求は契約の `id`（[05 章 §5.7](05-ui-cli.md)）をそのまま使う。CLI は `cli-<run>-<連番>`。1 つの操作に由来する全イベント（`bridge`・`ledger.op`・`scan.*`・`ui.error` など）が同じ `req` を持つ |
| `op` | 台帳の書き込み 1 操作の ID（16 進 8 桁。R-04 のジャーナルの名前と同じ）。**台帳の `history` の `ref` に `op:<id>` を入れる**ので、YAML の履歴の 1 行から該当のログに辿れる（03 章 §3.6.9） |

`req` で画面の操作 → C# の処理 → 台帳の変更 → 画面のエラー、が 1 本につながる。

### 8.1.3 書けないものを型で決める

**ログの項目の値は次の型だけ**で、**自由な文字列を書く口を持たない**。ソース・協議・Q&A の中身が入り込む経路を、規則ではなく型で塞ぐ。

| 型 | 例 | 備考 |
|---|---|---|
| `Id` | `F2611_001`、`C2611_004-01`、`Q2611_031-B` | ID の書式に合うものだけ |
| `Count` / `Ms` / `Bytes` | 件数・所要・大きさ | 整数 |
| `Code` | `E_CONFLICT`、`E_INTERNAL` | 契約のエラーコード（05 章 §5.7.3）の閉じた一覧 |
| `Enum` | `kind`（query/command/job）、`outcome`（ok/error/cancelled）、`cause`（手動/コミット/…） | 閉じた一覧 |
| `FileName` | `ledger.yml`、`FC_QA_sample.xlsx`（**ファイル名のみ。パスのフォルダ部分は書かない**） | root 名＋相対パスの相対部分は可。顧客のフォルダ構成が気になる場合は設定で `Hash` にできる |
| `Hash` | 内容のハッシュ（先頭 12 桁） | 送信した内容の記録などに使う。内容は書かない |
| `Ref` | `op:3f9a1c20`、コミット ID、テスト実行 ID | 識別子のみ |
| `TypeName` | 例外の型名（`InvalidOperationException`） | **例外のメッセージ・スタックは書かない**（内容が入り得る）。突き合わせは `ref` |

- **関数名・記号名は書かない**（顧客のコードの内容に当たる）。件数だけ（`symbols: 596`）。必要な調査は `--explain`（R-11、画面・端末だけに出す）で行う
- 進捗（契約の `progress`）も件数だけ。画面のエラー（`client.log`）の `where` は**画面名・操作名の閉じた一覧**（`map`・`triage` など）で、任意の文字列にしない
- 例外は、画面にもログにも**内容を出さない**。`ev:"internal_error"` は `ref`（8 桁）・`exception`（`TypeName`）・`type`（要求の種類）だけ。利用者には `ref` を伝える
- **検査**: ① ログを書く API はイベントごとの型（record）で受け、`ev` の閉じた一覧に無いものは書けない ② シナリオ（§8.2）の `expect log.lacks <文字列>` で、固定した目印の文字列（フィクスチャの本文・関数名に仕込む）がログに無いことを全シナリオの末尾で自動検査する（**漏れ検査**）③ 試作で `Bridge` の例外の漏れ（応答にもログにも例外のメッセージが出ない）を確認済み（05 章 §5.7.5）

### 8.1.4 イベントの一覧（U-08-1 決定）

`lvl` は既定値。共通の項目（§8.1.2）は省略。

| `ev` | 出す場所 | 項目 | 備考 |
|---|---|---|---|
| `start` | 起動時 | `app`・`contract`・`ledger_schema`・`os`・`webview2`・`external`（種類ごとの ON/OFF の一覧） | 1 起動に 1 回 |
| `shutdown` | 終了時 | `ms`（稼働）・`inflight`（中断した要求の数） | 異常終了は出ない（`start` の連続で分かる） |
| `config.changed` | 設定の変更 | `key`（設定名の閉じた一覧）・`from`・`to`（`Enum`/`bool`） | **外部送信の ON/OFF の切り替えと同意はここに残す**。値は ON/OFF だけ |
| `bridge` | 画面の要求 1 件ごと | `kind`（query/command/job/none）・`type`（登録された要求の種類。登録に無い文字列は `unknown`）・`outcome`・`code?`・`ms` | **製品で出力済み（0.51A）**。`req` が契約の `id`。内容は書かない |
| `internal_error` | 想定外の例外 | `ref`・`exception`（`TypeName`）・`type` | lvl=error |
| `ui.error` | 画面の例外（`client.log`） | `kind`（error/rejection）・`code?`・`where`（画面名）・`build`（画面の版） | `src=ui`。未実装 |
| `ledger.op` | 台帳の書き込み 1 操作 | `op`・`type`（操作の種類の閉じた一覧: `cr_new`・`impact_run`〔洗い出しの実行の記録〕・`screen`〔候補の振り分けと附番〕・`feature_new`〔機能の確定〕・`feature_rename`〔機能の改名〕・`qa_import`〔Q&A の取り込み〕・`qa_decide`〔採用案の決定〕・`qa_answer`〔回答の記録〕・`qa_proceed`〔追加回答なしで進める〕・`qa_defer`〔保留〕・`qa_withdraw`〔取り下げ〕・`qa_reopen`〔再協議に戻す〕・`qa_relate`〔関連の記録〕・`qa_resolve_by`〔別の協議の結論で解決〕・`qa_add`〔新しい協議〕・`qa_reflect`〔決定を反映するアイテムの追加〕・`import`〔取り込みファイルの取り込み。0.62A〕・`cr_close`〔変更要求の完了。0.63A〕・`cr_cancel`〔中止〕・`item_verify`〔アイテムの確認済み〕・`item_reconfirm`〔決定の変更の確かめ直し〕・`qa_alt`〔案の追加〕・`qa_release`〔待ちの解除〕・`qa_link`〔変更要求との紐づけ〕・`qa_wait`〔協議待ち〕・`item_add`〔開発アイテムの追加〕・`item_status`〔アイテムの状態〕・`cr_status`〔変更要求の状態〕）・`ids`（`Id` の配列。多ければ件数）・`files`（件数）・`outcome`・`ms` | **YAML を書いた操作の唯一の記録**。1 操作 = 1 行 |
| `ledger.lock` | ロックの待ち・失敗 | `waited_ms`・`outcome`（acquired/busy）・`holder_host?` | 保持者の情報は表示用のみ（03 章 §3.6.13） |
| `ledger.recover` | 起動・操作の前の復旧 | `action`（roll_forward/discard）・`op`・`files` | 03 章 §3.6.13 |
| `ledger.backup` | バックアップ | `files`・`kept`（保持件数） | |
| `ledger.conflict` | CAS の不一致 | `ids`（衝突した ID の一覧） | E_CONFLICT の対 |
| `ledger.stale` | SQLite の古さの検知 | `changed`・`added`・`removed`（YAML の件数）・`action`（refresh/rebuild）・`ms` | **既存の索引が古かった・壊れていた・形式が違ったときだけ**（初回の作成・自分の書き込みの直後の更新では出さない）。実装済み（0.44A） |
| `scan.start` / `scan.done` | スキャン（ジョブ） | `root`（root 名。`LogRootName` 型）・終了: `files`・`bytes`・`ms`・`outcome`（解析ができたら `symbols`・`calls`・`unresolved`・`level`〔良好/低下/不良〕を足す） | 関数名は出さない。実装済み（0.45A）: 解析をした回は `symbols`・`calls`・`unresolved`・`level`・`skipped`（前回と同じソースの版で飛ばしたか）を足す。`level` が良好でなければログの水準は warn |
| `verify.check` | 動作確認の充分性の照合（`trace verify check`、0.66A。画面の「動作確認」タブ〔`verify.check`・`verify.apply`〕も同じイベント、0.71A） | `root`・`points`（確認点）・`linked`（部品に結び付いた確認点）・`scenarios`・`changes`・`plan`（流すシナリオの延べ数）・`findings`（指摘の数）・`files`（`--diff` のときだけ、差分のファイルの数。0.70A）・`reanalyzed_symbols`（`--diff` で新しい側の版を取り出して解析し直したときだけ、その版の記号の数。0.86A）・`ms`・`outcome` | **実装済み（0.66A）**。関数名・確認点の名前・シナリオの ID・ソースの文字は出さない（件数だけ） |
| `impact.done` | 洗い出し（`trace impact`） | `root`・`symbols`（対象の関数の数）・`starts`（起点の関数の数）・`budget`・`shown`・`ms`・`outcome` | **実装済み（0.46A）**。起点の語・関数名・ファイル名は出さない（件数だけ）。起点に合う関数が無い・解析が無いときは `outcome=error` |
| `analysis.run` | 洗い出しの実行 | `cr`（C の ID）・`run`（実行番号）・`candidates`・`shown`・`digest`（`Hash`）・`rules`（`Hash`）・`input_level` | 台帳の `analysis_runs` と対応（03 章 §3.6.6） |
| `anchor.track` | anchor の追跡（§3.6.14） | `lost`・`proposed`（段階ごとの件数）・`ms` | 提案の確認・付け替えは `ledger.op` |
| `import.package` | 取り込みファイル（`trace import`・画面の「はじめる」の検査と取り込み）の要約（0.62A・0.64A） | `file`（`FileName`）・`applied`・`features`・`changes`・`items`・`questions`（新規の件数）・`skipped`・`errors`・`warnings`・`ms`・`outcome` | 名前・要約・パス・記号名・key は書かない |
| `import.qa` | Q&A の取り込み | `file`（`FileName`）・`created`・`updated`・`skipped`・`alternatives`・`warnings`・`ms`・`outcome` | 本文・シート名・No は書かない。**実装済み（0.50A）** |
| `check.run` | 検査（`trace check`） | `violations`（規則ごとの件数）・`ms` | |
| `sweep.run` | 点検（`trace sweep`。0.59A） | `findings`（指摘の種類ごとの件数。種類は `S_…` の閉じた一覧）・`reverse`・`ms` | 指摘の文・ID は書かない |
| `external.consent` | 同意の記録 | `kind`（ai/pr/scm）・`target`（設定名）・`granted`（bool） | |
| `external.send` | 外部送信 1 件ごと | `kind`・`target`（設定名）・`files`・`bytes`・`digest`（`Hash`）・`outcome` | **日時・対象ファイル数・大きさ・内容のハッシュ**（06 章 §6.4）。内容は書かない。送信が OFF なら出ない |
| `diag` | `trace diag` | `ok`（項目ごとの bool） | |

- 新しい `ev` は、この表と型を足してから書く（表に無いものは書けない）
- 台帳の `history`（03 章 §3.6.9）は**状態・採否・紐づけの確定**の記録、ログは**操作・実行・外部送信**の記録で、役割が違う。両方に残る操作は `op` で結ぶ（二重管理ではなく索引）

## 8.2 headless で検証できる作り

- **Core は OS・UI 非依存の純粋なロジック**にし、**台帳操作のシナリオ**（テキスト）を流して結果を確かめられるようにする。画面・CLI・シナリオは**同じコマンド経路**を通る（07 章 §7.2）。UI の確認は合成キー入力ではなく、CLI／シナリオまたは利用者の目視（フォーカス奪取の事故を避ける）
- **窓を外から確かめる（0.66A）**: StateScope（別の道具。UI Automation で窓を読み・操作し、期待の状態のモデルで判定する）の定義を `statescope/` に置く（見本の台帳で 7 シナリオ: 画面の移動・機能候補の確定と束ね・空の名前の拒否・概要からの往復・案の無い協議の回答と追加回答なしの扱い・言語の切り替え）。要素は id（AutomationId）で指す（05 章 §5.10）。StateScope 1.49A 以上が要る（WebView2 の中の要素は子のプロセスの持ち物なので、1.48A までは押せない）
- **Core/Application・解析部品の golden は Windows なしで動く**ことを CI の条件にする（窓の自己検査だけは対話できるデスクトップが要る。05 章 §5.7.5）
- **CI（0.37A、R-17。[準備](../review/ci-2026-11-07.md)）**: `portable`（Linux。契約のテスト・型の鮮度・画面側のテストとビルド・解析の golden・台帳サンプルのスキーマ）と `windows`（窓のビルド・台帳の書き込みの規則・窓の自己検査）の 2 つ。自己検査は前提を調べ、**終了コード 3（対話できるデスクトップがない）・4（WebView2 Runtime がない）は警告にして成功**にする（CI の結果が「何を確かめられなかったか」を言う）。手元で全手順を流すのは `scripts/ci-local.ps1`（11 手順合格）。**実際の GitHub の runner では未確認**（push していない）
- **画面の部品テスト（0.91A）**: `ui/test/screens.test.ts` が、本物の `App` と模擬の転送層を jsdom（開発時だけの依存）の上でつなぎ、操作のあとの表示を見る（約 3 秒、`npm test` に含む）。狙いは書き込みのあとの後始末（一覧・件数の読み直し、選択・入力欄の片づけ、押せる条件）。模擬の転送層は本物と同じく結果の**写し**を渡す（実体を渡すと、読み直し忘れでも表示が変わって見逃す）。見た目・並び・窓は対象外。
- **CI の `scenarios`（0.91A）**: 公開の StateScope を取り出し、`statescope/` の全シナリオを Linux のブラウザーで流す。公開の版に `--system`（1.69A）が無い間は、流さずに警告を出す（合格とは言わない）。落ちたら記録を残す。

### 8.2.1 シナリオの記法（U-08-2 決定）

**FocusCoach のシナリオの DSL の書き方を流用する**: 1 行 1 ステップ、`#` 以降はコメント（引用符の外）、`key=value` の引数、`!` で拒否の期待、`expect <path> <op> <value>`（op は `==` `!=` `>=` `<=` `>` `<` `~=`）。違いは、時間軸がない（仮想時刻の `at` は使わず、`clock` で固定する）ことと、コマンドが **`trace` のサブコマンドそのもの**（05 章 §5.3。`--flag value` は `flag=value` と書く）であること。シナリオ専用のコマンドを増やさない。

```
# 例: 協議の決定で、止まっていたアイテムの協議待ちが解除される
fixture samples/ledger-focuscoach            # フィクスチャを一時フォルダへ複写して台帳にする
clock 2026-11-08T10:00:00+09:00              # 日時・ID の年月(YYMM)を固定
as sample-user                                   # 更新者
expect yaml.C2611_001-02.status == 協議待ち
qa decide Q2611_002 alt=Q2611_002-A
expect yaml.C2611_001-02.status == 未着手
expect yaml.Q2611_002.decision.alternative == Q2611_002-A
!item state C2611_001-03 to=確認済み code=E_LEDGER_INVALID    # 確認者なしは拒否される(エラーコードも確かめる)
expect check.violations == 0
expect log.count ev=ledger.op == 1
```

| 行 | 意味 |
|---|---|
| `fixture <フォルダ>` | 台帳のフィクスチャを一時フォルダへ複写して、そこを台帳にする（サンプルは `samples/` の架空のもの。実データは使わない） |
| `clock <日時>` / `as <ユーザー>` | 時刻と更新者を固定（`ID` の年月・`history.at`・`by` が再現できる） |
| `<コマンド> <引数…>` | `trace` と同じコマンド（`cr create`・`item state`・`qa import`・`scan`・`impact`・`check` など）。**CLI・画面と同じ経路**を通す |
| `!<コマンド> … [code=E_X]` | 拒否を期待。`code=` を付ければエラーコードも検査 |
| `inject crash_at=<停止点>` / `inject lock_holder=<ホスト>` / `inject stale_sqlite` | 故障の注入。次の 1 コマンドにだけ効く。停止点は R-04 の全 15 点（03 章 §3.6.13）。復旧・排他・古さの検知を画面なしで確かめる |
| `expect <path> <op> <値>` | 期待。path: `yaml.<ID>.<項目>`（YAML の値）、`check.violations` / `check.<規則>`、`sqlite.<表>.count`、`exit`（終了コード）、`out`（標準出力）、`ids.next.<接頭辞>`（次の通番）、`log.count ev=<ev>`、`log.lacks <文字列>`（ログに無い）、`file.exists <相対パス>`・`file.unchanged <相対パス>`（元のソース・文書が書き換わっていない。D-05） |

- **全シナリオの末尾で自動検査**: ① `check.violations == 0`（シナリオが明示的に違反を作る場合を除く）② ログの**漏れ検査**（フィクスチャの目印の文字列がログに無い。§8.1.3）③ 元のソース・文書・Excel が書き換わっていない（既定で読み取り専用。02 章 §2.3）
- 実行は `trace scenario run <file>` と、テストから呼べる純関数 `RunScenario(path) -> ScenarioResult`（結果・失敗した行・ログ）。シナリオは `tests/scenarios/` に置く。1 本の失敗は行番号つきで報告する
- **台帳の `history` と同じ事実を 2 度書かない**: 期待は YAML から読み取る（シナリオが保存先の別の写しを持たない）

### 8.2.2 解析部品の golden（U-08-2 決定）

**架空の小さな C# サンプル**を用意した: [samples/csharp-mini](../../samples/csharp-mini/)（v1 → v2。シグネチャ変更・本体変更・削除・改名・追加・インターフェース経由の呼び出し・イベント購読・オーバーロードを意図して含める）。`check.py` が、v1・v2 を解析して解析部品の返す形（`analysis/1`、02 章 §2.5）を **golden と比較**し、**スキーマに合う**こと、v1 → v2 の「正解」（変更 3・削除 3・追加 3）を確かめる。

- 比べるのは記号・種類・ファイル・ハッシュ・入口・呼び出し・データ・入力の診断。**版で動く項目（解析部品の版・Roslyn の版）と行番号は比べない**。空白・コメントだけの変更でハッシュが動かないことも、この golden が間接的に守る
- golden の更新は `check.py --update`（意図した出力の変更のとき。理由を `Version.md` に書く）。FocusCoach は要さない（CI の前提にできる。**CI にするのは製品の解析部品ができてから**で、今は試作 `input-spike` の `--emit` を使う）
- 洗い出しの回帰検査（R-08、07 章 §7.3）は FocusCoach が要る手元の検査で、こちらは**形の回帰**。役割が違う
- 限界: サンプルは WPF・XAML・ソースジェネレーター・NuGet を含まない（入力の再現の難所は FocusCoach の回帰検査で見る）。試作の解析は関数だけを出し、型の記号・イベント購読の入口は出さない（製品で足す。golden も更新する）

### 8.2.3 記録の再生

- **画面と C# の契約**: 本物の C# の出力を場面ごとに記録（`bridge-transcript`）し、画面側のクライアントがそれを読む適合テスト（05 章 §5.7.5）。画面だけの開発では、同じ記録を**模擬の転送層**として再生する（R-11）
- **セッションの再生**（FocusCoach の `fc replay` 相当）は MVP に入れない。必要になった場合は `trace scenario` の入力としてログの `ev`・`req` から作る（ログに中身がないので、再生できるのは操作の列まで。台帳の変更の中身は再現できない）

## 8.3 診断

- `trace config`: 設定の状態一覧（外部送信を含む）
- `trace check`: 台帳の整合性検査（04 章 4.5）
- 診断（`trace diag` [仮案-05]）: 版、設定、root の到達性、SQLite の再構築可否、ロックの状態（保持者の表示・残ったジャーナル・バックアップの件数。03 章 §3.6.13）、ログの置き場所と容量、WebView2 Runtime の版。**実データの中身は出さない**。`trace diag --bundle` は診断の結果と**直近のログ**（内容を含まない）を 1 つの zip にする（問い合わせ用。送信は利用者が行う。ツールは送らない。D-05）
- 画面のエラー（U-08-3 決定 [仮案-32]）: `window.onerror`・`unhandledrejection` を、契約の `client.log` の要求（`kind`・`code?`・`where`・`build` のみ）で C# に送り、`ev:"ui.error"` として JSONL に書く。`req` は失敗した要求の `id`（あれば）で、画面と C# のログが揃う。画面側に独自のログファイルは持たない

## 8.4 画面の調査手段（決定 0.31A、R-11。試作で確認）

- **CDP プローブ**（StickyNotes の `dbg.py` と同じ形。[prototype/window-spike/scripts/dbg.py](../../prototype/window-spike/scripts/dbg.py)）: `ui`・`errors`・`bridge`・`eval`・`snap` が数百文字の平文で状態を返す（画像より桁違いに軽い）。`bridge` は契約の状態（hello の結果・実行中の要求・直近の要求の種類・結果・コード・所要。**payload・結果の中身は持たない**。画面側 `client.debugState()`）。`errors` は画面が貯めたエラー（`window.__traceDebug.errors`）とコンソールのエラー・警告
  - **デバッグのポートは開発版だけ**: 環境変数 `TRACELOOP_DEV=1` と `TRACELOOP_DEBUG_PORT=<番号>` の両方が無ければ開かない（実装は環境変数だけで切り替える）。**処理は製品版のビルドにも入っている**（条件付きコンパイルはしていない。0.83J で仕様を実装に合わせた。外すかは公開後に決める）。開いても**ループバックだけ**（LAN の IP からは届かない）で、終了すれば閉じる（試作で確認）。02 章 §2.3.1 の「ポートを開かない」は製品版の規則で、開発版の例外はこの 1 つだけ
  - 試作で、窓（WebView2）の中の画面を CDP で調べられることを確認した（Vite の開発ページ → `snap` で画面の文字・エラー・契約の状態が取れる）
- **模擬の転送層**（[ui/src/transport.ts](../../prototype/window-spike/ui/src/transport.ts)）: `chrome.webview` が無いとき（Vite の開発サーバー）、`type → ハンドラ` で応答する。**hello・cancel・進捗・エラーの形は本物と同じ**で、画面のコードは本物と同じ道（`client.ts`）を通る。`?mock=1` で窓の中でも模擬にできる。標準の窓なら `webviewTransport`。Node テスト 5 件
- **`trace impact --explain`**: 形は 04 章 §4.3（信号ごとの寄与・境界・足りない信号）。端末だけ。試作は `explain.py`
- 限界: ブラウザ（Chrome など）で模擬の画面を開く確認はしていない（Edge を直接開くと利用者のサインイン・同期の画面が出るため見送った。確認は WebView2 の中で行った）。`explain` は信号の特徴量（truth-spike の出力）を読む試作で、製品の洗い出しの実行の記録（SQLite）から出す形は Core の実装で

## 8.5 実装の状況（0.43A、MVP 順 1c）

**できているもの**: ログ（JSONL・閉じたイベント一覧・型で中身を書けない作り・共通項目と `req`/`op`・14 日 / 50 MB の保持）、内部エラーの扱い、`trace diag`、`trace scenario run` と全シナリオ共通の自動検査。シナリオは `tests/scenarios/*.scn`（8 本）で、`dotnet test`（`ScenarioTests`）が全部流す。**未実装**: `bridge`・`ui.error`・`analysis.run`・`anchor.track`・`import.qa`・`external.*`・`config.changed`（`scan.*`・`ledger.stale` は 1d で実装）（それぞれの機能と一緒に足す。表にある名前だけが書ける）、`--verbose` の `*.detail`、`client.log`、`diag` の SQLite・WebView2 の項目、`inject stale_sqlite`。

**ログ（`TraceLoop.Core.Logging`）**
- 項目の値は型だけ: `LogId`（ID の書式に合うものだけ）・`LogCode`（契約のエラーコードの閉じた一覧）・`LogRule`（検査の指摘の種類の閉じた一覧）・`LogFileName`（ファイル名のみ）・`LogHash`・`LogRef`・`LogTypeName`、数値・真偽・列挙。**作るときに形を検査し、合わなければ例外**（黙って中身を書くより、バグとして気づく）。イベントは record（`LedgerOpEvent` など）で、一覧にない `ev` も型にない項目も書けない。ID の一覧は 20 件まで、それ以上は件数（`ids_n`）だけ
- `ledger.op` は **`LedgerSession`（台帳の書き込みの唯一の入口）が 1 操作 1 行**で出す（成功・失敗とも。失敗はエラーコードつき）。操作の ID（`op`）は **ジャーナルのフォルダ名・履歴の `ref`（`op:<id>`）・ログの `op` で同じ**（テストで確認）。`ledger.lock`（待ったときと使用中のときだけ）・`ledger.recover`（復旧のたび。確定済みは `roll_forward`、未確定は `discard`）・`ledger.backup`・`ledger.conflict`・`check.run`（指摘の種類ごとの件数）・`diag`・`start`・`shutdown`・`internal_error` が出る
- **想定外の例外**: 画面（端末）にもログにも**メッセージ・スタックを出さない**。ログは `ref`（8 桁）・`exception`（型名）・`type`、利用者には `E_INTERNAL: 内部エラーが起きました（ref: …）` と終了コード 70 だけ（テストで、例外のメッセージに仕込んだ文字列が画面にもログにも出ないことを確認）
- **複数のプロセスが同じ日のファイルに書く**: .NET の追記はプロセス間では原子的でなく、4 プロセスで行が途中で上書きされて壊れた（テストで発見）。**書き込みを短い OS のファイルロック（`write.lock`）で直列化**して直した（2 秒待てなければロックなしで書く。ログのために処理を止めない）
- 置き場所は `%LOCALAPPDATA%/TraceLoop/logs/`（環境変数 `TRACELOOP_LOG_DIR` で変更、`TRACELOOP_LOG=off` で無効。テストとシナリオが実環境のログを汚さないため）

**診断（`trace diag`）**: 版・台帳（件数とエラー数）・root の到達性・ロック（保持者の表示）・書き込みの残り・控え・ログの容量・外部送信（すべて OFF）。**読むだけ**で台帳のフォルダに何も作らない（`.lock` も。テストで確認）。終了コードは、NG が 1 つでもあれば 1。`--bundle <zip>` は診断と直近のログ（2000 行）を入れる。**問い合わせ用には、利用者名を含みうるフォルダのパスを出さない**（`<パス>` に置き換え。ログも `FileName` 型でフォルダ部分を持たない）

**シナリオ（`ScenarioRunner`）**: 記法は §8.2.1 のとおり。コマンドは `trace` と同じ経路（`TraceApp`）を通る。実装した行と `expect` の path:

| 行・path | 意味 |
|---|---|
| `fixture` / `clock` / `as` / `allow-violations` | 台帳の複写・時刻（既定は 2026-11-07T09:00:00+09:00 に固定）・更新者（環境変数 `TRACELOOP_USER` で渡る）・末尾の違反ゼロ検査の解除 |
| `<コマンド> …` / `!<コマンド> … [code=E_X]` | 実行（終了コード 0 を期待）／拒否の期待（0 以外。`code=` はエラー出力に含まれるか）。`key=value` は `--key value` |
| `inject crash_at=<停止点>` / `inject lock_holder=<名前>` | 次の 1 コマンドだけ、その停止点で「プロセスが落ちた」（`SimulatedCrashException`。終了コードは -1）／他の人がロックを持っている状態（待ち時間は 200 ms に縮める）。`inject stale_sqlite`（0.44A）は、次の 1 コマンドの書き込みのあとの索引の更新を止める（YAML は反映したが索引は古い、間で落ちた状態。次の `scan` が検知する）。停止点に **`index`**（YAML の反映が済み、索引の更新の直前）を足した（`inject crash_at=index`） |
| `expect exit` / `out` / `err` | 終了コード・標準出力・標準エラー |
| `expect yaml.<ID>.<道筋>` | 記録・開発アイテム・案・`seq` の YAML の値（道筋は `.` 区切り、数字は配列の添字。例 `yaml.C2611_002.history.0.ref`・`yaml.seq.counters.C.2611`） |
| `expect check.violations` / `errors` / `warnings` / `infos` / `check.<指摘の種類>` | 検査の件数（`violations` はエラーの数） |
| `expect sqlite.<表>.count` | 索引の表（`files`・`entities`・`links`・`scans`）の行数。索引がまだ無ければ失敗 |
| `expect ids.next.<接頭辞>` | いまの時計の年月での次の通番 |
| `expect log.count ev=<ev> [キー=値 …]` / `log.lacks <文字列>` | ログの行数（項目で絞れる）／ログの**値**に文字列がない |
| `expect file.exists <相対パス>` / `file.unchanged <相対パス>` | 台帳フォルダ内の有無／複写した時点から変わっていない |
| `~=` | 文字列を含む（数値以外の比較では「含む」の意味） |

- **末尾の自動検査**: ①検査のエラーが 0（`allow-violations` で解除）②**漏れ検査**: 台帳の記録の自由な文章（`title`・`background`・`summary`・`statement` など）と、コマンドで打った文言（引用符つき）を目印にして、**ログの値**に 1 つも出ていないこと（ログの**キー名**には当てない。root 名 `app` がキー `app` に当たる誤検出が最初に出た）。目印は 30 件前後（サンプル台帳で 34 件）。③（元のソース・文書の書き換わっていない検査は、解析の入力を扱う順 2 で足す。いまの `file.unchanged` はそのための部品）
- 実行系そのものも自動テスト（期待が外れると行番号つきで失敗・`!` の取り違え・エラーコードの不一致・違反の検出・未知の path・fixture の前のコマンド・未対応の注入）

**この実装で見つけて直した競合（どちらも 4 プロセスの同時実行のテストで、25 回に 1 回ほど出た）**
- 上のログの行の上書き（書き込みの直列化で解決）
- **読み取り中のファイルの置き換えが「アクセス拒否」で失敗**: 読む側はロックしない設計だが、Windows は既定の共有では読み取り中のファイルを置き換えられない。読む側を「書き込み・削除を許す共有」で開き（`SharedIo.ReadAllBytes`）、書く側の置き換え・削除も短く再試行する（最大 約 2 秒）ようにした
- `ledger.recover` が常に `discard` と記録されていた（ジャーナルを消したあとで確定済みかを判定していた）。判定を先に取るよう修正。シナリオ `crash-after-commit` が検出

## 未決事項

| ID | 内容 | 状態 |
|---|---|---|
| ~~U-08-1~~ | ~~ログの項目一覧とローテーション~~ | **決定**（0.30A、§8.1。型で書けないものを決める・14 日 / 50 MB・[仮案-33]） |
| ~~U-08-2~~ | ~~シナリオの記法と、解析結果を固定するテスト用の小さな C# サンプル~~ | **決定**（0.30A、§8.2。FocusCoach の DSL を流用、`trace` のサブコマンドをそのまま使う。サンプルは `samples/csharp-mini` と golden） |
| ~~U-08-3~~ | ~~画面（WebView2 内）のエラーや例外の記録の経路~~ | **決定**（0.30A、§8.3。`client.log` → `ev:"ui.error"`、`req` で突き合わせ。[仮案-32]・[仮案-33]）。`client.log` は未実装 |
| U-08-4 | ログの項目の `FileName` を顧客のフォルダ構成まで含めて出してよいか（既定はファイル名のみ。設定で `Hash` に変える）の既定の妥当性 | 未決（低）。実運用の案件で確かめる |
| ~~U-08-5~~ | ~~シナリオの `expect` の path の一覧と、故障の注入の停止点の名前~~ | **決定**（0.43A、§8.5）。停止点は `locked`・`recovered`・`verified`・`backed-up`・`journal-<i>`・`manifest`・`committed`・`applied-<i>`・`journal-removed`。path は §8.5 の表 |
