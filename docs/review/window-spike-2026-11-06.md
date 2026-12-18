# 窓の試作の結果（実装の順 0）

- 日付: 2026-11-06 / 検証プロト: [prototype/window-spike](../../prototype/window-spike/)
- 環境: .NET SDK 10.0.403、WebView2 Runtime 156.0.4314.58、`Microsoft.Web.WebView2` 1.0.4314.35、`System.CommandLine` 2.0.14

## 結論

**WPF + WebView2 の構成と、JSON の橋渡しは、そのまま段階 1 に使える。** 自己検査 11 項目が 3 回とも全部通った（終了コード 0）。07 章 §7.1 の「窓」「CLI」の未検証を解消し、画面と C# の契約を [仮案-23] として置く（05 章 U-05-2）。

## 確かめたこと

| 項目 | 結果 |
|---|---|
| 仮想ホストで配信（`https://trace.example/`、`Deny`） | OK。**ポートを開かない**（窓を開いた状態で、プロセスと WebView2 の子プロセスの待ち受けソケットは 0。UDP の端点が 1 つあるのは Chromium のネットワーク部品と見られる） |
| ES モジュール・`fetch` で配信フォルダの JSON | OK（Vite の成果物と同じ読み込み方） |
| 往復の速さ（ping 100 回） | 中央値 0.1〜0.2 ms、p95 0.2〜0.3 ms。画面の操作には十分 |
| 並行 20 件の id 対応、エラー応答、未知の type、進捗通知（5 回→結果） | OK |
| 日本語・絵文字・サロゲートペア・改行・`\u0000` の往復 | 壊れない |
| 大きなメッセージ（4 MB。C#→JS 50〜66 ms、JS→C#→JS 70〜90 ms） | OK。システムマップの全データを 1 回で送れる規模（05 章 §5.5 の規模）に収まる |
| 終了後の後始末 | window-spike・WebView2 の子プロセスとも残らない |
| System.CommandLine 2.0.14 | `Run(args, out, err)` の形で、サブコマンド・引数・オプション・終了コードが動く。`InvocationConfiguration` で出力先を差し替えられる＝テストから呼べる |
| ヘッドレスの自己検査 | 窓を画面の外（-32000）に開き、JS が自己検査して結果を C# に返し、JSON を標準出力に出して終了。AI／CI 前の確認に使える（対話できるデスクトップのセッションは要る） |

## 注意点（実装時の落とし穴）

1. **WebView2 の初期化は `Application.Run` の中（`Startup` イベント）で行う**。`Run` の前に `EnsureCoreWebView2Async` を呼ぶと「event loop has started running 前は使えない」で失敗する
2. WPF の暗黙の using に `System.IO` は入らない（`TextWriter` などは明示する）
3. **Windows のコンソールは既定で CP932**。標準出力をリダイレクトすると日本語が文字化けするので、`Console.OutputEncoding` を UTF-8（BOM なし）にそろえる。ログ（JSONL）も UTF-8 で書く
4. 窓は専用の STA スレッドで動かす（`Main` は async のまま）
5. 利用者データ（キャッシュ・プロファイル）は `%LOCALAPPDATA%\TraceLoopSpike\webview2` に置いた（ユーザーのブラウザとは別）。製品では名前を決めて固定する（U-01-2、07 章 U-07-4）
6. PowerShell の `Start-Process -PassThru` の `ExitCode` は、`WaitForExit(ms)` だけだと取れないことがある（シェルから確かめるときは直接実行する）

## 契約（[仮案-23]、05 章 U-05-2）

- 要求 `{"id":"1","type":"ping","payload":{}}` → 応答 `{"id":"1","ok":true,"result":{}}` または `{"id":"1","ok":false,"error":{"code":"E_X","message":"…"}}`
- 通知（C#→画面。進捗・台帳の変更）は `{"type":"progress","id":"<要求の id>","payload":{}}`。`ok` を持たないことで応答と区別する
- 画面は `window.chrome.webview.postMessage(object)` / `addEventListener('message')`。C# は `WebMessageAsJson` / `PostWebMessageAsJson`
- ブラウザ単体で開いたとき（`chrome.webview` なし）は、同じ契約の別の入口（localhost の HTTP/WebSocket）を後から足す。契約は同じ

## 追記: React・Cytoscape + ELK・起動時間（0.18A、2026-11-07）

`prototype/window-spike/ui`（React 18.3.1、Vite 7.3.7、Cytoscape 3.33.1、cytoscape-elk 2.3.0、elkjs 0.10.0）。成果物は `wwwroot-react/`（`npm run build` で作る。コミットしない）、`selftest --www wwwroot-react` で確認。自己検査 10 項目は全部通った（`.local` のままで 5 回、`trace.example` で 2 回）。

| 項目 | 結果 |
|---|---|
| Vite の成果物の配信（`base: './'`） | OK。そのまま仮想ホストで動く |
| 成果物の大きさ | 本体 2.06 MB（gzip 639 KB）、ELK の Worker 1.57 MB。ローカル配信なので許容 |
| Cytoscape + ELK layered（親子あり。主スレッド） | 50 関数 約 185 ms、200 関数 約 500 ms、500 関数 約 1.3 秒、**1000 関数 約 6.6 秒（画面が止まる）**。ELK stress の 200 関数は約 115 ms |
| ELK を Web Worker で実行（親子なし 1000 関数） | 配置 約 1.0 秒、主スレッドの最大の遅れ 30 ms。**Worker は仮想ホストから動く**。親子なしなので上の行と時間は直接比べられない |
| 再描画（拡大 60 回） | 約 16.7 ms/回（60 fps に張り付き）。画面の外の窓でも canvas に描かれている |
| 選択の React への伝達 | OK |
| 起動（プロセス開始から最初のメッセージまで） | React 版で **約 0.8〜1.0 秒**（プロファイルが既にある状態）。プロファイルなしの初回も `.local` の条件で差がなかった（2905 ms 対 2884 ms）。`.local` をやめた後のプロファイルなしの初回は未計測 |

**判断**:

- [仮案-03] の部品（React + Cytoscape + ELK）は、**関係図（フローチャート型の図）には使える**。ただし**配置は Web Worker で行う**（主スレッドで走らせると 1000 関数で画面が数秒止まる）。親子ありの配置を Worker で動かす部分は `cytoscape-elk` を通さず、`elkjs` の結果を座標として渡す形になる見込み（未検証）
- **システムマップ本体**はモックの SVG（泡・衛星・リング）のまま React で描く案が素直で、Cytoscape は関係図に使う。比較は実データ（実装の順 5）で行う

### 落とし穴（追加）

7. **仮想ホスト名に `.local` を使わない**。mDNS の解決待ちで、最初の読み込みが約 2 秒遅れる。`trace.local` → `trace.example` で、最初のメッセージまでが約 2.9 秒 → 約 0.9 秒になった（原因の特定は実測の前後比較による）
8. プロファイルのフォルダは、プロセスの終了直後は WebView2 が `lockfile` を掴んでいて消せないことがある（直後の削除は失敗した）。アンインストール・プロファイルの初期化の手順は待ちが要る

## 残り（未検証）

- 親子ありの ELK 配置を Web Worker で動かして Cytoscape に渡す形
- 実際の画面サイズ・DPI・WebView2 Runtime 未導入の PC での案内（配布の `setup`）
- 対話できるデスクトップのない環境では自己検査は動かない（Linux の CI は `Bridge` の単体テストのみ）
