# TraceLoop.WebHost（開発用・配布しない）

TraceLoop の画面を、窓（WPF + WebView2）の代わりに普通のブラウザーで動かす。画面は製品と同じ `ui/dist`、処理も製品と同じ `TraceLoop.Bridge` で、間の `postMessage` だけを WebSocket に替えている。Linux やクラウドで、StateScope から画面を確かめるために作った（0.89A）。

```bash
# StateScope の 14 シナリオをブラウザーで流す（ビルド・起動・後片付けまで。StateScope 1.69A 以上）
# ブラウザーは STATESCOPE_CHROMIUM → Playwright の既定 → PC の Chrome / Chromium の順に探し、使ったものを表示する
python3 scripts/statescope-web.py --statescope ../StateScope [--scenario cr-items,cr-undo]

# 画面だけを手で見る
(cd src/TraceLoop.App/ui && npm ci && npm run build)
dotnet run --project tools/TraceLoop.WebHost      # http://localhost:5098/index.html?lang=ja
```

- シナリオとモデルは `statescope/` のものをそのまま使う（要素の id は窓でもブラウザーでも同じ HTML の id）。替えるのは環境（端末の設定と確認のコマンド）だけで、`statescope/system.web.yaml` に書いてある。
- つなぐたびに、見本の台帳（架空）を新しく作る。このPCの中（localhost）からだけ使え、別のサイトのページからはつなげない。
- ファイルを選ぶ・保存する・クリップボードは無い（「やめた」になる）。

## 窓でしか確かめられないこと

WPF の窓、WebView2 の設定、UI Automation に要素が出るか、ダイアログ、`TraceLoop.exe demo` の引数。これらは Windows で `scripts/statescope-check.ps1` を流す。

閉じた折りたたみの中身は、窓でもブラウザーでも「見えない」と読む（StateScope 1.69A）。状態の一覧（coverage）も 42/42 で窓とそろう。
