# TraceLoop.App — 画面の窓（WPF + WebView2 + React）

台帳の画面。窓（C#）は WebView2 を載せて、React の画面を仮想ホスト名 `https://trace.example/` で配信する（ポートは開かない）。画面と C# の間は JSON の契約 v1 だけ（spec 05 §5.7）。画面が呼ぶ要求は `TraceLoop.Bridge` の `AppHandlers` が Core の操作に渡すので、CLI（`trace features` / `trace qa`）と同じ結果になる。

未決一覧は、案の有無に関わらず「この件の扱い」（回答・追加回答なしで進める・保留・取り下げ・案の追加。要求 `qa.answer` `qa.proceed` `qa.defer` `qa.withdraw` `qa.reopen` `qa.alt_add`）を出し、結論が出たときは止めているアイテムの待ちも解除できる（`qa.release`）。未決一覧の詳細には「決定の反映」（`qa.reflect`）と「関連する決定・波及先」（`ripple.get`・`qa.relate`・`qa.add`）も出る。台帳の概要には「点検」（`sweep.run`。`trace sweep` と同じ計算。何も書かない）が出る。

実装した画面: **はじめる**（台帳の作成から取り込みまでを順に進めるワークフロー。台帳なしで起動するとこれだけが出る。spec 05 §5.9）/ **システムマップ**（v0。台帳があるときの最初の画面）/ **台帳の概要** / **機能候補の確定** / **変更要求**（一覧・開発アイテム〔状態・確認済み〕・**振り分け**〔0.80A: 候補をまとめて対象／対象外／要調査に、記録した起点で洗い出しのやり直し。0.81A: 起点の編集〔語・機能・件数と警告・依頼文からの提案〕と、決定を未決に戻す〕・**動作確認**・完了・中止のタブ。動作確認は`trace verify check --cr` と同じ照合〔要求 `verify.check`・`verify.apply`〕、local.yml の `verify.statescope` が要る）/ **未決一覧**。

```
cd src/TraceLoop.App/ui
npm ci
npm run build                    # ui/dist を作る（コミットしない）
cd ../../..
dotnet build -c Release src/TraceLoop.App

# 実行ファイル: src/TraceLoop.App/bin/Release/net10.0-windows/TraceLoop.exe
TraceLoop.exe                                     # 台帳を探して開く。無ければ「はじめる」（プロジェクトを作る）から
TraceLoop.exe open --ledger <台帳のフォルダ>     # 台帳を開く（--ledger を省略すると TRACELOOP_LEDGER・現在のフォルダ・既定の置き場所の順）
TraceLoop.exe demo                                # 見本の台帳（架空。samples/）を一時の場所に作って開く（WebView2 の設定も毎回使い捨て。選んだ言語は残らない）
TraceLoop.exe selftest                            # 見本の台帳で窓を画面の外に開き、画面の主な操作を本物の経路で自己検査する（0=成功 1=失敗 2=時間切れ 3=対話できるデスクトップなし 4=WebView2 Runtime なし）
```

画面だけの開発（C# なし）:

```
cd src/TraceLoop.App/ui
npm run dev                      # http://localhost:5173/?mock=1 ... 模擬の転送層（src/mock.ts の架空のデータ）で動く
npm test                         # 画面の純粋なロジック（model.ts）、模擬の転送層を通る契約の確認、画面の部品テスト（screens.test.ts、jsdom）
```

- 契約の型は C# の登録から生成する: `dotnet run -c Release --project src/TraceLoop.Cli -- gen-ts --out src/TraceLoop.App/ui/src/contract.generated.ts`（CI は生成して `git diff --exit-code`）。手で編集しない
- `ui/src/client.ts`・`transport.ts` は試作（prototype/window-spike/ui）の契約クライアント。契約の適合テストは試作側にある
- **画面の外からの確認（0.66A、spec 05 §5.10）**: 押す・読む要素には HTML の `id` を付ける（UI Automation の AutomationId になる。`data-action` → `act-…`、`data-field` → `fld-…`、行は `q-<ID>` など）。役割も名前も無い `div` / `span` は UI Automation に出ないので、読む文は `Readout` で書く。同じ画面に何度も出る要素には付けない（自己検査が重なりを見る）。StateScope の定義はリポジトリの `statescope/`
- WebView2 の設定（プロファイル）: `open` は `%LOCALAPPDATA%\TraceLoop\webview2`（言語の設定が残る）。`demo`・`selftest`・`shots` は毎回 `%TEMP%\traceloop-wv2-…` を作り、閉じたら消す（消せなければパスをエラー出力に出す）
- 外向きの通信は止めてある（`Hardening.cs`。起動引数・設定・要求の振り分け。R-07）。開発用の `--url`・デバッグポートは環境変数 `TRACELOOP_DEV=1` のときだけ
- ログは台帳の外の `logs/`。画面の要求は `bridge` イベント（種類・結果・所要だけ。内容は書かない）
