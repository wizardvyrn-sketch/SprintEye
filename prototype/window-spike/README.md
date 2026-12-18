# window-spike（使い捨て）

WPF + WebView2 の JSON 橋渡し、画面の配信（`SetVirtualHostNameToFolderMapping`）、System.CommandLine の確認（実装の順 0、spec 05 §5.6.3 / 07 §7.1）。MVP のコードではない。

```
dotnet build -c Release
dotnet bin/Release/net10.0-windows/window-spike.dll selftest   # 窓を画面の外に開いて自己検査。結果の JSON を標準出力に、終了コード 0=成功 1=失敗 2=時間切れ/起動失敗
dotnet bin/Release/net10.0-windows/window-spike.dll open        # 手で確かめる(ボタンで自己検査・ping)
dotnet bin/Release/net10.0-windows/window-spike.dll echo "文字"   # CLI だけ(窓なし)
```

- `Bridge.cs` は窓の型に依存しない純粋な部分（契約と振り分け）。要求 `{id,type,payload}` → 応答 `{id,ok,result|error}`、通知 `{type,id,payload}`（`ok` なし）。Core に移して Linux でテストできる形
- `Program.cs` の `Run(args, out, err)` はテストから呼べる形
- `wwwroot/` が `https://trace.example/` として配信される（ポートは開かない）。画面は ES モジュールで読む（Vite の成果物と同じ読み込み方）
- 自己検査は対話できるデスクトップのセッションが要る（窓を作るため）。Linux の CI では動かない。CI では Bridge の単体テストだけ

結果と分かったことは [docs/review/window-spike-2026-11-06.md](../../docs/review/window-spike-2026-11-06.md)。

React 版（React + Vite + Cytoscape + ELK）:

```
cd ui && npm ci && npm run build && cd ..      # wwwroot-react/ を作る(コミットしない)
dotnet build -c Release
dotnet bin/Release/net10.0-windows/window-spike.dll selftest --www wwwroot-react --timeout-ms 90000
```

外向きの通信の実測（R-07、[docs/review/webview2-network-2026-11-07.md](../../docs/review/webview2-network-2026-11-07.md)）:

```
dotnet bin/Release/net10.0-windows/window-spike.dll probe --harden all --page probe-csp.html --netlog out.json --data <空のフォルダ>
powershell -File netcheck/netcheck.ps1 -Name base -Python <python.exe> -OutRoot <出力先> [-Harden all|args|flags|proxy|settings|filter] [-Page probe-csp.html] [-Cold] [-SinkHost <LAN の IP>]
python netcheck/analyze.py <出力先>/base [--detail]
```

- `probe`: 窓を画面の外に開き、`wwwroot-probe/probe.js` が外向きの試行（fetch・XHR・画像・ビーコン・WebSocket・script・iframe・名前解決・window.open・遷移）を行う。`Hardening.cs` の層を `--harden` で入り切りできる
- `netcheck/`: OS のソケット（netstat）・Chromium の NetLog・受け手（`sink.py`）の 3 つで実測する。管理者権限は不要。`matrix.ps1` は層の組み合わせを順に走らせる。**出力には通信先が入るのでコミットしない**。`.ps1` は PowerShell 5.1 が BOM なしを ANSI で読むので日本語を避ける（`netcheck.ps1` はコメントのみ日本語で動いているが、`matrix.ps1` は ASCII）

契約 v1（R-09、[spec 05 §5.7](../../docs/spec/05-ui-cli.md)）:

```
dotnet bin/Release/net10.0-windows/window-spike.dll bridge-test                                  # C# の headless テスト(窓なし。42 件)
dotnet bin/Release/net10.0-windows/window-spike.dll gen-ts --out ui/src/contract.generated.ts    # 登録から TypeScript の型を生成
dotnet bin/Release/net10.0-windows/window-spike.dll bridge-transcript --out ui/test/transcript.json  # 本物の出力の記録(適合テストの入力)
cd ui && npm test && npm run typecheck                                                            # クライアントの Node テスト(18 件)と型の検査
```

- `Contract.cs`（型・エラーコード・既定値）、`Bridge.cs`（hello・cancel・時間切れ・コミット点・排他・厳密な型）、`LegacyHandlers.cs`（診断用の要求）、`BridgeTest.cs`（テストと記録）、`TsGen.cs`（生成）、`ui/src/client.ts`（画面側）
- `ui/src/contract.generated.ts` と `ui/test/transcript.json` は生成物だが、テストの入力としてコミットする。登録を変えたら再生成する（CI では生成して `git diff --exit-code`）。登録に診断・テスト用の要求（`hang`・`busy` など）が入っているのは試作のため

デバッグの道具（R-11、[spec 08 §8.4](../../docs/spec/08-debug-logging.md)）:

```
cd ui && npm run dev -- --port 5199                       # Vite の開発サーバー。http://localhost:5199/dev.html が模擬の転送層で動く
TRACELOOP_DEV=1 dotnet bin/Release/net10.0-windows/window-spike.dll probe --url "http://localhost:5199/dev.html?mock=1" --debug-port 9444 --hold-ms 60000
python scripts/dbg.py --port 9444 snap                     # ui + errors + bridge(契約の状態)。ほか ui / errors / bridge / eval "式"
```

- `--debug-port` は環境変数 `TRACELOOP_DEV=1` が無いと拒否される（ループバックのみ。終了で閉じる）。`dbg.py` は `pip install websockets` が要る
- `ui/src/transport.ts`: 本物（`webviewTransport`）と模擬（`mockTransport`）。`ui/src/dev.ts`・`ui/dev.html`: 画面だけの開発ページ。`client.debugState()` は種類・結果・コード・所要だけを返す開発用の調査口
- `npm test`（クライアント 18 件（うち 9 件は本物の C# 出力の記録の適合）+ 模擬の転送層 5 件 = 23 件）、`npm run typecheck`

描画・配置の比較（R-16、[結果](../../docs/review/map-rendering-2026-11-07.md)）:

```
cd ui && npm run dev -- --port 5199
TRACELOOP_DEV=1 dotnet bin/Release/net10.0-windows/window-spike.dll probe --url "http://localhost:5199/bench.html" --debug-port 9460 --hold-ms 170000 --timeout-ms 175000
python scripts/dbg.py --port 9460 eval "window.__bench?.done ? JSON.stringify(window.__bench) : 'wait'"
```

- `bench.html?`（既定）= 親子ありの ELK（Worker と主スレッド、50〜1000 関数）＋ 描画 4 方式（SVG＋JS・SVG＋CSS・Canvas2D・Cytoscape）。`?big=1` は要素を 4,400〜8,800 に増やす。`?big=1&elkopts=1` は 1000 関数での ELK の設定の比較、`?real=1` は実際の呼び出し関係（`ui/public/bench-graph.json`。コミットしない）での比較

CI（R-17、[準備](../../docs/review/ci-2026-11-07.md)）:

- `selftest` は窓を作る前に前提を調べる。終了コード: 0 合格、1 失敗、2 起動失敗・時間切れ、**3 対話できるデスクトップがない、4 WebView2 Runtime がない**（CI は 3・4 を警告にして成功）。`SPIKE_FORCE_NONINTERACTIVE=1`・`SPIKE_FORCE_NO_WEBVIEW2=1` で再現できる
- 窓に依存しない契約の部分は [prototype/bridge-core](../bridge-core/)（`net10.0`）。ワークフローは `.github/workflows/ci.yml`、手元の通しは `powershell -File scripts\ci-local.ps1 -Python <python.exe>`

