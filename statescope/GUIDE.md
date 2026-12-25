# StateScope のシナリオの書き方（TraceLoop の画面）

TraceLoop の窓を StateScope で外から確かめるシナリオを、**初めて書く人が 1 本を最後まで書き、流し、結果を読める**ように説明します。定義の一覧と動かし方の要点は [README.md](README.md)、StateScope 自体の正式な書式は StateScope のリポジトリの `docs/spec/04-definitions.md`（定義）・`05-judge.md`（判定）です。このガイドは、そのうち TraceLoop で使う部分と、このリポジトリで実際につまずいたことをまとめたものです（StateScope 1.49A 以上・TraceLoop 0.81B 時点）。

---

## 1. しくみ（何が何を見ているか）

```
scenarios/xxx.yaml ── 手順（押す・入力する・この状態になるまで待つ）
        │
StateScope のホスト（statescope.exe run）── 手順を送り、届いた状態を判定する
        │  127.0.0.1:7730
StateScope のエージェント ── UI Automation で窓を読み、押す・入力する
        │
TraceLoop.exe demo（WPF の窓 + WebView2 の中の React の画面）
```

- エージェントは画面を**UI Automation（UIA）の木**として読みます。Chromium（WebView2）は HTML の要素を UIA の要素として出し、HTML の `id` が UIA の **AutomationId** になります。シナリオは要素をこの id で指します
- 読んだ値（文字・押せるか・あるか…）はホストに届き、ホストは `model/app.yaml` の**状態**に当てはめます。シナリオの「この状態になるまで待つ」（`reach`）が期限までに満たされれば、そのステップは合格です
- `TraceLoop.exe demo` は、毎回**新しい見本の台帳**（架空。`samples/` の複製に解析と Q&A 表の取り込みを足したもの）と、**まっさらの WebView2 プロファイル**で開きます。シナリオの間の片付けは要りません。前のシナリオで確定・附番したものは、次のシナリオには残りません

## 2. ファイルの役割

| ファイル | 書くこと | いつ触るか |
|---|---|---|
| `system.yaml` | 端末（`app` = TraceLoop の窓）の起動のしかた・エージェントの場所 | ほぼ触らない |
| `screens/app.yaml` | **画面**の見分け方（`screens`）と、シナリオ・状態から指す**要素**の名前（`elements`） | 新しい要素を指すとき |
| `model/app.yaml` | **状態**（その画面で、どの要素がどんな値なら「その状態」か）と、**禁止の状態** | 新しい状態を確かめるとき |
| `scenarios/<名前>.yaml` | 手順（1 ファイル = 1 シナリオ。ファイル名がシナリオの ID） | 毎回 |
| `README.md` の表 | シナリオごとの「確かめること」 | シナリオを足したら |

## 3. 書く前に決めること

1. **確かめたいことを 1 文で**。例:「要調査にした候補を『未決に戻す』と、札が未決に戻り、通知が出る」
2. **始まり**: `demo` を開いた直後の地図（`Map`）から、どの画面のどのタブまで行くか
3. **操作**: 押すボタン・入力する欄（どれも id が要る。4.1）
4. **途中と終わりの状態**: 操作のたびに、画面が**どう見えていれば正しいか**（文字・件数・押せるか）。値は**実物を見てから**書きます（8 章の実例）
5. **書かないもの**: 操作を断られる場面（失敗の通知 `toast-error` は禁止の状態なので、出た時点でシナリオが不合格になります）。断りは「ボタンが押せない（`enabled: false`）」で確かめるか、窓の自己検査（`selftest`）・C# のテストに任せます

## 4. 手順

### 4.1 TraceLoop 側に id があるか確かめる

指したい要素に HTML の `id` があり、**UIA の木に出る**ことが前提です。無ければ先に TraceLoop の画面（`src/TraceLoop.App/ui/src/`）に足します（それは画面の変更なので、版を上げる通常の作業になります）。

- 規則は spec 05 §5.10 の表。押すもの `act-…`、入力欄 `fld-…`、左の帯 `nav-…`、タブ `tab-…`、行 `q-<ID>`・`cr-<ID>`・`chk-tri-<順位>` など。**言語・日付で変わらない名前**にする
- **`data-testid` は UIA に出ません**。役割も名前も無い `div` / `span` は、`id` があっても木から省かれます。読むための文は `Readout` 部品（`role="status"` と、表示と同じ文の `aria-label`）で書きます
- id は**文書の中で 1 つ**にします（同じ画面に何度も出るボタンには付けない）。通知は種類ごとに最新の 1 件だけが `toast-ok` / `toast-error`
- 押せる要素は、ボタン・チェックボックス・タブ・リンクにします。**`<select>`（プルダウン）は StateScope の `click` / `type` で選べない**ので、決定などは押しボタンにしてあります（0.80A の振り分け）
- id が UIA に出ているかは、窓の自己検査の手順「画面の外から指す id が、どの画面でも重ならず、主なものがある」で確かめられます（主な id を足したら、その手順の一覧にも足す）

### 4.2 要素を `screens/app.yaml` に足す

```yaml
elements:
  triUndo:        { id: act-tri-undo }      # キー（シナリオ・状態で使う名前） : { id: HTML の id }
  start1:         { id: start-1 }
```

- キーは英字の短い名前（キャメルケース）。`id:` を書かないと、キーそのものを AutomationId として探します
- 予約語 `window` / `ui` / `process` はキーに使えません
- 画面（`screens`）は、その画面の領域の id（`map` / `overview` / `features` / `discussions` / `changes` / `workflow`）で見分けています。窓の題名はいつも `TraceLoop` です

### 4.3 状態を `model/app.yaml` に足す

```yaml
terminals:
  app:
    states:
      TriUndone:  { screen: Changes, expect: { triSt2.text: "未決", triPicked.text: "0 件選択中", toastOk.text: "1 件を未決に戻しました" } }
      CrTriage:   { screen: Changes, expect: { triCounts.text: { pattern: "^実行 2: 候補 [0-9]+ 件のうち決定済み 0 件・未決 [0-9]+ 件$" }, triApply.enabled: false } }
```

**いちばん大事な決まり: 状態は上から順に調べ、最初に当てはまったものになります。** だから、

- **細かい状態ほど上**に書きます。`TriUndone`（通知まで見る）を `CrTriage`（件数の帯だけ見る）より上に置かないと、未決に戻したあとも `CrTriage` と判定されます
- 新しい状態を足したら、**ほかのシナリオの途中で、その状態がうっかり当てはまらないか**を考えます（同じ画面の状態は、必ず区別できる要素を 1 つ以上入れる。`TriStartsOpen` は、畳んである間は出ないはずの札 `start0` を条件に入れて、閉じたときの `CrTriage` と分けています。畳んだ `<details>` の中身が UIA の木に出ないことは、Windows ではまだ確かめていません。`cr-starts`・`cr-triage` を流して確かめます）
- **操作のあとは、どれかの状態に当てはまる**ようにします。どの状態にも当てはまらない時間が `settings.undefinedSettle`（このリポジトリでは 3s。[model/app.yaml](model/app.yaml)）以上続くと「未定義の状態」になり、ステップの結果が**要確認**になります。3 秒より短い抜けは指摘されないので、状態の書き漏れは実行の記録でも確かめます。3s にしているのは、エージェントがまだ無い要素を最大 2 秒の間隔で探し直すためです（作り直された通知や、同じ画面で切り替えたタブの中身は、約 2 秒読めないことがあります。0.83C）。入力しただけ・選んだだけの途中の見え方にも状態を作ります（例 `TriWordTyped`: 語を入力し、まだ「語を足す」を押していない）

- **通知（`toast-ok`）を続けて出す操作では、前の通知が消えるのを待ってから次の書き込みをします**（`TriInvestigatedQuiet` のような `toastOk.exists: false` の状態へ `reach` だけの手順）。エージェントは、id が新しい通知へ移っても、古い要素が画面にある間はそれを読み続けます。消えたあとの探し直しは最大 2 秒後なので、3.5 秒で消える次の通知を取り逃すことがあります（0.83D）
- **畳んだ見出し（`<summary>`）は `click` ではなく `expand` で開きます**。UI Automation の `click` では開きませんでした（0.83D、Windows で確認）

`expect` の書き方（要素のキー`.`属性: 期待）:

| 書き方 | 意味 | 例 |
|---|---|---|
| `x.text: "文"` | 表示の文と**完全一致** | `hdr.text: "機能 4・変更要求 1・未決 8"` |
| `x.text: { pattern: "正規表現" }` | 正規表現に合う（件数が揺れる・前後が長いとき） | `toastOk.text: { pattern: "^洗い出しました（実行 3・" }` |
| `x.text: { contains: "文" }` | 文を含む | |
| `x.exists: true / false` | 画面にある・無い（畳んだ中身・消えた行） | `ftPickA.exists: false` |
| `x.enabled: true / false` | 押せる・押せない | `triApply.enabled: false` |
| `x.value: "文"` | 入力欄の中身 | `startWord.value: "search"` |
| `x.checked: true / false` | チェックボックス・トグル | `release.checked: true` |

- 文字は**画面に出る文字そのもの**（全角・半角・空白まで）。`text` は UIA の Name で、`Readout` の要素では表示と同じ文です
- 英語の状態は英語の文で書きます（`MapEnglish`）。シナリオは毎回日本語で始まります（プロファイルが使い捨てで、選んだ言語が残らない）
- 禁止の状態（`forbidden`）は、異常終了・終了・失敗の通知（`toastError.exists: true`）。足す必要はふつうありません

### 4.4 シナリオを書く

```yaml
schema: 1
title: a triage decision (to investigate) is returned to undecided on the change-request screen (0.81A)
setup:
  launch: [app]
steps:
  - { on: app, reach: { state: Map, within: 20s } }
  - { on: app, do: { click: navChanges }, reach: { state: Changes, within: 5s } }
  - { on: app, do: { click: crTabTriage }, reach: { state: CrTriage, within: 10s } }
  - note: 2 位を要調査にする
    on: app
    do: { click: triPick2 }
    reach: { state: TriPickedOne, within: 3s }
```

| 項目 | 意味 |
|---|---|
| `title` | 何を確かめるか（英語で 1 文。既存にそろえる） |
| `setup.launch: [app]` | 窓を起動する（終わりに閉じる） |
| `on: app` | どの端末に対するステップか（TraceLoop は `app` だけ） |
| `do: { click: 要素 }` | 押す（ボタンの Invoke・チェックボックスやトグルの Toggle） |
| `do: { type: { 要素: "文" } }` | 入力欄に文を入れる（キー入力の偽装ではなく値を設定する） |
| `reach: { state: 状態, within: 時間 }` | 期限までにその状態になること。ならなければ不合格 |
| `note:` | 人のためのメモ（判定に使わない）。何を確かめているかを書く |

- ステップの中は「`do` → `reach`」の順に行います。1 ステップに操作は 1 つが読みやすい
- **最初のステップは `Map` を 20s で待つ**（起動と見本の台帳の作成に数秒かかる）。画面の移動は 5s、タブの初回の読み込み・書き込みは 5〜10s、洗い出しのやり直しのように計算するものは 15s が目安
- 1 本のシナリオで確かめることは 1 つの流れにします。長くなったら分けます（`demo` は毎回まっさらなので、前提の操作を繰り返して構いません）
- 押す前に、その要素が押せるようになるまで 3 秒は待ってくれます（StateScope の `actWait`）。押せないまま 3 秒たつと**中断**します


### 4.4.1 画面に出ない所を確かめる: ステップの確認 `check`（StateScope 1.61A）

画面の表示だけでは、台帳の YAML に本当に書けたかは分かりません。そこは、ホストでスクリプトを実行して合否を決める **確認** で確かめます（例: `cr-triage` の最後の 2 ステップ）。

```yaml
setup:
  launch: [app]
  launchWith:
    app: { args: 'demo --ledger-dir "${defs}/runs/demo-ledger"' }   # 見本の台帳を決まった場所に作る（TraceLoop 0.83A）
steps:
  # …画面の操作…
  - note: the numbered item is in the ledger file
    check: { command: item-numbered, pass: "true", within: 5s, env: { ITEM: C2611_001-05, DEMO_LEDGER: runs/demo-ledger } }
  - { note: the ledger still passes trace check, check: { command: ledger-valid } }
```

| 項目 | 意味 |
|---|---|
| `command` | `system.yaml` の `commands` に書いた名前。実行してよいのはそこに書いたものだけ。作業フォルダはこのフォルダ（`statescope/`） |
| `pass` | 合否の約束。`exit0`（既定）: 終了コード 0 = 合格・1 = 不合格。`"true"`: 標準出力の最後の行が True = 合格・False = 不合格（PowerShell のスクリプトはこちら。`-File` は `$false` でも終了コード 0） |
| `within` / `every` | 合格するまで `every`（既定 1s）ごとにやり直す期限。省略すると 1 回だけ |
| `env` | スクリプトに渡す値（環境変数）。コマンド行には値を埋め込まない |

- 結果: 不合格は `[check-failed]`。スクリプトが動かない・時間切れ・True/False 以外を出したときは**中断**（不合格ではない）。記録には終了コードと最後の 1 行だけが残る
- `demo --ledger-dir` は、無い・空・前の `demo` が作った（印 `.traceloop-demo` がある）フォルダだけ使う。`runs/` の下なら Git に入らない
- コマンドは `checks/` のスクリプトか CLI（`trace.dll`。`scripts/statescope-check.ps1` が Release でビルドする）。新しいコマンドは `system.yaml` の `commands` に足す
- 段 B（`trace verify plan`）は、確認の中身を見られないので「そのシナリオが実行する部品すべてを見る」と推定する。確認を足したシナリオは選ばれやすくなる

### 4.5 書式を確かめる

```
python3 -c "import yaml,glob; [yaml.safe_load(open(f,encoding='utf-8')) for f in ['screens/app.yaml','model/app.yaml']+glob.glob('scenarios/*.yaml')]; print('ok')"
& "$ss\host\statescope.exe" validate .        # Windows。参照（状態・要素・端末）・正規表現・時間の書き方まで見る
```

YAML の読み込みだけなら Linux でも確かめられます。`validate` は StateScope のホストが要ります。

### 4.6 流す（Windows）

```powershell
# リポジトリのルートから。ビルド → エージェントの起動 → 実行 → 停止 までまとめて
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\statescope-check.ps1 -StateScope <StateScope の bin> -Scenario cr-undo
# 全部（14 本）
powershell -NoProfile -File scripts\ci-local.ps1 -Python <python.exe> -Only statescope
```

Windows が手元に無いときは、同じシナリオをブラウザーで流せる（Linux・クラウド、約 1 分。窓・WebView2・UI Automation は確かめられない。[tools/TraceLoop.WebHost](../tools/TraceLoop.WebHost/README.md)）:

```bash
python3 scripts/statescope-web.py --statescope <StateScope のソース> --scenario cr-undo   # StateScope 1.69A 以上
```

Windows の窓で動かしている間は PC を触らないでください（UIA で窓を操作します）。手で 1 本ずつ流すときは [README.md](README.md) の「動かし方」。

### 4.7 結果を読む

| 結果 | 意味 | よくある原因 |
|---|---|---|
| 合格 | すべてのステップが期限までに目当ての状態になった | |
| 不合格 `unreached` | 期限までに目当ての状態にならなかった | 期待の文の書き違い・件数の思い込み・状態の順序（上の別の状態が先に当たった） |
| 不合格 `forbidden` | 失敗の通知・異常終了が出た | 操作が断られた（台帳の状態の思い込み）・本当の不具合 |
| 要確認 `undefined` | どの状態にも当てはまらない時間が 3s 以上あった | 途中の見え方の状態が無い（4.3） |
| 中断 `action-failed` | 要素が見つからない・押せない | id が UIA に出ていない（4.1）・畳んだ中にある・押せないまま |

- `unreached` の文には「一番近かった時点」と外れた条件が出ます（`closest at +3.2s on screen Changes: triSt2.text was 要調査 (expected 未決)`）。まずここを読みます
- 記録は `runs/`（Git に入れない）。落ちたステップの**証拠の画像**で画面を見ます（要素の木の保存は、Web の部分が古いことがある）

### 4.8 仕上げ

- [README.md](README.md) の表にシナリオの行を足す（確かめること・前提の値）
- 本数を書いている所を直す: `CLAUDE.md` の Status（`14 scenarios`）・`docs/guides/windows-verification.md` §8・README の本文
- 段 B（変更に合わせて流すシナリオを選ぶ）で、新しいシナリオが選ばれるか: 台帳を `trace scan --reverse` してから `trace verify plan --ledger <台帳> --index statescope --diff`（README の「流すシナリオを選ぶ」）。選ばれないときは: 画面の id を**属性として**書いているか（`id="x"`・`id={'x'}`・`id: 'x'`。0.82A から、`$('#x')` や配列の中の `'x'` は「その要素を出す部品」とみなさない）、出力の「部品に当たらない行」に変えた行が並んでいないか（列挙型・コンストラクタの無い型の欄は照合の外）
- 窓の自己検査（`selftest.ts`）にも同じ流れがあるなら、両方の期待値がそろっているか（自己検査は前の手順でアイテムを足すので、附番の番号がずれる。0.80A: 自己検査では `-06`、StateScope では `-05`）

## 5. 見本の台帳（`demo`）の決まった値

シナリオが頼る値です。見本（`samples/ledger-focuscoach`・`samples/csharp-mini/v1`・`samples/qa`）か `src/TraceLoop.App/DemoLedger.cs` を変えたら、ここと定義を見直します（変えた周では、段 B が全部のシナリオを選びます）。

| 場所 | 値 |
|---|---|
| 上の帯 `project-counts` | `機能 4・変更要求 1・未決 8`（英語 `Features 4 · Change requests 1 · Open 8`） |
| 機能候補の確定 `cand-counts` | `候補 5 件・確定済み 2 件・表示 3 件`。候補のキー `cand-T:MiniApp.Core.IMemoRepository` は固定 |
| 未決一覧 | 案の無い未回答の協議 `Q2611_002`（1 件のアイテムを止めている） |
| 地図の要注意 | `attn-F2611_001`（未完了のアイテム 3 件）、`attn-F2611_002`（入口の指定だけ・その関数が解析に無い） |
| 変更要求 `C2611_001` | アイテム `-01`〜`-04`（`-04` は `demo` が足す）。「未完了を選ぶ」で 4 件。完了の条件を満たさないもの 5 件（アイテム 4・協議 1） |
| 振り分け | 実行 2（起点の語 `memo`）の候補 3 件（予算 3）、決定 0 件。次に附番すると `C2611_001-05`。0.81A から変更要求の起点は `memo` に置き換わっているので、「洗い出しをやり直す」は通る（実行 3） |

**月で変わる ID は書かない**: `demo` が確定する機能（「メモの管理」「起動」）・取り込んだ協議・新しく作る変更要求は、**実行した月**の ID になります（`F2612_…`・`Q2612_…`）。テストの固定の時計（`2611`）は、本物の窓には効きません。決め打ちできるのは、見本に最初からある `F2611_001`・`F2611_002`・`C2611_001`・`Q2611_002` と、その下のアイテム・候補の順位です。

## 6. 例: `cr-undo` を 1 行ずつ

```yaml
steps:
  - { on: app, reach: { state: Map, within: 20s } }                                    # (1)
  - { on: app, do: { click: navChanges }, reach: { state: Changes, within: 5s } }      # (2)
  - { on: app, do: { click: crTabTriage }, reach: { state: CrTriage, within: 10s } }   # (3)
  - { on: app, do: { click: triPick2 }, reach: { state: TriPickedOne, within: 3s } }   # (4)
  - { on: app, do: { click: triInvestigate }, reach: { state: TriPickedOne, within: 3s } }  # (5)
  - { on: app, do: { click: triApply }, reach: { state: TriInvestigated, within: 5s } } # (6)
  - { on: app, do: { click: triPick2 }, reach: { state: TriPickedOne, within: 3s } }   # (7)
  - { on: app, do: { click: triUndo }, reach: { state: TriUndone, within: 5s } }       # (8)
```

1. 起動して地図が出る（帯が `機能 4・変更要求 1・未決 8`）
2. 左の帯の「変更要求」。一覧と、最初の変更要求の詳細が出る（`Changes`）
3. 「振り分け」タブ。帯が「実行 2: 候補 n 件のうち決定済み 0 件・…」で、「選んだ候補に適用」が押せない（`CrTriage`）
4. 2 位のチェック。「1 件選択中」で適用が押せる（`TriPickedOne`）
5. 「要調査」の押しボタン。見え方は変わらない（同じ `TriPickedOne`）。**決定の押しボタンは選んだだけでは書かない**ので、状態も同じでよい
6. 「選んだ候補に適用」。2 位の札が「要調査」、選択が 0 件、通知「1 件を要調査に振り分けました」（`TriInvestigated`）
7. もう一度 2 位のチェック
8. 「未決に戻す」。札が「未決」、選択 0 件、通知「1 件を未決に戻しました」（`TriUndone`。`model/app.yaml` で `CrTriage` より上にある）

## 7. つまずきやすい所（このリポジトリで実際に起きたこと）

| 起きたこと | 原因 | 避け方 |
|---|---|---|
| 0.78A の `cr-close` が不合格（止めているもの 4 件のはずが 5 件） | 期待を見本の台帳（`samples/`）で数えた。`demo` はアイテム `-04` を足して開く | 値は `demo` の実物で確かめる（`TraceLoop.exe demo` を開いて見る、5 章の表） |
| 要素が見つからず中断 | `data-testid` だけ・役割の無い `span` に id | 4.1。`Readout` を使う |
| プルダウンで決定を選べない | StateScope は `<select>` を選べない | 押しボタンにする（0.80A） |
| 振り分けの「やり直す」を流せなかった（0.80A） | `demo` では断られ、失敗の通知が禁止の状態に当たる | 断りはシナリオに書かない。0.81A で起点の規則が変わり、通るようになった（`cr-starts`） |
| 2 か月目に失敗（0.66A） | 新しく作った記録の ID に `2611` を決め打ち | 5 章の「月で変わる ID」 |
| 言語のシナリオのあと、次も英語だと思った | プロファイルが使い捨て | 毎回日本語で始まる前提で書く |
| 証拠の要素の木と画面が食い違う | 木の保存は Web の部分が古いことがある | 画像で判断する |
| 見張りの窓・WebView2 の一時フォルダが残る | 3 秒で閉じないと強制終了 | 次の実行には影響しない。手で消してよい |

**まだ確かめていないこと（0.81B 時点）**: `cr-starts` の見出し（`<summary>`、`act-starts-toggle`）を `click` で開けるか。Chromium が `<summary>` を押せる要素として出していれば通ります。通らなければ、StateScope の `expand: startsToggle`（ExpandCollapse パターン）を試し、それでも駄目なら TraceLoop 側で見出しをボタンにします。

## 8. チェックリスト（足す前に）

- [ ] 確かめたいことが 1 文で言える。断りの場面を書いていない
- [ ] 指す要素に id があり、UIA に出る（`Readout`・ボタン・入力欄）。`<select>` を使っていない
- [ ] 要素を `screens/app.yaml` に足した
- [ ] 状態を、**細かいものほど上**に足した。ほかのシナリオの途中で誤って当たらない
- [ ] 操作のあとの見え方すべてに、当てはまる状態がある（未定義にならない）
- [ ] 期待の文・件数は `demo` の実物で確かめた。月で変わる ID を書いていない
- [ ] YAML が読める（4.5）。Windows なら `validate`
- [ ] 流して合格した（Windows。流せていなければ、報告に「未実行」と書く）
- [ ] README の表・本数（CLAUDE.md・windows-verification.md）を直した
