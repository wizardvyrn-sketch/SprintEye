# StateScope の定義（TraceLoop の画面の動作確認）

TraceLoop の窓（WPF + WebView2 + React）を、StateScope（別の道具。UI Automation で窓を読み・操作し、期待の状態のモデルで判定する）で外から確かめる。spec 05 §5.10・08 §8.2。

**シナリオを書く・直すときは [GUIDE.md](GUIDE.md)**（しくみ・ファイルの役割・手順・`expect` の書き方・見本の台帳の決まった値・つまずきやすい所・チェックリスト）。

- **要るもの**: TraceLoop 0.66A 以上（要素に id がある・`demo` が使い捨てのプロファイル）、StateScope 1.61A 以上（0.83A から。`cr-triage` がステップの確認 `check` を使う。1.49A 未満は WebView2 の中の要素が子のプロセス `msedgewebview2.exe` の持ち物で押せない）
- 端末は 1 つ（`app`）。`TraceLoop.exe demo` で毎回新しい見本の台帳（架空。`samples/`）と、まっさらの WebView2 プロファイルで開く。シナリオの間の片付けは要らない。実行ファイルは `src/TraceLoop.App/bin/Release/net10.0-windows/TraceLoop.exe`（先に `npm run build` と `dotnet build -c Release src/TraceLoop.App`）
- 要素は **id（UI Automation の AutomationId）** で指す（`screens/app.yaml`。規則は spec 05 §5.10）。画面は、その画面の領域の id（`map` / `overview` / `features` / `discussions` / `workflow`）で見分ける（窓の題名はいつも `TraceLoop`）。id は言語で変わらない
- 値の比べ方: 帯の件数（`project-counts`）・候補の件数・選択の要約などは表示の文そのもの（`.text`）。見本の台帳は固定なので、件数は決まった値（`機能 4・変更要求 1・未決 8`）
- 月で変わる ID は使わない: 取り込んだ協議（`Q2612_…`）・確定した機能の ID は実行した月で変わる。見本に最初からある `Q2611_002`・候補のキー（`cand-T:MiniApp.Core.IMemoRepository`）は固定

| シナリオ | 確かめること |
|---|---|
| nav | 左の帯から 5 画面すべてに移れる。地図の帯の件数 |
| feature-accept | 候補を選ぶと名前の案が入る / 名前が空なら確定できない / 確定すると候補が一覧から消え、件数と帯（機能 4 → 5）が変わり、成功の通知が出る / 地図に移っても、戻って読み直しても確定が残る |
| feature-bundle | 2 つの候補を選んで 1 つの機能に束ねる（機能 +1、確定済み +2） |
| overview-back | 台帳の概要 → 機能候補の確定 → 戻るボタンで概要へ |
| talk-proceed | 案の無い協議 `Q2611_002` を「追加回答なしで進める」（待ちの解除は既定で入）→ 未決一覧から消え、帯の未決 8 → 7、最後の通知が待ちの解除 |
| talk-answer | 回答の文が空なら記録できない / 回答を記録すると結論になる（未決 8 → 7） |
| map-feature-items | 概要の要注意の行から機能 `F2611_001` を選ぶ → 右パネルに未完了の一覧（`items-open`）が出て、完了・対象外の欄（`items-done` / `items-excluded`）は無い（見本は未完了 3 件のみ。完了を畳む挙動は画面のテスト `map.test.ts` で確かめる） |
| cr-items | 変更要求の画面（0.77A）: `C2611_001-03` にチェック → 選択 1 件 → 適用（既定は「状態を変える → 実装済み」）→ 札が「実装済み」・選択 0 件・成功の通知 →「未完了を選ぶ」で 4 件（`demo` は見本の台帳にアイテム `-04` を足して開く） |
| cr-close | 変更要求の画面（0.78A）:「完了・中止」タブ → 止めているもの 5 件（アイテム 4・協議 1）、持ち越し・強制は欄が空の間は押せない → 新しい題名へ持ち越して閉じる → 帯の変更要求 1 → 2、「完了しました」と開き直しの欄 |
| cr-triage | 変更要求の画面（0.80A）:「振り分け」タブ → `demo` が記録した実行 2 の候補（決定 0 件）→ 2 位を要調査 → 3 位を対象外（理由が空の間は押せない）→ 1 位を選ぶ（決定は対象外のまま残るので、また理由が要る。0.83B）→ 対象に切り替え（附番 `C2611_001-05`、行のチェックが押せなくなる、決定済み 3 件）→「開発アイテム」タブに `-05`（未着手）。やり直しは `cr-starts` で確かめる |
| cr-starts | 振り分けタブの起点（0.81A）: 見出し（`act-starts-toggle`）を開く → 記録の起点 `memo` → 語 `search` を足す（札に「関数 N 件」、ボタンが「この起点で洗い出す」）→ 洗い出すと実行 3（変更要求の起点が置き換わる）。`<summary>` のクリックが UI Automation で通るかは Windows で初めて確かめる |
| cr-undo | 振り分けの取り消し（0.81A）: 2 位を要調査 → もう一度 2 位を選んで「未決に戻す」→ 未決・通知「1 件を未決に戻しました」 |
| map-scope-reason | 要注意の行から機能 `F2611_002`（入口の指定しか無く、その関数が解析に無い）を選ぶ → 右パネルに理由（`scope-note-list`）が出る |
| language | 英語に切り替え・戻す（帯・左の帯が英語になる。帯の「ソース」の入力の品質も訳される）。**次のシナリオは日本語で始まる**（`demo` のプロファイルが使い捨てなので、選んだ言語が残らない） |

禁止の状態: 異常終了・失敗の通知（`toast-error`）。

動かし方（PowerShell、このフォルダで。`$ss` = StateScope 1.49A 以上のホストとエージェント）。7730 とパイプ名は、同じ PC のほかの StateScope のエージェントと分けるため:

```powershell
& "$ss\host\statescope.exe" token new secrets\agent.token      # PC ごとに 1 回
# 別の窓で、開いたままにする:
& "$ss\agent\StateScope.Agent.exe" --token-file secrets\agent.token --port 7730 --probe-pipe statescope-probe-traceloop --no-tray
& "$ss\host\statescope.exe" validate .
& "$ss\host\statescope.exe" run . [--scenario feature-accept]
```

まとめて流すなら、リポジトリのルートから（画面と窓を作り直し、エージェントを起動して、終わったら止める。`STATESCOPE_HOME` か `-StateScope` に `host\` と `agent\` を持つフォルダ（配布物の `bin\`）か、その上の配布物のフォルダを指定する）:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\statescope-check.ps1 -StateScope <StateScope の bin フォルダ>
```

記録は `runs/`（Git に入れない。画面の値と台帳の一時フォルダのパスが入る）。

## 注意（2026-12-13 の試行で分かったこと）

- **`data-testid` は UI Automation に出ない**。役割も名前も無い `div` / `span` も、id があっても出ない（TraceLoop 側は読む文を `Readout` で書いている）。新しい要素を指したいときは、先に TraceLoop に id を足す
- 言語ボタンは押した状態を持つボタンなので、UI Automation では Invoke ではなく Toggle になる（StateScope の `click` はどちらも扱う）
- StateScope の要素ツリーの保存（`explore`・証拠の `-tree.json`）は、Web の部分が古い内容のことがある。画面の様子は証拠の画像で見る
- StateScope が窓を閉じるとき、3 秒で閉じなければ強制終了する。そのときは一時の WebView2 プロファイル（`%TEMP%\traceloop-wv2-…`）が消し残る（次の実行には影響しない）
- 未確認: 案のある協議の決定（案提示の協議は取り込みでできるので ID が月で変わる。行の id を StateScope で月に依らず指す手段が無い）、「はじめる」の手順（窓の標準のダイアログで答える部分）

## 流すシナリオを選ぶ（0.79A）

変更に合わせて流すシナリオを TraceLoop 自身で選べる（StateScope 本体は要らない。spec 04 §4.9 の 0.79A）。SprintEye のリポジトリを root にした台帳を `trace scan --reverse` してから:

```
trace verify plan --ledger <台帳> --index statescope --diff HEAD^!     # 直前のコミットで流すシナリオ
trace verify index statescope --out statescope-index.json              # 索引だけ作る（入れなかったものは注意に出る）
```

規則は下書き（文字の上の推定）。取りこぼしの物差しは `scripts/verify-self-regression.py`。
