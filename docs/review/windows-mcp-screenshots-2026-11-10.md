# Windows-MCP で、画面操作と手順書用の画面画像を取れるか（2026-11-10）

利用者の問い: 「Windows-MCP をセットアップしたら、Claude が画面操作や、手順書づくりに使える画面画像の取得をできるか。試して、画面画像つきの HTML の操作手順書を作ってみて」。

## 結論

1. **Windows-MCP は、すでにこの PC に入っていて動いている**（`uvx windows-mcp serve --transport stdio`。プロセス 5 本を確認。ツールは `Snapshot`・`Screenshot`・`Click`・`Type`・`App`・`FileSystem` など 20 余り）。**追加のセットアップは要らなかった**
2. **ただし、この回は Claude が画面を操作・撮影できなかった**。全部の呼び出しが `USER_CONTROL` で断られた（`ControlStatus` は `state: user`、世代 `34` のまま変わらず）
3. **理由（サーバーのソース `windows_mcp/desktop/control.py` の読み取り。実機の挙動での確認は未実施）**: Windows-MCP は**利用者の物理的なキー・マウス入力を監視**していて、利用者が操作中は Claude の操作を止める。**入力が 10 秒途切れると**「Claude に渡る」仕様。`ControlStatus.wait_seconds` はその残り秒数で、利用者が触るたびに 10 秒へ戻る。今回は、残りが 0 になっても `user` のまま戻らなかった（原因の推定: 乗っ取りの操作〔キーの組み合わせ〕の印が残った、または利用者が触り続けた）。`PowerShell` など別のツールは使えるので、MCP 側だけが止まっていた
4. **手順書の画像は、Windows-MCP を使わずに作れた**: 窓（TraceLoop.exe）を**画面の外**で動かし、画面を手順どおりに操作しながら、WebView2 自身の描画を PNG で保存する（`TraceLoop.exe shots`。`CapturePreview`）。**デスクトップの操作・撮影が要らず、利用者の作業と競合しない**。同じ画像を何度でも再生成できる（版が変わったら撮り直す）。画像 14 枚 → `scripts/build-manual.py` が画像を埋め込んだ**自己完結の HTML 1 枚**にする

## Windows-MCP で撮れるもの・撮れないもの（見込み）

| | `TraceLoop.exe shots`（WebView2 の描画） | Windows-MCP（デスクトップの撮影・操作） |
|---|---|---|
| アプリの画面（HTML の中身） | ◎ 正確・再現可能・利用者と競合しない | ○ 撮れるが、利用者の操作と競合する |
| Windows 標準のダイアログ（フォルダ選択・ファイル選択・名前を付けて保存） | × 写らない（アプリの外の画面） | **◎ 写る・操作できる**（これが Windows-MCP の使いどころ） |
| 窓の枠・タスクバー・スタートメニュー | × | ○ |
| 実行の自動化（クリックして進める） | ◎（画面の DOM を直接操作） | ○（座標・要素 ID でクリック。入力は利用者の操作と競合する） |

## Windows-MCP で撮れるようにするには

- **Claude の作業中は、キーボード・マウスに触らない**（最低でも 10 秒は何も触れない状態にする）。作業中に触ると、その都度 `user` に戻る
- `ControlStatus` が `user` のまま戻らないとき: **Windows-MCP のサーバーを再起動**する（Claude のアプリを再起動する、または MCP の接続を入れ直す）。サーバーが起動し直すと、`ready` から始まる
- 設定: `~/.windows-mcp/config.toml` の `[control]`（`mouse_takeover_units`・`mouse_takeover_pixels`。既定 120）は、マウスの動きを「利用者の操作」とみなす大きさ。小さな揺れで頻繁に止まるときは値を上げる
- Claude 側の注意（`CLAUDE.md` の約束）: **合成キー入力でアプリを操作しない**（フォーカス奪取の事故）。Windows-MCP を使うときも、操作の対象は撮影・クリックに限り、利用者の作業中のウィンドウには触れない

## 手順書の作り方（現行）

```
TraceLoop.exe shots --out dist/shots      # 画面の外の窓で「はじめる」を操作し、PNG を作る（画像 14 枚。作業フォルダ C:\TraceLoopDemo は終了時に消える）
python scripts/build-manual.py            # 画像を埋め込んだ HTML 1 枚（dist/TraceLoop-manual.html）
powershell -File scripts/publish.ps1 -Manual   # 配布物にも TraceLoop-manual.html を入れる
```

- 画面に出るパスに利用者名が入らないよう、サンプルのソースと台帳を `C:\TraceLoopDemo`（作れなければ一時フォルダ）に作る。**印のファイル（`.traceloop-shots`）のあるフォルダだけ**消す（利用者の同名のフォルダは消さない）
- 手順の文は `scripts/build-manual.py` の `STEPS`（画面の文言と合わせる）。画面を変えたら、画像を撮り直して文も見直す。画像の名前は `src/TraceLoop.App/ui/src/shots.ts` と対応する
- 限界: Windows 標準のダイアログの画像は載せていない（上の表）。Windows-MCP が使えるようになったら、ダイアログの画像だけを足せる
