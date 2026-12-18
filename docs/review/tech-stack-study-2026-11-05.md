# 技術スタック検討書

- 日付: 2026-11-05（版・ライセンスは NuGet / npm の当日の値。**着手時に再確認**）
- 対象: spec 07 §7.1 の未決（U-07-1）。結果は spec 07 に反映済み
- 検証: [prototype/stack-spike](../../prototype/stack-spike/)（使い捨て。YAML・Excel・SQLite を実物で確認）
- 前提: Windows 11 / .NET 10 / 外部送信なし（既定）/ **Core は Linux でも headless で動く**（spec 07 §7.2）/ 顧客データを扱う前提で依存は少なく・ライセンスは明確に

## 1. 結論

| 領域 | 採用 | 版（2026-11-05） | ライセンス | 一言 |
|---|---|---|---|---|
| 基盤 | .NET 10（Core は `net10.0`、窓だけ `net10.0-windows`） | SDK 10.0.403 | MIT | [仮案-01] を決定に。別の自作ツール と同じ |
| YAML | **YamlDotNet** | 18.1.0 | MIT | 低レベルの Representation / Emitter で自前の読み書き規則を載せる（§2.1） |
| 台帳の検査 | **Core の型付きモデル + 手書きの検査規則**（日本語メッセージ）。JSON Schema は仕様の機械可読版・エディタ補完・適合テスト用 | — | — | JSON Schema ライブラリを製品に入れない理由は §2.2 [仮案-14] |
| SQLite | **Microsoft.Data.Sqlite** | 10.0.14（SQLite 3.53.3、FTS5 あり） | MIT（同梱ネイティブは Apache-2.0） | WAL。200,000 辺の再帰探索が 7 ms |
| Excel 読み取り | **ExcelDataReader**（xlsx / xls / csv） | 3.9.0 | MIT | 204 KB。結合セル・ロック中のファイルを扱える |
| Excel 書き戻し（拡張 1） | **DocumentFormat.OpenXml** でセルだけ書き換える（拡張 1 で再検証） | 3.5.1 | MIT | ClosedXML は見送り（§2.3） |
| C# 解析 | **Microsoft.CodeAnalysis.CSharp**（Roslyn） | 5.9.0 | MIT | 検証済み（0.1A）。csproj の再現方式は U-02-3（次の検証 3） |
| 構成管理 | **`git` コマンドを子プロセスで**（`ISourceControl` に隠す）。SVN も同様に `svn` | — | — | 依存なし。LibGit2Sharp は入れない |
| CLI | System.CommandLine | 2.0.14 | MIT | 未検証。`Run(args, out, err)` の形で 別の自作ツール 同様にテストできるようにする |
| テスト | xUnit **v2** + シナリオ | 2.9.3 | Apache-2.0 | [仮案-04] を決定に。別の自作ツール と同じ。v3（4.0.2）は後で |
| ログ | Microsoft.Extensions.Logging + 自作 JSONL 出力 | 10.0.x | MIT | 別の自作ツール の ADR-0007 と同じ。中身は書かない |
| DI | Microsoft.Extensions.DependencyInjection | 10.0.x | MIT | 別の自作ツール と同じ |
| 窓 | WPF + **Microsoft.Web.WebView2** | 1.0.4314.35 | Microsoft の配布条件（THIRD-PARTY-NOTICES で確認） | 橋渡しは `WebMessageReceived` / `PostWebMessageAsJson`、画面は `SetVirtualHostNameToFolderMapping` で出す（ポートを開かない）。**未検証**（窓の試作で） |
| 画面 | React 19.3.1 + Vite 8.3.6 + TypeScript | Node ^20.19 / ≥22.12（手元は 24） | MIT | **TypeScript 7.0.2 が最新**。周辺ツールが追随しているかは関係図の試作で確かめ、問題があれば 5.x / 6.x に固定 |
| 表・図 | @tanstack/react-table 9.3.1、cytoscape 3.34.4 + cytoscape-elk 2.3.0 + elkjs 0.12.1 | | MIT / EPL（elkjs） | [仮案-03] どおり関係図の試作で最終確認。elkjs は EPL-2.0 なので THIRD-PARTY-NOTICES に載せる |
| 画面のテスト | Vitest 5.1.0 | | MIT | |
| AI 補助（拡張 1） | `claude -p` を子プロセスで（U-06-2）。API キー版は Anthropic API | — | — | 手元のシェルでは `claude` が PATH に無く、**U-06-2 の試作は拡張 1 の着手時に**（MVP には不要） |
| 配布 | 自己完結フォルダ + `setup.cmd` | — | — | 別の自作ツール の `publish.ps1` / `setup.ps1` を流用 |

版は `Directory.Packages.props`（中央管理）で固定する。npm は `package-lock.json` で固定。

## 2. 比較と理由

### 2.1 YAML: YamlDotNet（読み書きの規則は自前）

spec 03 §3.6.2 の条件は、①引用符なしの `no` / 日付 / `31` を意図しない型にしない、②文字列は必ずダブルクォートで書く、③キー順を固定して差分を安定させる、④スキーマで検査できる、の 4 つ。

| 条件 | YamlDotNet での実現 | 検証 |
|---|---|---|
| ① | 既定の型付き逆シリアライズに頼らず、**Representation Model で読み、スカラーを自前の規則で解く**（引用符つき・ブロックは常に文字列。引用符なしは `true`/`false`/`null`/整数/小数だけ型を持つ。`no`・`on`・`yes`・日付・`0755`・`1_000`・`0x1F` は文字列） | ○ 12 パターンで確認 |
| ② | **低レベルの Emitter で書く**（文字列 = `DoubleQuoted`、複数行 = `Literal`、キー = Plain、空配列 = Flow）。日本語はエスケープされず読める | ○ サンプル 10 ファイルが読む→書く→読むで同一、文字列値 260 個すべて引用符つき |
| ③ | 書く側のキー順は、型付きモデルの**プロパティ宣言順**で決める（モデル → ノード → Emitter）。検証プロトはノードの順をそのまま使った | △ 順の固定は実装時に |
| ④ | 読んだノードを検査（§2.2） | ○ |

分かったこと（仕様に反映）:

- `EmitterSettings` で **`indentSequences: true` と改行 `\n`** を指定しないと、配列が親と同じ字下げ（`alternatives:\n- id:`）になり読みにくい
- 手で書いたフロー形式（`{ by: "x", at: "y" }`）は**次の保存でブロック形式に直る**。台帳はアプリが正規の書き手で、手書きは許すが保存で正規化される（spec 03 §3.6.2 に追記）
- 重複キーは YamlDotNet が読み込み時に `YamlException` で拒否する（確認済み）。自前の検出は不要
- 10 ファイルで約 0.6 秒だったのは、検査のたびにスキーマを読み直していたため。実装ではキャッシュする

### 2.2 台帳の検査: 手書きの検査規則（JSON Schema は製品に入れない）[仮案-14]

JSON Schema の検査は、検証プロトで **JsonSchema.Net 9.6.0** を使い、サンプル 10 ファイルの適合と、壊した例（条件付き必須の欠落・未知のキー・`no` の数値化・ハッシュの書式違い・統合済みで `merged_into` なし・対象外で理由なし）の **6 件すべての検出**を確認した（Python の `jsonschema` と同じ結果）。

それでも製品には入れない。理由は 3 つ。

1. **ライセンス**: JsonSchema.Net の 9.x 以降の配布バイナリは **OSMF（Open Source Maintenance Fee）規約**で、「収益活動で使い、年間売上が US$10,000 以上」の利用者に月額の費用を求める（ソースは MIT で、自分でビルドすれば対象外）。会社で配る可能性のある本ツールには不確定要素になる。8.x までは MIT だが保守されない。代替の Corvus.Json.Validator は Apache-2.0 だが、実行時のコード生成で重い
2. **メッセージ**: 汎用の検査の文言は英語で技術的（`Required properties ["decision"] are not present`）。利用者向けには日本語で「決定の協議事項に採用案（decision）がありません」と出したい。階層出力を `IsValid=false` の枝だけたどる形にしないと、`if` の評価や通った `anyOf` の落ちた枝まで出て誤解を招く（検証プロトで対処済みだが、それでも手直しが要る）
3. **どのみち手書きが要る**: §3.6.12 の整合性（参照 ID の存在、`decided_by` と `decision` の対応など）はスキーマで書けない

方針:

- Core に型付きモデル（レコード）と検査規則を持つ。スキーマと**同じ結果**になること
- JSON Schema（[ledger.schema.json](../spec/schema/ledger.schema.json)）は ①仕様の機械可読版 ②手書きで編集するときの VS Code の補完・検査（YAML 拡張の `yaml.schemas`）③適合テスト用に残す
- **適合テスト**: サンプル台帳（通る）と壊した例（落ちる）を、Core の検査と JSON Schema の両方に通して結果が一致することを確かめる。JSON Schema 側は CI で Python の `jsonschema`（[validate_ledger.py](../../prototype/ledger-schema-check/validate_ledger.py)）を使えば C# の依存を足さずに済む
- 検証プロトで JsonSchema.Net を使っているのは**使い捨てのため**。配布物ではなく、利用者の判断（会社の業務で動かすなら費用条件に触れうる）に留める

### 2.3 Excel: 読むのは ExcelDataReader、書き戻しは OpenXml で

| | ExcelDataReader 3.9.0 | ClosedXML 0.105.1 |
|---|---|---|
| 追加される DLL | 204 KB | **約 9.8 MB**（DocumentFormat.OpenXml、SixLabors 系ほか） |
| 結合セル | `MergeCells` で範囲が取れる | `MergedRanges` で取れる |
| 日付・数値 | `DateTime` / `Double`（No の `1` は `1.0` の倍精度で来る） | 型つき（`Number` / `DateTime` / `Text`） |
| Excel で開いたまま | 共有モード `ReadWrite` の `Stream` を渡せば読める | **`new XLWorkbook(path)` は IOException**（`Stream` を共有モード付きで渡す形は、ロック中では未確認） |
| xls / csv | 読める（csv は文字コードの指定が要る） | xlsx のみ |
| 書き込み | できない（読み取り専用） | できるが、**ブックを丸ごと作り直す**ため、非対応の機能（図形・マクロ・一部の書式）が落ちるおそれ |

→ **読み取りは ExcelDataReader**（既定で読み取り専用という方針にも合う）。拡張 1 の書き戻し（「状態」「関連 ID」列だけ）は、ClosedXML で丸ごと保存するより **DocumentFormat.OpenXml で対象のセルだけ書き換える**ほうが元の書式を壊さない見込み。拡張 1 の着手時に実物の Excel で確かめる。

読み取りの注意（spec 04 §4.4 に反映）:

- **CSV の文字コード**: Excel の日本語 CSV は Shift_JIS が多い。ExcelDataReader の既定では文字化けした（`—˜—pŽÒ‘ã•\`）。`FallbackEncoding = 932`（`CodePagesEncodingProvider` の登録が要る）で直る。取り込み設定に文字コードを持ち、既定は自動判定（BOM つき／正しい UTF-8 なら UTF-8、それ以外は Shift_JIS）
- **No の数値セル**: `1` は `Double:1`。文字列の No（`"1-1"`）と混在するので、**整数値の数値は整数の文字列に直す**（`1.0` にしない）。台帳の `source.no` は文字列（spec 03 §3.6.7）
- **日付**: 日付セル（`DateTime`）と文字列の日付の両方を受け、`YYYY-MM-DD` にそろえる
- **結合セル**: 値は結合範囲の先頭セルにしか入らない。`MergeCells` を見て範囲全体に展開する（案を結合セルで書く表の対策）
- **数式セル**: 取れるのはキャッシュされた値だけ。Excel で一度も保存していない数式は空になる

### 2.4 SQLite

- `Microsoft.Data.Sqlite` 10.0.14（SQLite 3.53.3）。WAL にでき、FTS5 が有効
- 規模: 20,000 関数・200,000 辺を **0.7 秒**で挿入、距離 3 までの再帰探索（`with recursive`）が **7 ms**。グラフ用の DB は要らない
- **日本語の全文検索**: FTS5 の `trigram` は 3 文字以上なら引けるが、**2 文字の語（「中断」）は 0 件**。2 文字以下は `LIKE '%…%'` に切り替える（件数は数千〜数万なので足りる）。形態素解析は入れない
- 別の自作ツール は `Microsoft.Data.Sqlite 8.0.*`。本ツールは 10.0.x

### 2.5 構成管理: `git` コマンド

必要なのは、コミット範囲の変更ファイル（`git diff --name-status`）、ログ（`git log`）、行ごとの履歴（`git blame --porcelain`）、現在の改訂 ID。**子プロセスで `git` を呼ぶ**ほうが、依存が無く、SVN（`svn`）と同じ作りにでき、CLI の出力形式（`-z`、`--porcelain`）は安定している。LibGit2Sharp は、ネイティブ DLL の同梱と配布の手間が増える割に得るものが少ない。条件は「`git` が PATH にある」こと（開発 PC では満たす。`trace diag` で確認し、無ければ「構成管理なし」に落とす）。

### 2.6 C# 解析（Roslyn）の補足

- 0.1A の検証で、**ソースだけの `CSharpCompilation`** でも純粋な C# は未解決 0 まで解けた。csproj の `ImplicitUsings` / `Nullable` / `LangVersion` を再現しないと精度が落ちる（U-02-3）
- 再現の方式は 2 案: ①csproj と `project.assets.json` を自前で読む（MSBuild 不要・Linux でも動く・決定的）②`MSBuildWorkspace`（SDK / Visual Studio が必要。旧形式の csproj も正確に扱える）。**MVP は①、②は別の解析部品として後から足せる形にする**。次の検証 3 で①の精度を測る
- Roslyn は 5.9.0（`net10.0` で動作確認済み）

## 3. 仕様への反映

| 場所 | 変更 |
|---|---|
| spec 07 §7.1 | スタックを上表の内容に更新。U-07-1 を決定に。[仮案-01]・[仮案-04] を決定に。[仮案-14] を追加 |
| spec 03 §3.6.2 | YAML の読み書きの実装方針（YamlDotNet + 自前の規則）、保存でブロック形式に正規化、検査の方針 |
| spec 04 §4.4 | Excel / CSV の読み取りの注意（文字コード・No の型・日付・結合セル・数式・ロック中） |
| plan.md | 次の作業、仮案 |

## 4. 未検証・次にやること

| 項目 | 内容 | いつ |
|---|---|---|
| csproj / `project.assets.json` の再現 | U-02-3。精度を FocusCoach で測る | 検証プロトの続き ③ |
| 窓の試作 | WPF + WebView2 の JSON 橋渡し、`SetVirtualHostNameToFolderMapping`、React の表示 | 段階 1 の前（関係図の試作と一緒に） |
| 関係図・表の部品 | cytoscape + ELK、TanStack Table 9（版が新しい）、TypeScript 7 の周辺ツール | 同上 [仮案-03] |
| System.CommandLine 2.0 | サブコマンド・テストのしやすさ | 実装の最初 |
| `claude -p` の切り離し | U-06-2 | 拡張 1 の前 |
| OpenXml での書き戻し | 実物の Excel で書式が保たれるか | 拡張 1 の前 |
| YAML の読み書きの 10 ファイル規模を超える性能 | 数千ファイルでの読み込み時間（SQLite の索引に頼れる範囲） | 段階 1 の中 |
