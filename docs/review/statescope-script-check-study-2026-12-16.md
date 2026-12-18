# StateScope の合否判定にスクリプトを組み込む — 仕組みの検討と SprintEye への影響（2026-12-16、コードは変えていない）

利用者の依頼: 「StateScope でのシナリオの合否判定にスクリプトを組み込むことは可能か。規定の操作の後に PowerShell のスクリプトを実行して、結果が True なら OK とするなど。今のソフトの構造から仕組みを検討して。SprintEye でこの構造を実現するとしたら影響範囲を見極めて。」

調べた版: StateScope 1.60A（`4a98c88`、読むだけ）、SprintEye 0.82A。

## 1. 結論

- **可能。土台はもうある。** `system.yaml` の `commands`（ホストで `cmd.exe /d /s /c`・Linux は `/bin/sh -c`、定義のフォルダが作業フォルダ、`timeout`）と、それを動かす `HostCommand.RunAsync`（終了コード・標準出力・標準エラーの末尾を返す）。ただし今は**準備（`setup.reset`）と通知（`notify`）でしか使えず**、失敗は「中断」（`action-failed`）であって「不合格」ではない。
- **足すもの = ステップの「確認」`check:`**。規定の操作（`do`・`reach`）の後にコマンドを実行し、結果を実行の記録（`events.jsonl` の `check`）に書き、**判定は記録から**行う（再判定でスクリプトを動かし直さない。05 章「同じ入力なら同じ結果」を守る）。False → **不合格**（新しい根拠 `check-failed`）、動かせない・時間切れ・True/False 以外 → **中断**。
- 推奨は下の案 B。案 C（スクリプトをデータ源の端末にする）は 2 段目の候補。

## 2. 今の構造（調べた事実）

| 部品 | 今の働き | 確認に使えるか |
|---|---|---|
| `system.yaml` `commands.<名前>.run / http / timeout` | ホストで実行するのはここに書いたものだけ（2.7-5、09 章の安全の原則）。シナリオは名前で参照 | **そのまま使う**（新しい種類の実行を増やさない） |
| `HostCommand.RunAsync`（Host） | `exitCode`・`stdout`・`stderr`（末尾 2000 字）を返す。環境変数を渡せる | そのまま使う |
| `Runner.RunScenarioAsync` の準備 | `setup.reset` のコマンドを順に実行し `command` の行を記録。失敗で中断 | 同じ書き方でステップの中に |
| `Runner.RunStepCoreAsync` | ステップの順序 `wait → onlyIn → do → parallel → quiet → reach → capture → hold` | `reach` の後・`capture` の前に `check` を入れる |
| `Judge`（Core、記録とモデルだけが入力） | ステップの根拠 `unreached`・`forbidden` など → `StepResult` で 合格／不合格／中断 | 根拠 `check-failed` を足す |
| `adapter: http`（Agent、データ源） | URL を周期的に GET して値にし、状態・期待・制約で判定 | 案 C の手本 |
| `DefinitionIndex`（Core、`export --index`） | 他の道具（SprintEye）向けの索引。手順の操作・到達を出す | `check` を足す |

## 3. 案の比較

| 案 | 書き方 | 合否の意味 | 再判定 | 非同期の結果（少し後に反映） | 評価 |
|---|---|---|---|---|---|
| A: 操作として `do: { command: x }` | 既存の `do` に足す | 失敗 = 中断（操作の失敗） | 記録から | 待てない | ✕ 「不合格」にならない |
| **B: ステップの確認 `check:`** | `check: { command, pass, within, every, env }` | False = **不合格**、動かない = 中断 | **記録から**（動かし直さない） | `within` の間 `every` ごとに再実行して待つ | **◎ 推奨**。依頼の形そのもの |
| C: スクリプトのデータ源 `adapter: command` | 端末として周期実行し、標準出力の JSON を値にする | 状態・期待・制約・禁止で判定（既存の全部が使える） | 記録から | 周期で自然に | ○ 表現力は最大。ただ PowerShell の起動は 1 回 0.3〜1 秒で、周期の実行には重い。副作用のあるスクリプトを何度も動かす危うさ。2 段目 |

## 4. 案 B の設計（StateScope 側）

```yaml
# system.yaml（実行してよいものは今までどおりここだけ）
commands:
  db-has-ticket:
    run: 'powershell -NoProfile -ExecutionPolicy Bypass -File checks\db-has-ticket.ps1'
    timeout: 10s

# scenarios/issue.yaml
steps:
  - on: reception
    do: { click: btnSubmit }
    reach: { state: Sent, within: 5s }
    capture: { num: lblNumber.value }
  - check: { command: db-has-ticket, pass: true, within: 5s, every: 1s, env: { TICKET: "${num}" } }
```

- **合否の約束 `pass`**: `exit0`（終了コード 0 = 合格・1 = 不合格・それ以外 = 中断）／ `true`（標準出力の**最後の行**が `True`/`true` = 合格、`False`/`false` = 不合格、それ以外 = 中断）。PowerShell の `-File` は `$false` を返しても終了コードが 0 なので、依頼の「True なら OK」は `pass: true` で書く。
- **待ち**: 1 回目で合格しなければ `within` の間 `every` ごとに動かし直す（画面の操作の結果が DB やファイルに遅れて出るため。`reach` の `within` と同じ考え）。最後の試行の結果で決める。1 回の `timeout` 切れはその試行の「中断の結果」として次の試行へ。
- **値の渡し方**: `${num}` などは**環境変数だけ**で渡す（`run` の文字列に埋め込まない: 引用符の崩れと、画面の値によるコマンドの注入を避ける）。`${secret:…}` は環境変数に渡せるが、記録には名前だけ。
- **記録**: `events.jsonl` に `check`（コマンド名・ステップ・試行回数・各試行の終了コード・標準出力の最後の行の末尾 200 字・結果 pass/fail/error・所要時間）。標準出力の全文は残さない（対象のデータが入りうる）。
- **判定**: `check-failed`（不合格。「check db-has-ticket: False after 3 tries (5s)」）、動かせない・最後が中断 → `action-failed`（中断）。`StepResult` の不合格の種類に `check-failed` を足す。`stopOnFailure` は、確認の待ちの間に他の不合格が確定したら確認も打ち切る。
- **どこで動くか**: 1 段目は**ホストだけ**。別の PC のエージェントの上の状態を見たいとき（エージェントの PC のファイル・DB）は、2 段目で `on: <端末>` → エージェントに新しい命令 `exec`（エージェント側にも許可の一覧が要る。安全の決め直し）。
- **検証**（`statescope validate`）: `command` が `commands` にあること、`pass` が 2 つのどちらか、`within` ≥ `every`、`env` の名前、`parallel`・`sync` の中には書けない、`check` と `do` は同じステップに書けるが `check` だけのステップは `on` 不要。

### 4.1 状態 × 場合（テストにする表）

| 場合 | 結果 |
|---|---|
| 1 回目で True | 合格。試行 1 |
| 1 回目 False → 2 回目 True（`within` の中） | 合格。試行 2 |
| `within` の間ずっと False | 不合格 `check-failed` |
| 1 回目 timeout → 2 回目 True | 合格（中断の試行は記録に残る） |
| 最後の試行が timeout・起動できない・`True/False` 以外 | 中断 `action-failed` |
| `onlyIn` で飛ばしたステップ | 確認もしない（記録 `skip`） |
| 確認の待ちの間に禁止状態（`stopOnFailure: true`） | 確認を打ち切り、不合格は禁止状態の方 |
| `run --attach`（借りた端末） | 同じ（確認はホストの仕事で、端末を起動しない） |
| `rejudge`（再判定） | 記録の `check` から同じ結果。スクリプトは動かさない |
| 探索（`explore`）・最小化（`Shrinker`） | 探索は確認を選ばない。最小化は確認のステップを残す（合否の根拠なので） |

### 4.2 StateScope の影響範囲

`grep`（`StepDef` を使うファイル・`"command"` の記録を読むファイル）と、SprintEye の `trace impact`（StateScope 1.60A を `scan --reverse` した台帳、起点 `Runner.RunStepCoreAsync`・`HostCommand.RunAsync`・`Judge.Evaluate`・`Judge.StepResult`・`DefinitionSet.Validate`・`DefinitionIndex`）で洗い出した。※ この台帳は Linux で解析したので入力の品質は「不良」（WPF の参照が無い）。デスクトップの画面の部分は grep で補った。

| 層 | ファイル | 変えること |
|---|---|---|
| 定義 | `Core/Definitions/ScenarioDef.cs`（`StepDef`）・`ModelDef.cs` | `Check`（command・pass・within・every・env） |
| 検証 | `Core/Definitions/DefinitionSet.cs` `Validate` | 上の検証の規則 |
| 実行 | `Host/Runner.cs` `RunStepCoreAsync`（`RunCommandAsync` を流用）・`HostCommand.cs`（環境変数・最後の行） | 確認の実行と待ち、`check` の記録 |
| 判定 | `Core/Judging/Judge.cs`（`Evaluate`・`StepResult`・`Label`）・`LiveCheck.cs`（途中の判定）・`Timeline.cs`・`RejudgeDiff.cs` | 根拠 `check-failed`、記録からの判定 |
| 出力 | `Host/Reporter.cs`・`ReportDiagrams.cs`・`Triage.cs`・`Core/Records/JUnit.cs`・`Core/Judging/Nightly.cs` | レポートに確認の結果（試行・最後の行）。JUnit の失敗の文 |
| 他の道具向け | `Core/Definitions/DefinitionIndex.cs`（`AddStep`・`Ops`） | 索引の手順に `check: { command, pass }` |
| その他 | `Host/Shrinker.cs`・`Core/Exploring/Explorer.cs`・`Core/Drafting/Drafter.cs`・`Desktop/Pages/RunPage.xaml.cs`・`Host/McpTools.cs` | 最小化で残す・探索で選ばない・下書き（AI）は確認を作らない・実行の画面に表示・MCP は今の `run` のまま |
| 文書 | spec 04 §4.4・§4.5、05 §5.2、06（記録の行）、09（安全: 実行するのは `commands` だけ、を確認にも） | |

規模の目安: StateScope 1 周（1 版）。自己試験（selftest）に確認のシナリオを 1 本足す。

## 5. SprintEye（TraceLoop）側の影響

### 5.1 FN-14（動作確認の充分性。StateScope の定義を読む側）

| 場所 | 今 | 要ること |
|---|---|---|
| `Core/Verify/DefsIndex.cs`（定義のフォルダから索引） | 手順の `fault`・`probe`・`sync`・`onlyIn` は「入れていない」と注意に出すが、**`check` は黙って捨てる**（知らないキーを見ていない） | `check` を読んで索引の手順に入れる（最低でも注意に出す。「黙って劣化しない」の規則）。`system.yaml` の `commands` の名前と、`run` に書いたスクリプトのファイル（定義からの相対） |
| 索引の形 `statescope-index/1` | StateScope の `DefinitionIndex` と SprintEye の `DefsIndex` の 2 つが同じ形を作る | 両方に `check` を同じ形で足す（形の取り決めは StateScope 側を正に） |
| `Core/Verify/VerifyEngine.cs`（シナリオが見る確認点） | 確認点 = 状態・期待のキー・禁止・制約など、要素で部品に結ぶ | 新しい確認点の種類「スクリプトの確認」。**スクリプトの中身は静的には分からない**ので結び方を決める: (1) スクリプトのファイルを変えたら、それを使うシナリオを流す、(2) `run` の行・スクリプトの中の名前（`trace check` → CLI の部品、要素の名前）で**推定**の結び付き、(3) 結べないときは「見る所の分からない確認」としてそのシナリオが実行する部品を全部見るとみなす（流し過ぎの側に倒し、そう出力に出す） |
| 実行の記録（`verdicts.json`） | シナリオごとの合否を読む。根拠の種類は見ていない | 変更なし（`check-failed` も不合格として読める） |
| 画面の「動作確認」タブ・ブリッジの契約 | 確認点の一覧に種類の名前 | 種類「スクリプトの確認」の表示名（契約の再生成・UI の文言 2 言語） |
| 物差し 3 本（`verify-regression.py`・`verify-selftest-regression.py`・`verify-self-regression.py`） | | 測り直し（確認を使うシナリオが無いうちは値は変わらないはず） |
| 文書 | | spec 04 §4.9、`statescope/GUIDE.md`（確認の書き方）、README |

規模の目安: 1 周（0.83A 相当）。StateScope 側が先（索引の形が決まってから）。

### 5.2 SprintEye 自身のシナリオ（`statescope/`）で使う場合

今の 14 本は画面の読み取り（`Readout`）で確かめているが、**台帳の YAML に本当に書けたか**は画面からは見えない（振り分けの決定・附番・起点の書き換え）。確認を使えば「操作の後に `trace check --ledger <台帳>` が 0 で終わる」「`trace screen <C-ID>` の出力に附番がある」を合否に入れられる。そのために:

- **`demo` の台帳の場所が外から分からない**（`DemoLedger.Create` が一時フォルダに乱数の名前で作る）。`TraceLoop.exe demo --ledger-dir <フォルダ>`（または環境変数）で場所を決められるようにする（`src/TraceLoop.App/Program.cs` の `demo` と `DemoLedger.Create`。`selftest`・`shots` は今のまま）。`statescope/system.yaml` の `launch.args` と `commands` で同じ場所を指す。
- CLI は `ci-local` の「analyzer golden」の段で Release にビルド済みなので、`commands` から `dotnet ..\src\TraceLoop.Cli\bin\Release\net10.0\trace.dll check --ledger …` を呼べる。
- 架空の見本の台帳だけを読むので、「実際の台帳を持ち込まない」の決まりには触れない。

### 5.3 SprintEye の CLI のシナリオ（`tests/scenarios/*.scn`）

`expect exit == 1`・`expect out ~= …` で、コマンドの結果で合否を決める仕組みはもうある。変更は要らない。

## 6. 利用者に決めてもらうこと（推奨つき）

1. **合否の約束**: `pass: true`（最後の行が True）と `pass: exit0`（終了コード）の両方を用意し、**既定は `exit0`**（cmd・sh・どの言語でも同じ）、PowerShell で True/False を返すときは `pass: true` を書く — 推奨。
2. **どこで動かすか**: 1 段目はホストだけ — 推奨。エージェントの PC で動かすのは、別 PC の構成で要るときに安全の決め直しと一緒に。
3. **進める順**: StateScope 1.61A（案 B）→ SprintEye 0.83A（索引の読み・確認点・`demo --ledger-dir`）→ SprintEye の `cr-triage` などに台帳の確認を 1 本足して Windows の段 C で試す。

## 7. 実装後（2026-12-16）

3 つとも推奨どおりに決まり（利用者の指示: 推奨の進め方で）、StateScope 1.61A と SprintEye 0.83A で作った。検討からの違い: 確認点はファイル・名前からの推定をせず、シナリオが実行する部品すべてに結ぶ（[仮案-69]、スクリプトのファイルは索引の `commands` に出すだけ）。`demo --ledger-dir` は印のファイル `.traceloop-demo` で前の見本の台帳を見分ける（[仮案-70]）。Windows での確認は未了（plan.md の現在のステップ）。
