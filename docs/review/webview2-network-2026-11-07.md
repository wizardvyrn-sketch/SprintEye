# WebView2 の外向き通信の実測と遮断（R-07、[仮案-30]）

2026-11-07 / 0.27A。試作は [prototype/window-spike](../../prototype/window-spike/)（`probe` コマンド、`Hardening.cs`、`wwwroot-probe/`、`netcheck/`）。仕様への反映は [spec 02 §2.3.1](../spec/02-components-environment.md)。

## 1. 何を確かめたか

D-05「何も設定しなければ何も外に出ない」を、**WebView2 を含めて**確かめた（[レビュー §3.1](software-review-2026-11-07.md)）。2 つの問い:

1. **窓が自分で外へ通信するか**（ブラウザ部品の背景の通信）。窓の試作で見つけた UDP の端点の正体は何か
2. **画面（ページ）が外へ出ようとしたとき、止められるか**（将来の画面の不具合・依存パッケージの混入・埋め込まれた文字列の悪用を想定）

## 2. 方法（実パケットではなく、3 つの独立した見え方）

**管理者権限がないため pktmon（パケットキャプチャ）は使えなかった。**代わりに独立した 3 つで見た。どれも「外へ出ようとしたか」を直接見る:

| 見え方 | 何が見えるか |
|---|---|
| OS のソケット（`netstat` を 150ms ごと） | window-spike と WebView2 の全子プロセスの TCP/UDP（待ち受け・接続先）。実際に張られた接続 |
| Chromium の NetLog（`--log-net-log`） | 全ての要求の URL、名前解決したホスト、UDP ソケットの接続先、QUIC |
| ループバックの受け手（`sink.py`） | ページが「出よう」とした要求が実際に届いたか（正解） |

ページ側の試行（`probe.js`）: `fetch`・`XMLHttpRequest`・`<img>`・`sendBeacon`・`WebSocket`・`<script>`・`<iframe>`・実在しないホスト（`probe.invalid`、名前解決だけ）、最後に `window.open` とトップレベルの遷移。送り先はこの PC 自身（`127.0.0.1`、さらに LAN の IP＝ループバックでない宛先）。インターネットへは出していない（出た通信は WebView2 自身のものだけ）。

層を入り切りして比べた（`--harden`）: `flags`（起動引数のうち背景の通信を止めるもの）、`proxy`（つながらないプロキシを指す）、`settings`（WebView2 の設定）、`filter`（`WebResourceRequested`・`NavigationStarting`・`NewWindowRequested` などの遮断）、CSP（ページの `<meta>`）。プロファイルは空から（初回）と既存（2 回目）。

## 3. 結果

### 3.1 何もしない場合（`SetVirtualHostNameToFolderMapping` の `Deny` だけ）

**D-05 の前提は崩れた。WebView2 は何も設定しないと Microsoft へ自分で通信する**（初回プロファイル、20 秒保持）:

| 通信先 | 何か |
|---|---|
| `edge.microsoft.com`（`/componentupdater/`）、`msedge.b.tlu.dl.delivery.mp.microsoft.com` | コンポーネントの更新の確認とダウンロード |
| `config.edge.skype.com`（`clientid` つき） | 設定の取得（クライアント識別子を送る） |
| `nav-edge` / `data-edge` / `telem-edge.smartscreen.microsoft.com` | SmartScreen（遷移した **URL を送る**）・設定・テレメトリ |
| `wpad`（プロキシ自動検出の名前解決） | 社内ネットワークへ名前解決が出る |

- 2 回目（既存プロファイル）でも、更新の確認・SmartScreen・設定の取得は出る（初回ほど多くないだけ）
- **UDP の端点の正体**: Chromium の**自前の DNS クライアント**（ネームサーバーの 53 番への UDP ソケット）と **QUIC**（Microsoft の 443 番への UDP）。`window-spike` 本体（dotnet）の通信は 0。TCP の待ち受けも 0
- **ページは何でも外へ出せる**: 9 種すべての試行が送り先に届いた（`fetch`・`XHR`・画像・ビーコン・WebSocket・`script`・`iframe`・`window.open`・トップレベルの遷移。ほかにブラウザが自動で `favicon.ico` を取りに行く）。LAN の IP でも同じ。**`Deny` は「他のオリジンの資源を読む許可」で、外向きを止めるものではない**（レビューの指摘どおり）

### 3.2 層ごとの効き方

| 層 | 窓自身の通信（Microsoft へ） | ページの試行（ループバック） | ページの試行（LAN の IP） |
|---|---|---|---|
| なし | 出る（上の表） | **9/9 届く** | 9/9 届く |
| `flags` のみ | **0**（ただし `wpad` と `probe.invalid` の名前解決の試みが NetLog に出ている。OS のソケットには出なかった） | 9/9 届く | — |
| `proxy` のみ | 接続は 0（要求は試みるが、つながらないプロキシで失敗） | 9/9 届く（ループバックはプロキシを通らない） | — |
| `flags` + `proxy`（`args`） | **0**（名前解決・UDP の端点も 0） | 9/9 届く | **0/9（WebSocket も）** |
| `settings` のみ | SmartScreen の 3 つだけ止まる。更新・設定は出る | 9/9 届く | — |
| `filter` のみ | 窓自身の通信は止まらない（SmartScreen は取り消した遷移の分も出る） | **8/9 止まる。WebSocket だけ届く** | 同じ（WebSocket だけ届く） |
| CSP のみ | 窓自身の通信は止まらない | `fetch`・`XHR`・画像・ビーコン・WebSocket・`script`・`iframe` は止まる。**`window.open` とトップレベルの遷移（2/9）は届く**（CSP の対象外） | — |
| **全部（`args` + `settings` + `filter`）** | **0** | 届くのは WebSocket のみ | **0/9** |
| **全部 + CSP** | **0** | **0/9** | — |

読み取り:

- **窓自身の通信を止めるのは起動引数だけ**。`flags`（要求をしない）と `proxy`（しても出ない）は役割が違い、**両方入れて初めて**要求・名前解決・UDP が 0 になる（`flags` だけでは `wpad` などの名前解決が残り、`proxy` だけでは要求の試行が残る）
- **ページの外向きは重ねて止める**: 起動引数のプロキシ（ループバック以外）＋ `filter`（ループバック含め、WebSocket 以外）＋ CSP（WebSocket を含む `connect-src`、`window.open` 以外）。**どの 1 つでも抜けがある**（`filter` は WebSocket を見ない、CSP は `window.open`・遷移を見ない、プロキシはループバックを通さない）。全部入れて 0
- ループバックへの試行は、この PC 上の別のプロセス（開発中の画面サーバー、他のアプリ）に届き得る。**CSP と `filter` で止める**（プロキシでは止まらない）
- 窓自身の通信の発生時刻は実行ごとにばらつく（更新の確認が 20 秒の中で出たり出なかったりした）。**止まっている根拠は「0 だった」ではなく、起動引数が要求自体を作らないことと、プロキシが出口を塞ぐことの 2 つの仕組み**

### 3.3 CSP の下で React 版が動くか

`default-src 'self'; connect-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; worker-src 'self' blob:; frame-src 'none'; object-src 'none'; base-uri 'none'; form-action 'none'` を React 版（Cytoscape + ELK + Web Worker）の `index.html` に足して自己検査: **10 項目全部通った**（Worker は `blob:`、`eval` は不要）。`style-src 'unsafe-inline'` は React のインラインスタイル用。

## 4. 限界

- **実パケットのキャプチャ（pktmon）は未実施**（管理者権限が要る）。OS のソケット・NetLog・受け手の 3 つが一致したが、WebView2 とは別のプロセス（WebView2 Runtime の更新サービス `MicrosoftEdgeUpdate`、OS の機能）の通信は見ていない。**確かめたい場合**（管理者の PowerShell）: `pktmon start --capture --comp nics -f out.etl` → `netcheck.ps1` を `-Harden all` で実行 → `pktmon stop` → `pktmon etl2txt out.etl`。window-spike の宛先（Microsoft の IP・DNS）が無いことを見る
- 1 台の PC・1 つのネットワークで、WebView2 Runtime 156.0.4314.58 の挙動。更新の確認の間隔や内容は版で変わる。**Runtime の更新後に `netcheck` をもう一度走らせる**ことを回帰検査にする（R-08・R-17 と併せる）
- 起動引数の `--disable-features=msSmartScreenProtection,OptimizationHints` の効き目は未分離（`flags` 全体で 0 になったことだけ確認。個別の寄与は未測定）。プロキシが塞ぐので、効かなくても外へは出ない
- `WebMessageReceived` の `e.Source`（メッセージの出どころの検査）と DevTools 無効化の効果は、この実験では測っていない（仕様に入れたのは設計。実装時にテスト）
- 製品の窓は 1 つ。ブラウザ単体（`localhost` の HTTP/WebSocket、[仮案-23]）のモードを足すと、別の経路（ポートを開く）の遮断が要る

## 5. 副産物（試作の整理）

- `Program.cs` のコメント「`Deny` = ページから他のオリジンへのアクセスを許可しない」は誤り（上記）。直した
- window-spike に `probe` コマンドと `netcheck/`（`netcheck.ps1`・`matrix.ps1`・`sink.py`・`analyze.py`）を足した。管理者権限なしで、窓の外向き通信を層ごとに実測できる。**出力（NetLog・ソケット）には通信先が入るのでコミットしない**（作業用の場所へ）
- PowerShell 5.1 は BOM なしの UTF-8 を ANSI として読むので、`.ps1` に日本語を書くと壊れることがある（`matrix.ps1` は ASCII のみにした）
