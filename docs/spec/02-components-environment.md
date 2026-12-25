# 02. 構成要素・動作環境・外部送信方針

## 2.1 層構成

別の自作ツール の層の分け方と部品を使い、解析と読み取りを「差し替え部品」にする。言語や構成管理が増えても中心（Core）は変えない。

| 層 | 内容 | 流用元 |
|---|---|---|
| Core | 台帳（ID・状態・つながり・履歴）、関係のグラフ、検査規則、状態の遷移。OS に依存しない | 層の分け方（Core / Application） |
| 解析部品 | 言語ごとの構造抽出（C#: Roslyn、他: 汎用構文解析、テキスト検索） | — |
| 読み取り部品 | Markdown、Excel（.xlsx）、CSV、テスト結果（TRX・JUnit XML） | — |
| 構成管理部品 | Git、SVN、なし（フォルダ比較）。履歴・差分・行ごとの履歴を同じ形で返す | — |
| 外部連携 | PR・Issue、AI（クラウド／手元）。すべて設定で ON のときだけ読み込まれる | — |
| CLI `trace` | `scan` / `check` / `impact` / `report` / `cr` / `qa` / `config`（05 章） | 診断ツール の作り |
| 画面 | WPF の窓 + WebView2 + React（05 章） | 別の自作ツール / FocusCoach と同じテーマ、手順書の HTML 生成 |
| 配布 | 自己完結の配布フォルダ + `setup.cmd` | `publish.ps1` / `setup.ps1` |
| ログ | JSONL。ファイル名と件数のみ（08 章） | デバッグ・ログ仕様 |

### 差し替え部品の取り決め（MVP で形を決める）

| 部品 | 取り決めること | 状態 |
|---|---|---|
| 解析部品 | 返す形: 入口・呼び出し・データの読み書き・分岐。それぞれに「確実／推定」。C# 以外を足しても台帳と検査は変えない | 形は**決定**（0.23A、§2.5） |
| 読み取り部品 | 協議事項の列／印の対応を設定で変えられる（04 章 FN-09） | 設定のひな形は保存・再利用できる |
| 構成管理部品 | 履歴・差分・行ごとの履歴を Git / SVN / なしで同じ形で返す | MVP: Git・なし。SVN は拡張 2 |
| AI 接続 | CLI（サブスクリプション）/ CLI（API キー）/ API 直接 / 将来は手元の AI を切り替え可（06 章） | — |

## 2.2 動作環境

| 項目 | 内容 |
|---|---|
| OS | Windows 11（WebView2 ランタイムは標準で入っている）。他 OS は未決（U-02-2） |
| 実行基盤 | .NET 10（決定。07 章） |
| 画面 | WPF + WebView2 + React / TypeScript（Vite）（D-08） |
| 台帳の保存場所 | 既定は**作業フォルダの外**（ユーザーのデータフォルダ）。作業フォルダ内に置く場合も構成管理の除外設定を自動で付ける |
| ネットワーク | 不要（AI 補助・構成管理への登録・PR 書き込みを ON にしたときのみ使用） |
| 想定する対象 | 顧客のソースや社外秘の協議記録を扱う前提 |

## 2.3 外部への登録・送信の方針（D-05）

台帳や結果を手元の外へ出すことは、**すべて既定で OFF**。何も設定しなければ何も外に出ない。

| 項目 | 既定 | ON にしたとき |
|---|---|---|
| 台帳の保存場所 | 作業フォルダの外 | 作業フォルダ内の指定フォルダ。構成管理に登録してチームで共有できる |
| Git / SVN への登録 | しない（作業フォルダ内に置く場合も除外設定を自動で付ける） | 指定したフォルダだけを登録対象にする |
| GitHub などの PR・Issue への書き込み | しない | 指定したリポジトリだけ |
| AI 補助（クラウド） | 使わない | 送る範囲（関数単位など）を指定し、送った内容の記録を残す。手元で動く AI も選べるようにする |
| 元のソース・文書・Excel への書き戻し | しない | 事前に控えを取ってから（Excel の「状態」「関連 ID」列など） |
| 利用状況の送信 | **なし（常に）** | — |

設定の状態は `trace config` で一覧できる。

### 2.3.1 画面（WebView2）からの外向き通信の遮断（決定 0.27A、R-07）[仮案-30]

**WebView2 は何も設定しないと、窓自身が Microsoft へ通信し（更新の確認・設定の取得・SmartScreen への URL の送信・`wpad` の名前解決）、ページは外へ何でも出せる**（実測。[結果](../review/webview2-network-2026-11-07.md)）。上の「何も設定しなければ何も外に出ない」を守るため、**画面の窓は次の 4 層を常に入れる**（設定で切れない。開発用のデバッグ版だけ DevTools を許す）。

| 層 | 内容 | 止めるもの |
|---|---|---|
| 起動引数（`AdditionalBrowserArguments`） | `--disable-background-networking --disable-component-update --disable-domain-reliability --disable-sync --no-pings --disable-quic --disable-features=msSmartScreenProtection,OptimizationHints` **と** `--proxy-server=http://127.0.0.1:9`（つながらないプロキシ） | 窓自身の通信（要求を作らない＋出口を塞ぐ。**両方が要る**）。ページのループバック以外への通信。UDP の端点（Chromium の DNS クライアントと QUIC）もなくなる |
| WebView2 の設定 | DevTools・既定のコンテキストメニュー・ブラウザのショートカット・自動入力・パスワード保存・組み込みのエラーページ・ステータスバーを無効、`IsReputationCheckingRequired = false` | SmartScreen（遷移した URL を送る） |
| 遮断のハンドラ | `AddWebResourceRequestedFilter("*", All)` ＋ `WebResourceRequested`（配信ホスト以外は 403）、`NavigationStarting`・`FrameNavigationStarting`（取り消し）、`NewWindowRequested`（処理済みにする）、`DownloadStarting`（取り消し）、`PermissionRequested`（拒否）。**`WebMessageReceived` の `e.Source` が配信ホストでなければ捨てる** | ループバックを含むページの外向き（WebSocket を除く） |
| CSP（画面の `index.html` の `<meta>`。ビルドで差し込む） | `default-src 'self'; connect-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; worker-src 'self' blob:; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'` | WebSocket を含むページの外向き（`window.open`・トップレベルの遷移は対象外なので上の層が要る） |

- **どの 1 層にも抜けがある**（ハンドラは WebSocket を見ない、CSP は `window.open`・遷移を見ない、プロキシはループバックを通さない、設定は SmartScreen だけ）。全部入れると、窓自身の通信・ページの外向きの試行がすべて 0 になった。層を減らすときは、抜けを別の層が塞ぐことを `netcheck` で確かめる
- **画面はネットワークを一切使わない**。外への通信が要る機能（PR・Issue・AI。§2.3）は、**C# 側だけ**が行う（`HttpClient`。ブラウザのプロキシ指定の影響を受けない）。画面から C# へは JSON の契約だけ（[仮案-23]）
- **配信は仮想ホスト `trace.example`**（`SetVirtualHostNameToFolderMapping`。ポートを開かない）。`Deny` は「他のオリジンからこのフォルダの資源を読む許可」の扱いで、**外向き通信は止めない**。`.local` は使わない（mDNS で遅い）
- **回帰検査**: WebView2 Runtime の更新後と、画面・遮断を変えたときに `netcheck`（window-spike、`prototype/window-spike/netcheck/`）で、窓自身の通信が 0・ページの試行が 0 であることを確かめる（R-08・R-17 と併せる）。実パケットのキャプチャ（pktmon、管理者権限）は未実施。手順は検討書 §4
- **デバッグのポートは開発版だけ**（`--remote-debugging-port`。環境変数 `TRACELOOP_DEV=1` と `TRACELOOP_DEBUG_PORT=<番号>` の**両方**が要り、ループバックのみ。**処理は製品版のビルドにも入っている**（条件付きコンパイルはしていない。0.83J で仕様を実装に合わせた。製品版から外すかは公開後に決める）。08 章 §8.4）。「ポートを開かない」の例外はこれだけ
- 起動引数のプロキシは、ブラウザ単体のモード（[仮案-23] の `localhost` の HTTP/WebSocket の入口）を足す場合は別の遮断が要る（ポートを開く経路）。そのとき決める

## 2.4 ディレクトリ構成（計画）

コードの置き場所の計画。プロジェクトファイルは 07 章でスタックを確定してから作る。

```
SprintEye/
├─ CLAUDE.md  README.md  .gitignore  .gitattributes
├─ docs/    spec/ (本仕様書)  background/ (入力資料)  adr/  review/  plan.md  Version.md
├─ src/     [計画] Core / Application / Analysis.CSharp / Readers / Scm / Integrations / Cli / Host(WPF+WebView2) / Ui(React)
├─ tests/   [計画] *.Tests、scenarios/ (台帳操作のシナリオ。headless で検証)
├─ samples/ 架空の Q&A 表・台帳の例（FocusCoach 題材）
├─ scripts/ [計画] publish.ps1 / setup.ps1 / manual 生成
└─ prototype/ [必要になったら] 使い捨ての検証（関係図の試作、Roslyn の入口抽出など）
```

## 2.5 解析部品の返す形（決定 0.23A、U-02-1・R-03）[仮案-25]

解析部品（言語ごとに 1 つ）が返す形は **`analysis/1`**（機械可読の定義は [schema/analysis.schema.json](schema/analysis.schema.json)）。台帳・検査・洗い出しはこの形にだけ依存するので、C# 以外の解析部品を足しても台帳と検査は変えない。SQLite に入れる（作り直せる控え。03 章 §3.6.11）。台帳に流れる語（`kind`・`certainty`・`input.level`）は台帳の語（日本語）、内部の値（`via`・`access`）は英語の識別子。

| 部分 | 中身 |
|---|---|
| `analyzer` | `id`（例 `csharp-roslyn`）・`version`（出力の意味が変わったら上げる）・`engine` |
| `source` | 解析したソースの版: `root`・`vcs`・`rev`・`dirty`・`tree`（解析したファイル群のハッシュ。同じ値なら同じソース） |
| `input` | **解析の入力の診断**: `level`（良好／低下／不良）、呼び出しの数・未解決の数、プロジェクトごとの解決の内訳・コンパイラのエラー ID の件数・再現できなかった入力の注記 |
| `symbols` | 記号（関数・型・ファイル・XAML 要素など）。`symbol`（C# は Roslyn のドキュメントコメント ID）・`kind`・`file`（root からの相対）・`hash`（`v1:`）・`tokens`（本体のトークン数）・`fp`（本体の指紋。anchor の追跡で類似度を測る。SQLite のみ。03 章 §3.6.14）・`lines`（表示用。台帳には保存しない）・`container` |
| `entries` | 入口。`symbol`・`kind`（03 章 §3.6.4 の語）・`certainty`・`evidence`（なぜ入口か 1 行） |
| `calls` | 呼び出しの辺。`from`・`to`・`certainty`・`via`（direct／event／dispatch／ambiguous／delegate／reflection／config）・`count` |
| `data` | データの読み書き。`symbol`・`target`（記号 ID、または `table:`／`file:`／`config:`）・`access`（read／write／both）・`certainty` |
| `branches` | 分岐。`symbol`・`kind`・`locator`（条件を人が読める形で）。MVP から出す（粒度は U-04-1 決定: 関数単位＋大きい関数だけ分岐単位。04 章 §4.2 手順 6）。`kind` は if・switch・loop・catch・ternary・other、`locator` は条件を人が読める形（行番号なし） |

**確実／推定の規則**

- **確実**: 1 つに解決でき、実体が決まる呼び出し・データのアクセス・入口
- **推定**: 候補が複数（`ambiguous`）、仮想・抽象・インターフェース経由（`dispatch`。宣言先への辺は付けるが、実行時の実体は別）、デリゲート・リフレクション・設定や文字列で決まるもの。UI では必ず「推定」と分けて表示する
- 人が確かめた結果（確認済み・手動・却下）は解析の出力ではなく台帳のつながり（03 章 §3.6.8）に持つ

**決めたこと**

- **生成コードの記号**（WPF の `App.g.cs` の `Main` など）も `symbols` に `generated: true` で入れ、`file` は生成物（obj）ではなく**元のソース（XAML）**にする。台帳の anchor にできるようにするため
- **宣言のない記号**（トップレベルステートメントの `<プロジェクト>.<Main>$`）は `synthetic: true` の擬似の記号にする
- **入力の品質 `level`** は未解決の呼び出しの割合で決める [仮案-26]: 1% 未満＝良好、5% 未満＝低下、それ以上＝不良。計測（FocusCoach）: 入力を再現した場合 0.1%、再現しない旧方式は 24% 前後。**低下・不良のときは洗い出しの結果に警告を付け**、候補の網羅が下がっている可能性を示す
- 診断の注記にはファイル名・パッケージ名・件数だけを入れる（ソースや協議の内容は入れない。08 章のログの規則と同じ）

**試作での確認**（[input-spike の `--emit`](../../prototype/input-spike/)、FocusCoach）: 記号 596・入口 25・呼び出し 1223 本（確実 1205・推定 18。推定は仮想・インターフェース経由）・データ 2010 件、出力 827 KB、約 9 秒。定義のスキーマで検査してエラー 0、`calls`・`entries`・`data` の記号はすべて `symbols` にある。**限界**: 仮想呼び出しの「実行時の実体の候補」（上書き・実装への推定の辺）、デリゲート・リフレクション、DB・ファイル・設定へのデータの読み書き、分岐は試作では出していない。

**製品の解析部品（0.45A、MVP 順 2a・2b）**: `src/TraceLoop.Analyzer.CSharp`（`CSharpAnalyzer.Analyze` / `SourceTree`。`Id=csharp-roslyn`・`Version=1.0.0`・指紋 `tokenbag/1`）。試作 `prototype/input-spike` と同じ入力の再現（csproj からの TFM・暗黙の using・参照パック・assets.json・推移的な ProjectReference・XAML の合成・ソース生成）を製品に移した。FocusCoach のクリーンな取り出しで、記号・入口・呼び出し・データ・入力・ソースの版が試作と**差 0**。分岐（`branches`）も出す（種類と条件の 1 行。行番号は持たない）。`trace scan --reverse` が結果を索引に保存する（§3.6.15）。隠しコマンド `trace analyze <フォルダ> [--root-name <名>] [--out <ファイル>]` は analysis/1 の JSON を出す（golden 検査・デバッグ用。出力には関数名が入る）。golden は `samples/csharp-mini/check.py`（製品の CLI を呼ぶ）。

**csproj の読み方（0.88A、解析部品の版 1.2.0）[仮案-77]**:
- TFM: `TargetFramework` があればそれ（MSBuild と同じ優先）。`TargetFrameworks` だけなら**先頭を主**にする（PC にある参照で選ばない。どの PC でも同じ結果にするため）。残りの TFM は、主に入らないファイルだけを別のコンパイルで足す（共有のファイルは主だけで数える。`#if` の別の側は次の項）。`input.projects` には TFM ごとに 1 行出る。
- `#if` の別の側（0.91A、解析部品の版 1.3.0）[仮案-83]: `#if` のあるファイルは、残りの TFM のうち有効になるコードが違うものだけ、もう一度読む。足すのは**無い関数・1 つに解決できた呼び出し・読み書き・語**だけ。件数・未解決の数・入力の品質・同じ関数の指紋（hash）・行・呼び出しの回数は、主の TFM のまま変えない（台帳の関数のつながりを動かさないため）。読んだファイル数を `input.projects` の注記に出す。どの TFM でも無効な側（`#if DEBUG` の逆など）は今も読まない。
- 条件（`Condition`）: `'…' == '…'`・`!=` と And / Or を、選んだ TFM・Debug・AnyCPU とそれまでに読んだ設定で評価する。括弧・関数・知らない変数は評価できないとし、設定は読まず・項目は読んで、どちらも入力の注記に出す。
- ファイル: 既定の `**/*.cs` に `Compile` の Include / Remove を書いた順に当てる。フォルダの外のリンクは持ち主 1 つだけで数える（そのファイルをフォルダに持つプロジェクト、無ければ最初にリンクしたもの）。
- 参照: `FrameworkReference`（ProjectReference の先からも流れる）・Web SDK の ASP.NET Core。参照パックは SDK → NuGet のキャッシュ → 共有ランタイムの順に探す。netstandard は参照パックか `NETStandard.Library`、無ければ .NET の参照パックで代用（注記）。
- 読まないもの: `.targets`・`Import`・`Choose`・`Directory.Packages.props`（版が無ければキャッシュの最新）・.NET Framework（`net48` など）。

**洗い出しの素材（0.46A、解析部品の版 1.1.0）**: `symbols[]` に任意の項目 `terms`（本体の語。小文字・重複なし・空白区切り。文字列リテラルを含む）・`comment`（コメント。小文字）・`types`（本体が参照するユーザー定義の型）・`wire`（配線の規則: フレームワークの基底の上書き `On*`・`ExecuteAsync`、`Main`、イベント購読が 3 つ以上）を足した（スキーマ `analysis.schema.json` も更新）。洗い出し（spec 04 §4.3）は analysis/1 のこれらの項目だけに依存し、言語ごとの解析部品が同じ意味で埋めれば、言語を足しても洗い出しは変えない。

## 未決事項

| ID | 内容 | 状態 |
|---|---|---|
| ~~U-02-1~~ | ~~解析部品が返す形~~ | **決定（0.23A、§2.5）**。残り: 仮想呼び出しの実体の推定の辺・分岐・DB/ファイル/設定のデータ |
| U-02-4 | **テストの関数の識別**: `analysis/1` が、関数が「テスト」であること（xUnit の `[Fact]`・`[Theory]` など。テスト SDK の参照を持つプロジェクト・`*Tests.cs`）を返す `role` を持つか。「既存のテストを候補に出す」（04 章 §4.2）に要る。現状はテスト → 対象の呼び出しの辺は返るが、どの関数がテストかは分からない（R-19 で発見。別の C# の題材 のテストは 19+ 関数） | 未決（中） |
| ~~U-02-2~~ | ~~配布範囲（自分だけ／社内配布）と対象 OS（Windows のみ／他も）。WebView2 は Windows 専用（検討記録 #9）~~ | **決定（2026-11-08、台帳の協議 Q2611_004）**: **社内配布・Windows のみ**（案 B）。WebView2 前提のまま、使う人を増やす。配布・更新・サポートの用意が要る（変更要求「実データでの検証と配布」） |
| ~~U-02-3~~ | C# 解析部品の「プロジェクト設定の再現」（`ImplicitUsings`・`Nullable`・`LangVersion`、NuGet 参照、ソースジェネレーター、トップレベルステートメントの入口、WPF の参照・XAML・生成コード） | **決定（0.22A）**: 自前の読み取りによる**段階的な再現**。参照パック（無ければ共有ランタイム）→ NuGet（`project.assets.json`、無ければ `~/.nuget` + nuspec）→ 生成コード（`obj` の本物、無ければ XAML から合成）→ 参照パックのソースジェネレーター。同名アセンブリは版が高いほう、暗黙 using は SDK ごと、トップレベルステートメントは擬似関数で拾う。クリーンな取り出しから本物のビルドと同じ関数・辺になった（エラー 0）。**第 2 題材（別の C# の題材、0.39A・R-19）で 4 つの穴を発見・修正**: ①**プロジェクト参照は推移的**（A → B → C のとき C も渡す。これが最大。FocusCoach は参照が浅く気づかなかった）②Worker・Web の SDK は出力種別の既定が Exe ③Worker SDK の暗黙 using（Microsoft.Extensions の 4 つ）④Worker の常駐処理（`BackgroundService.ExecuteAsync` の上書き）を入口（周期処理）に。`nameof` は呼び出しとして数えない（入力の品質の集計から除く）。**残り**: 複数 TFM・中央管理のパッケージ・`Compile` の Include/Remove・Web SDK・NuGet 経由のジェネレーター・SDK/ランタイムの探索（自己完結の配布で `DOTNET_ROOT`・PATH・レジストリ）・NuGet 未取得の PC の扱い・`ProjectReference` の `PrivateAssets`/`ReferenceOutputAssembly`・.sln・Web SDK の暗黙 using と出力種別。[結果](../review/input-reproduction-2026-11-07.md)・[第 2 題材](../review/input-reproduction-second-subject-2026-11-07.md) |
