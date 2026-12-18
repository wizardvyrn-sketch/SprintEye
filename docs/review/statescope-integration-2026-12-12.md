# TraceLoop（SprintEye）× StateScope の連携 — 構想・設計と、StateScope の拡張履歴での試行（2026-12-12）

利用者の依頼（2026-12-12）: 「SprintEye で影響範囲を確認し、StateScope の動作確認のシナリオの内容を、さらに詳細な水準で過不足をチェックできる。このような連携をできる形で構想と設計を検討して。実際に StateScope の拡張履歴を SprintEye で取り込んで、動作確認の充分性を確認してみて欲しい」。

この文書は**検討**であり、製品のコードは変えていない。試行のスクリプトは `prototype/statescope-link/`（使い捨て）。決まったことは、利用者の判断のあとで spec（04 章の新しい FN、03 章のデータ、05 章の CLI）に移す。

---

## 0. 結論（先に）

1. **連携の形**: TraceLoop が変更要求の影響範囲から**「確かめるべき点」**（以下 **確認点**: 画面の状態・操作・禁止・端末間の制約・出来事）を割り出し、StateScope の**定義（モデル・シナリオ）**と**実行の記録（網羅・判定）**に突き合わせて、**不足（確認点が無い／シナリオが通らない／通った記録が古い）と過剰（今回の変更に関係しないシナリオ）**を出す。不足は台帳の開発アイテム（影響確認・追加テスト）になり、完了判定に効く。
2. **つなぎ方は「ファイル」**（直接は呼び合わない）。StateScope は定義の索引（新設）・`coverage.json`（既存）・JUnit XML（既存 1.46A）を書き、TraceLoop はそれを読む。両ツールの原則（実行時に AI を使わない・既定で外に出さない・判定は決定的・記録には中身を書かない）をそのまま守れる。
3. **結び目は UI 要素の名前とプローブ・ログの名前**: StateScope の画面の定義は要素を AutomationId（WPF の `x:Name`）・CSS・プローブの名前で指す。TraceLoop の解析部品はすでに XAML の名前と結線を入口として読んでいる。同じ名前で「関数 ↔ 画面の要素 ↔ 確認点 ↔ シナリオ」が静的に結べる（名前が一致すれば「確実」、文言・CSS 由来は「推定」）。
4. **試行の結果**（StateScope の 47 件の変更を台帳に取り込み、関門の記録がある 32 版を機械で点検）: **十分 4・一部 27・不足 1**（記録なし 15 は関門の表ができる前の 1.0A〜1.11A）。詳細な水準で見ると、**層の関門（単体・自己試験・サンプル・eval）はほぼ毎版通っている一方で、「新しい書き方を、サンプル・自己試験のシナリオで実際に使っているか」は 29 個中 3 個だけ**、残りは単体テストだけ（20）か、どこにも書かれていない（6）。また、**実行の中心の `Runner.cs` は、変えた関数 53 個のうち 48 個に単体テストが届かず**、結合の層だけが頼り（その層が「どの関数を通ったか」は記録に残らない）。どちらも関門の表（版ごとの合否）だけでは見えず、この連携の「詳細な水準」で初めて見えた。
5. **TraceLoop 側の課題も見えた**: 過去の履歴を取り込むと全アイテムが「実装済み」のまま残り、未了が 794 件になる（取り込みでは「確認済み」を付けられない）。関門の記録・テスト結果を根拠として**一括で確かめ済みにする道**が要る。

**利用者に決めてほしいこと**は §9 に 4 つ（連携の担い手、確認点の置き場所、StateScope 側に足す出力、試行の次の段）。→ **2026-12-13 に 4 つとも推奨どおり決定**。StateScope 1.50A に `export --index` を入れ、サンプルで縦に 1 本を通した（§10）。

---

## 1. 目的・ゴール・初版の範囲

### 目的

派生開発で「変更の影響範囲」と「動作確認の内容」が別々に管理され、**影響範囲に対して動作確認が足りているかを、人が頭の中で照らし合わせている**状態をなくす。

- TraceLoop: 影響範囲（関数・機能・ファイル）と、変更要求ごとの開発アイテム・完了判定を持つ。ただし「確かめた」の中身は、人の確認記録か単体テストの結果だけ（spec 03 §3.6.5）。
- StateScope: 動いているシステムを確認点（状態・制約）で決定的に判定し、網羅（`coverage.json`）も出す。ただし「今回の変更に対して、どのシナリオが要り、足りているか」は知らない。

### ゴール

| # | ゴール | 測り方 |
|---|---|---|
| G-1 | 変更要求ごとに「確認点の過不足」が一覧で出る（不足 4 種・過剰 1 種、§6.3） | StateScope のサンプルで、仕込んだ変更に対して不足が出る／出ない |
| G-2 | 不足が台帳のアイテムになり、完了判定に効く（解消まで閉じられない） | `trace backlog` に出る、`trace cr close` が止める |
| G-3 | 変更に関係するシナリオだけを選んで流せる（夜間の全数とは別に、開発中の確認を短く） | 選んだシナリオ数 / 全シナリオ数、取りこぼし 0 |
| G-4 | 実行の結果（判定・網羅）が、開発アイテムの「テスト済み」の根拠になる | `evidence` に実行の ID、古い実行は「要確認」 |

### 初版の範囲（案）

- **入る**: 画面（UIA・Web）の要素名・プローブの名前・ログの出来事での静的な結び付け、確認点の索引、`coverage.json` と JUnit の取り込み、過不足の点検、シナリオの選別リスト、不足のアイテム化。
- **入らない**: 実行時のコードの網羅（どの関数を通ったか。§8 の課題 S-2、後の段）、AI による不足のシナリオの下書き（StateScope の `observe --draft` と下書きのスキルに任せ、TraceLoop は不足の一覧を渡すだけ）、複数の台帳・複数の定義フォルダの組み合わせ、両ツールの画面の統合。

---

## 2. UX の狙い（使いやすさ・覚えやすさ）

- **入口は TraceLoop の変更要求 1 つ**。「この変更の動作確認は足りているか？」に、変更要求の画面（または `trace verify check --cr C…`）で 1 回で答える。StateScope の用語（状態・制約・遷移）は、表では「確認点」の種類として出し、詳しく見るときだけ StateScope の名前を出す。
- **判定の語は 3 つ + 理由**: 足りている／足りない（理由: 確認点が無い・シナリオが無い・通っていない・古い）／不明（結び付かない要素）。数字（網羅率）より先に「何を足せばよいか」を出す。
- **次の操作がその場で分かる**: 「足りない」の行から、(a) 台帳のアイテムにする、(b) 流すシナリオのリストを出す（`statescope run --scenario a,b` に貼れる）、(c) StateScope の下書きのスキルに渡す不足の一覧を出す。
- **推定は推定と見せる**: 名前の一致で結べたものは実線、文言・CSS・ログの文での結び付きは破線（spec 03 §3.6.8 の「推定」と同じ規則）。
- **覚えること最小**: 両ツールとも、新しい設定ファイルは 1 つだけ（TraceLoop の台帳の `ledger.yml` に StateScope の定義フォルダを書く。§6.1）。

---

## 3. 全体構成と技術

```mermaid
flowchart LR
  subgraph SRC[対象システムのソース（読むだけ）]
    CS[C# / XAML]
  end
  subgraph TL[TraceLoop（台帳）]
    AN[解析部品<br/>関数・呼び出し・XAML の名前・文字列]
    IMP[trace impact<br/>影響の候補]
    VP[確認点の索引<br/>SQLite・作り直せる]
    CHK[trace verify check<br/>過不足の点検]
    LED[(台帳 YAML<br/>変更要求・アイテム・T)]
  end
  subgraph SS[StateScope]
    DEF[定義 YAML<br/>画面・モデル・シナリオ]
    EXP[statescope export --index<br/>（新設）]
    RUN[statescope run]
    OUT[runs/…<br/>coverage.json・junit.xml・events.jsonl]
  end
  CS --> AN --> IMP --> CHK
  DEF --> EXP -->|statescope-index/1| VP --> CHK
  RUN --> OUT -->|取り込み| CHK
  CHK -->|不足 = 新しいアイテム| LED
  CHK -->|選んだシナリオ| RUN
```

- **技術**: 追加の依存なし。TraceLoop は C#（.NET 10）で JSON・XML を読むだけ（`System.Text.Json`・`System.Xml`）。StateScope の新しい出力も Core の型からの JSON（StateScope の決まり「スキーマの正は Core の型」に合う）。
- **通信なし**: どちらも同じ PC のファイルを読み書きするだけ。StateScope の実行の記録（`runs/`）は画面の値を含みうるので、**TraceLoop は値を読まない**: 読むのは状態の名前・制約の名前・回数・判定・実行の ID と版だけ（TraceLoop の「ログに中身を書かない」、StateScope の「実の記録はコミットしない」を両方守る）。
- **順序の決定性**: 同じ索引・同じ実行の記録・同じ台帳なら、点検の結果は同じ（並びも固定）。StateScope の `rejudge` と同じ考え方。

---

## 4. ソフトウェア構成

### TraceLoop 側（新しい部品）

| 部品 | 層 | 役割 |
|---|---|---|
| `Verify/StateScopeIndexReader` | Core | `statescope-index/1` を読み、確認点（`VerificationPoint`）とシナリオの手順（`ScenarioStep`）にする |
| `Verify/PointLinker` | Core（純粋） | 解析結果（XAML の名前・文字列リテラル・入口）と確認点を結ぶ。結び付きの確かさ（確実／推定）と根拠を付ける |
| `Verify/RunResultReader` | Core | `coverage.json`・JUnit・`events.jsonl` の要約（判定・状態の訪問・制約のきっかけ・実行の ID・ラベルの版）を読む。値は読まない |
| `Verify/SufficiencyChecker` | Core（純粋） | 変更要求の影響の候補 + 結び付き + 実行の結果 → 過不足（§6.3）。時計に触らない（基準の時刻は引数） |
| `Verify/ScenarioSelector` | Core（純粋） | 不足と結び付きから、流すシナリオの最小の組を選ぶ |
| SQLite の表 `vp_points`・`vp_links`・`vp_runs`・`vp_visits` | Core（索引） | 作り直せる控え（spec 03 §3.6.11 の方針どおり） |
| `trace verify link / import / check / plan` | Cli | 下の §6.4 |
| 変更要求の画面の「動作確認」タブ | App | 同じ Core を呼ぶ（UI だけの経路を作らない） |

### StateScope 側（提案。StateScope の仕様で決める）

| 部品 | 役割 | 既存か |
|---|---|---|
| `statescope export <defs> --index [--out file]` | 解決済みの定義（`like:`・既定値を展開した後）を `statescope-index/1` で書く: 端末・画面と要素の選び方（AutomationId・Name・CSS・プローブのキー）・状態と `expect` のキー・操作・禁止・制約・一致の規則・出来事・ダイアログの扱い・シナリオの手順（どの端末で何を押し、どの状態に届くか）・定義の版（ハッシュ） | **新設**（Core の `DefinitionSet` から作る純粋関数） |
| `coverage.json` | 端末ごとの入った状態と回数・遷移・制約のきっかけ | 既存（1.8A） |
| `junit.xml` | シナリオごとの合否 | 既存（1.46A） |
| 記録の `labels` | 対象の版（`target.rev`）を入れる運用 | 既存の仕組み（`labels:`）の使い方の約束だけ |

StateScope 側の追加は `export --index` 1 つで済む。TraceLoop が StateScope の YAML を直接読む案もあるが、`like:`・既定値・検証の規則を二重に実装することになり、StateScope の版が上がるたびに壊れるので採らない（§9 Q-3）。

---

## 5. デバッグ容易性

- **headless で全部通る**: `trace verify link|import|check|plan` は CLI だけで完結し、TraceLoop の既存のシナリオ（`tests/scenarios/*.scn`）で回帰を書ける。StateScope 側の `export --index` も純粋関数なので単体テストで固定できる。
- **説明できる点検**: `trace verify check --explain <確認点|関数>` が「なぜ不足か」を結び付きの経路（関数 → XAML の名前 → 画面の要素 → 状態 → シナリオ → 最後の実行）で出す（`trace impact --explain` と同じ作り）。
- **ログ**: TraceLoop の JSONL ログに、ファイル名・件数・ID・実行の ID だけ（`verify.link` の確認点 N・結び付き 確実 N/推定 N・結び付かない要素 N、`verify.import` の実行 N・シナリオ N）。要素の値・画面の文言は書かない。
- **作り直せる**: 確認点・結び付き・実行の要約は SQLite。消しても `export` のファイルと `runs/` から作り直せる。人が確かめた結び付き（推定の採否）だけ YAML に残す（spec 03 §3.6.8 の `certainty` の規則をそのまま使う）。
- **試行のスクリプト**（`prototype/statescope-link/`）は、製品にする前の点検の規則の検証台。規則を変えたら試行を流し直して、§7 の数字の変わり方を見る。

---

## 6. 詳細設計

### 6.1 設定（台帳）

```yaml
# ledger.yml（共有してよい内容。PC ごとのパスは local.yml）
verify:
  statescope:
    - name: "main"                 # 定義フォルダの名前
      root: "app"                  # 対象システムの root（どのソースに結ぶか）
      defs: "test/statescope"      # root からの相対、または local.yml で絶対パス
      runs: "test/statescope/runs" # 実行の記録の場所（読むだけ）
      layers:                      # 変えた機能 → 求める確かめの層（§6.3 の L）。省略時は既定の表
        default: ["unit", "scenario"]
```

### 6.2 データの対応（確認点と結び付き）

**確認点（`VerificationPoint`、SQLite・作り直せる）**

| 種類 | StateScope の元 | 確認点のキー | 結び付く UI の要素 |
|---|---|---|---|
| 状態 | `model.terminals.<t>.states.<s>` の `screen` と `expect` | `state:<t>.<s>` | `expect` のキーの要素（`btnNew.enabled` → `btnNew`） |
| 操作 | `states.<s>.actions`・シナリオの `do` | `action:<t>.<s>:<name>` / `do:<t>:<element>` | 押す・入れる要素 |
| 禁止 | `forbidden` | `forbid:<t>:<name>` | ダイアログの名前・プロセス |
| 制約 | `constraints` | `constraint:<name>` | `when`/`then` の端末・状態・`data` の要素 |
| 一致 | `agreements` | `agreement:<name>` | 両側の要素・データ源のキー |
| 出来事 | `events`（`probe:`・`log:`） | `event:<t>.<name>` | プローブの名前（ソースの `StateProbe.Event("…")`）・ログの文の型 |
| ダイアログの扱い | `dialogs` | `dialog:<t>.<name>` | ダイアログの要素 |

**結び付き（`PointLink`）**: 確認点 → ソースの記号。経路と確かさ:

| 経路 | 確かさ | 例 |
|---|---|---|
| 要素の AutomationId = XAML の `x:Name` → その要素のイベントの処理関数（解析部品の「XAMLイベント」の入口） | 確実 | `btnSubmit` → `MainWindow.OnSubmit` |
| プローブの名前 = ソースの文字列リテラル（`StateProbe.Event("ticket.issued")`） | 確実 | `event:reception.issued` → 呼んでいる関数 |
| ログの出来事の型・文 = ソースのログ呼び出しの文字列 | 推定 | `called` → サーバーの `Call` |
| 要素の Name（表示の文言）・CSS の選び方 = XAML・HTML の文字列 | 推定 | `button:has-text("登録")` |
| 状態 → その画面（`screen`）の XAML ファイルの関数全体 | 推定（粗い） | 画面の切り替えの規則 |

TraceLoop の解析部品はすでに「XAML の名前・結線」を入口として出している（spec 04 §4.2、FocusCoach の実測で XAML の名前が洗い出しの精度に効いた）。足すのは**文字列リテラルの索引**（プローブ・ログの名前）だけ。

**台帳（YAML）に残すもの**: 人が採用した確認点だけを検査事項 T にする（`aspect` = 状態／外部入出力／異常…、`existing_tests` に StateScope のシナリオを `kind: "シナリオ"` の anchor で）。確認点の全部は YAML にしない（件数が多く作り直せるため。spec 03 §3.6.8 と同じ方針）。

**実行の結果（SQLite、U-03-5 の「自動のテスト結果は SQLite」の決定に乗る）**: `vp_runs`（実行の ID・日時・定義のハッシュ・対象の版 `target.rev`・結果）、`vp_visits`（実行 × 確認点 → 回数・判定）。開発アイテムを「テスト済み」に進めたら、`evidence` に `kind: テスト結果`・`ref: statescope:<実行の ID>/<シナリオ>` を識別子で残す（FN-07）。

### 6.3 過不足の点検の規則（変更要求 1 件ごと）[仮案]

入力: 変更要求の影響の候補（`trace impact --cr` の予算内、または開発アイテムの anchor）、確認点と結び付き、実行の結果、基準の版（その変更が入ったコミット）。

| 種類 | 条件 | 出すもの |
|---|---|---|
| 不足: 確認点なし | 影響の候補の関数が、どの確認点にも結び付かない（画面に出る関数なのにモデルが見ていない） | 影響確認アイテム「モデルに確認点を足す」＋ StateScope の下書きへの入力 |
| 不足: シナリオなし | 確認点はあるが、どのシナリオの手順も届かない・操作しない（静的） | 追加テストアイテム「シナリオを足す」 |
| 不足: 通っていない | シナリオはあるが、基準の版以降の実行で、その確認点を訪れていない（`coverage.json`）／判定が合格でない | 影響確認アイテム「流し直す／直す」 |
| 古い | 最後に通った実行が基準の版より前 | 「流し直す」（シナリオの選別リストに入る） |
| 層の不足 | 変えた機能が求める層（単体・シナリオ・自己試験など、§6.1 `layers`）の合格の記録が無い | 影響確認アイテム |
| 過剰（選別） | 影響のどの確認点にも触れないシナリオ | 今回の確認では流さなくてよい（夜間の全数には残す） |

- **完了判定への効き**: 不足から作ったアイテムは普通の開発アイテム（影響確認・追加テスト）なので、既存の完了判定（spec 03 §3.5）がそのまま止める。「足さないと決めた」ときは対象外（理由必須）。
- **要確認との関係**: 確認点に結び付いた関数のハッシュが変わったら、その確認点を通った実行は「古い」になる（spec 03 §3.5 の「コードが変わった」と同じ計算。伝わりは 1 段）。

### 6.4 CLI

```
trace verify link   [--defs main]              # export の索引を読み、確認点と結び付きを作り直す（SQLite）
trace verify import <runDir|runsDir> [--defs main]   # coverage.json・junit.xml の要約を取り込む（値は読まない）
trace verify check  --cr C2612_004 [--explain X] [--json]   # 過不足の一覧。--apply で不足をアイテムにする（人の操作）
trace verify plan   --cr C2612_004 [--format statescope]    # 流すシナリオのリスト（statescope run --scenario に渡せる形）
```

`check` は何も書かない（`sweep` と同じ）。アイテムにするのは `--apply`（人が実行）か、画面の「アイテムにする」。

### 6.5 クラス（TraceLoop 側の Core）

```mermaid
classDiagram
  class VerificationPoint { +string Key; +PointKind Kind; +string Terminal; +string[] Elements; +string DefsHash }
  class ScenarioStep { +string Scenario; +int Index; +string Terminal; +string? DoElement; +string? ReachState }
  class PointLink { +string PointKey; +string Symbol; +Certainty Certainty; +string Basis }
  class RunSummary { +string RunId; +DateTime At; +string DefsHash; +string? TargetRev; +Dictionary~string,string~ Verdicts }
  class Visit { +string RunId; +string PointKey; +int Count; +string Verdict }
  class SufficiencyFinding { +FindingKind Kind; +string PointKey; +string[] Symbols; +string[] Scenarios; +string Reason }
  class SufficiencyChecker { +Check(impact, links, steps, runs, baseRev, layers) SufficiencyFinding[] }
  class ScenarioSelector { +Select(findings, steps) string[] }
  SufficiencyChecker ..> VerificationPoint
  SufficiencyChecker ..> PointLink
  SufficiencyChecker ..> ScenarioStep
  SufficiencyChecker ..> RunSummary
  SufficiencyChecker ..> Visit
  ScenarioSelector ..> SufficiencyFinding
```

### 6.6 シーケンス（変更要求 1 件の確認）

```mermaid
sequenceDiagram
  actor Dev as 開発者
  participant TL as trace（TraceLoop）
  participant SS as statescope
  Dev->>TL: trace impact --cr C2612_004（影響の候補）
  Dev->>TL: trace screen C2612_004（振り分け・アイテム）
  Dev->>SS: statescope export defs --index
  Dev->>TL: trace verify link
  Dev->>TL: trace verify check --cr C2612_004
  TL-->>Dev: 不足: 確認点なし 2・シナリオなし 1・古い 3 / 過剰 8
  Dev->>TL: trace verify check --cr C2612_004 --apply（不足をアイテムに）
  Dev->>TL: trace verify plan --cr C2612_004
  TL-->>Dev: register, call, cancel
  Dev->>SS: statescope run defs --scenario register,call,cancel --junit
  Dev->>TL: trace verify import runs/<id>
  Dev->>TL: trace verify check --cr C2612_004（通ったものは消える）
  Dev->>TL: trace cr close C2612_004（不足のアイテムが残れば止まる）
```

---

## 7. 試行: StateScope の拡張履歴での確認

### 7.1 やったこと

対象は **StateScope 自身**（C#、Core・Host・Agent・Desktop・Probe・サンプル。dev リポジトリ `8532dcf` = 1.49A まで、81 コミット）。StateScope は「単体テスト・自己試験（StateScope で StateScope を試す）・サンプルの実行・eval」の 4 つの層の関門を版ごとに `docs/plan.md` に記録しているので、**「確かめた」の記録が実際にある題材**として向いている。

1. `trace init` で台帳を作り（root `ss` = StateScope のリポジトリ。読むだけ）、`trace scan --reverse` で解析（記号 1248・呼び出し約 2,400。Linux なので WPF の参照が欠け、入力の品質は「低下」）。
2. `history.py`: git の履歴から、版のコミットごとに変えたファイル・C# の変えた関数・新しい定義のキー・デスクトップ画面の `x:Name`、plan.md の関門の表と「確かめていないこと」を取り出した（変更 47 件）。
3. `make_import.py`: それを `traceloop-import/1` にして `trace import`（**機能 17・変更要求 47・アイテム 740 を取り込み、`trace check` はエラー 0**）。機能は StateScope のフォルダの割り当て（人が名前を付けた機能の代わり）。
4. `assess.py`: 版ごとに §6.3 を StateScope の事情に合わせた 5 つの観点で点検（下表）。影響の候補は `trace impact --file <変えたファイル> --json` の予算内。
5. 不足を `import-gaps.yaml` にして同じ変更要求の新しいアイテム（未着手）として取り込み（**54 件**）、`trace backlog` に出ることを確かめた。

| 観点 | StateScope での見方 | §6.3 との対応 |
|---|---|---|
| L 層 | 変えた機能が求める層（StateScope の CLAUDE.md の関門と「自己試験の見直し表」から作った表）が、関門の記録で合格か | 層の不足 |
| K 書き方 | 新しい定義のキー（`dialogs`・`sync` など）を、サンプル・自己試験のシナリオ・モデルで使っているか（その版の時点で `git grep`） | 確認点なし／シナリオなし（**StateScope の機能そのものの確認点**） |
| N 画面 | デスクトップ画面に足した `x:Name` を自己試験の画面・モデル・シナリオが参照しているか | シナリオなし（UI の要素の水準） |
| U 関数 | 変えた Core・Host の関数と影響の候補に、単体テストから呼び出しで届くか（深さ 4 まで） | 単体の層の詳細 |
| R 残り | plan.md の「確かめていないこと」の、その版の項目 | 情報（判定を下げない） |

### 7.2 結果（関門の記録がある 1.12A〜1.49A の 32 版）

| 判定 | 版の数 | 主な中身 |
|---|---|---|
| 十分 | 4 | 1.14A・1.25A・1.43B・1.44A |
| 一部 | 27 | 新しいキーがシナリオで使われていない、eval を理由つきで省いた、単体が届かない関数が結合の層だけで確かめ |
| 不足 | 1 | 1.12A: プローブ（C#・Node）を変えたのに、プローブの試験の記録が無い |

**層（L）はほぼ毎版通っている**: 単体は全版合格、サンプルは全版合格、自己試験は 1.33A〜1.35A と 1.41A 以降「要確認」混じり（画面の切り替えの 0.5 秒の既知の揺らぎ）、eval は省いた版が 10（全部に理由が書いてある。うち 1.49A は記録なし）。

**詳細な水準（K・N・U）で初めて見えたこと**:

1. **新しい定義のキー 29 個のうち、サンプル・自己試験のシナリオで使われているのは 3 個（`like`・`launchWith`・`sync`）だけ**。20 個は単体テストの YAML の文字列だけ、6 個はどこにも書かれていない（既定値でしか動いていない。例 `actWait`・`goto`・`reload`・`last`）。たとえば 1.38A〜1.40A の WPF の標準コントロール対応（`expand`・`collapse`・`addSelect`・`cell`・`itemName`）は、試作 S-9 と単体テストでは確かめたが、**回帰の関門（サンプル・自己試験）にはどれも入っていない**。plan.md の「確かめていないこと」とも合う。1.47A の `known`・`notify`、1.36A の `startupGrace`・`allowUnchanged` も同じ形。→ 後の版で壊れても関門が気づかない。
2. **`Runner.cs`（1,364 行、実行の中心）は、変えた関数のうち 48 個に単体テストが届かない**（全体で変えた関数 305 個のうち、単体が届く 248・結合の層だけ 53・ライブラリから呼ばれる 3・どれでもない 1）。結合の層（サンプル・自己試験）は通っているが、**その実行がどの関数を通ったかは記録に残らない**ので、「通った」と言える根拠が無い。1.43A の `sync`（`RunSyncAsync`・`SyncError` など 6 個）、1.45A のダイアログの扱い（`AnswerAsync`・`HandlesNow` など）が典型。
3. **影響の候補（`trace impact`、予算内）のうち単体が届くのは 750/1,202（62%）**。届かないものの上位は毎版同じ `Runner` の関数群で、「どの変更でも影響に入るのに、単体では誰も見ていない」場所が一目で分かる。
4. **デスクトップ画面の名前**: 1.1A で足した `x:Name` 64 個のうち、自己試験が今参照しているのは 23 個。参照していないもののうち操作の要素は `TriageButton`（AI の仕分け）・`ReportButton`・`ConfigureButton`・`TokenBox`・`CheckButton`（1.7A）・`AttachBox`（1.7A）・`ReviewReportButton`（1.12A）など（残りは見た目の部品 `Bd`・`PART_Track` など）。自己試験の「見直し表」は変えたときに見直す場所を示すが、**一度も試していない操作**は見直しの対象にならない。

### 7.3 試行の数字の信頼性（限界）

- **静的な呼び出しだけ**: 単体が「届く」は呼び出しの経路があるという意味で、そのテストが本当にその分岐を確かめたかは分からない。逆に、ライブラリ経由（YamlDotNet の変換器など）は届かないと出る（3 個は外した）。
- **関数の対応は名前で**: 過去の版の変えた関数は、git の差分の見出しと追加行の宣言から名前で取り、今（HEAD）の記号に名前で当てた。名前の変わった・消えた関数は数に入らない（305 個は当てられた分だけ）。
- **解析の入力の品質は「低下」**（Linux で WPF の参照パックを読めない。Agent・Desktop の呼び出しの一部が「推定」か欠け）。Windows の業務 PC で流せば上がる見込み。
- **機能の分け方・求める層の表は試作の仮置き**（StateScope の CLAUDE.md の表から作った）。人が見直せば判定は変わる。
- **関門の記録は文章から読んだ**: 「合格」「省いた」「要確認」の語で判断した。複数の版をまとめたコミットは最後の版の行を使った。
- **StateScope の外での確認は見えない**: Uptime Kuma・試用 E・S-9 などの題材での確認は plan.md の文にあるだけで、記録のファイルは無い（K の「単体のみ」の一部は、実際には外の題材で確かめている）。→ §8 S-3。

---

## 8. 試行で見えた課題（両ツールへ）

| # | 対象 | 課題 | 案 |
|---|---|---|---|
| T-1 | TraceLoop | 過去の履歴を取り込むと全アイテムが「実装済み」で未了が 794 件。取り込みでは「確認済み」を付けられない（人の確認のため。spec 04 §4.7 の決まり） | 関門の記録・テスト結果の取り込みを根拠に、**変更要求ごとに一括で「テスト済み」へ進める**操作（`trace verify import` の後に `--apply`）。「確認済み」は人のまま |
| T-2 | TraceLoop | 取り込みの検査が、題名の `${secret:name}` をパスワードらしい文字列として警告した（誤検出） | `${secret:…}` の書式は値ではないので、検査の規則から外す（小さな直し。業務の題材でも起きうる） |
| T-3 | TraceLoop | 検査事項 T が 0 件なので、`trace check` の「検査事項がない機能」が 17 件出るだけで、確認の中身に踏み込めない | 確認点（§6.2）から T の候補を出す（人が採用）。残件 1「検査事項の生成と確認の状態」と同じ場所 |
| T-4 | TraceLoop | `trace impact` の候補にテストの関数も入る（予算の一部を使う） | 影響の候補とテストを分けて出す（テストは「やり直す検査」として別の列。FN-08） |
| S-1 | StateScope | 新しい定義の書き方を、回帰の関門（サンプル・自己試験）で使う決まりが無い（29 個中 3 個） | 「新しいキーはサンプルか自己試験の定義で 1 回は使う」を関門に足す。今回の点検（K）を `scripts/` に置けば機械で確かめられる |
| S-2 | StateScope | 結合の層がどの関数を通ったかが残らない（`Runner` の 48 個） | サンプルの実行をホストのコードの網羅（coverlet などの MIT のもの）つきで流すと、`Runner` の到達が測れる。または `Runner` の判断を Core の純粋関数に移す（StateScope の決まり「判断は Core に」に沿う） |
| S-3 | StateScope | 外の題材（Uptime Kuma・S-9 など）での確認は文章だけ | 外の題材の実行も `runs/` の要約（`coverage.json`・`junit.xml`）を残す運用にすれば、TraceLoop が根拠として数えられる |
| S-4 | StateScope | 一度も試していない画面の操作（`TriageButton` など）は「見直し表」の対象にならない | 自己試験の網羅（`coverage.json`）とデスクトップの `x:Name` の一覧の差を、関門で出す |

S-1〜S-4 は StateScope 側の改善の候補で、この文書では提案に留める（StateScope の仕様・plan で扱う）。

---

## 9. 未決事項（利用者に決めてほしいこと）と進め方

| # | 問い | 推奨 | 代案 |
|---|---|---|---|
| Q-1 | 連携の点検（§6.3）をどちらのツールに持たせるか | **TraceLoop**（影響範囲・変更要求・完了判定を持つ側。StateScope は「定義の索引」と「実行の要約」を出すだけ） | StateScope に `--changed-files` を渡して選別させる（影響範囲の計算を StateScope に二重に持つことになる） |
| Q-2 | 確認点を台帳のどこに置くか | **SQLite（作り直せる）。人が採用したものだけ検査事項 T** | 全部を T として YAML に（件数が多く、共有の差分のノイズになる） |
| Q-3 | StateScope 側に `export --index` を足すか | **足す**（StateScope の Core の型から作る。`like:`・既定値の解決を TraceLoop に二重に持たない） | TraceLoop が StateScope の YAML を直接読む（版が上がるたびに追従が要る） |
| Q-4 | 試行の次の段 | **StateScope のサンプル（受付・表示・管理）で、要素名の結び付き（§6.2）から過不足（§6.3）までを縦に 1 本通す試作**（Windows で。サンプルの仕込みのバグを「変更」に見立て、不足と選別が正しく出るかを測る） | 業務の題材でいきなり試す（結び付きの規則の当たり外れが分からない） |

**進め方（案）**: Q-1〜Q-4 が決まったら、(1) 試作 `prototype/statescope-link/` を StateScope のサンプルで縦に通す（要素名・プローブの名前の結び付きの精度を測る）→ (2) spec 04 に新しい FN（「動作確認の充分性」、FN-08 影響範囲の表示と FN-07 状態管理の拡張）、spec 03 に確認点の表、spec 05 に `trace verify` を書く → (3) TraceLoop の製品のコードに入れる（Core → CLI → 変更要求の画面）。StateScope 側の `export --index` と S-1〜S-4 は StateScope の側で検討する。

---

## 10. 決定と、縦の 1 本の試作の結果（2026-12-13）

**決定（利用者、§9 の Q-1〜Q-4 を推奨どおり）**: 点検は TraceLoop、確認点は SQLite（人が採用したものだけ検査事項 T）、StateScope に `export --index`、次の段はサンプルで縦に 1 本。spec 04 §4.9（FN-14、[仮案-53]）に書いた。

### 10.1 StateScope 側: `export --index`（StateScope 1.50A、ブランチ `claude/dazzling-archimedes-6asx88`）

`statescope export <defs> --index [--out file]` → `statescope-index/1`（StateScope の spec 04 §4.5.1）。端末・要素の選び方（screens に無い要素は `implicit`）・状態と `expect` のキー・操作・禁止・出来事・ダイアログの扱い・制約と一致の規則が読む要素（`refs`）・シナリオの手順（`parallel` は `3.1`、`sync`）。**名前と参照だけ**（入力の値・起動の引数・URL のホスト・時刻は書かない、同じ定義なら同じ内容）。試作で足りなかった **http のデータ源の URL のパス**を足した。単体テスト 6 件、Linux で 292 中 290 合格（落ちる 2 件は前からの Windows 専用のテスト）。サンプル: 端末 8・状態 30・制約 13・シナリオ 12。

### 10.2 縦の 1 本（`prototype/statescope-link/vertical.py`）

入力: サンプルの索引、サンプルのソースを `trace scan --reverse` した台帳（記号 65、Linux なので入力の品質「不良」）、サンプルのソース（読むだけ）。

| 段 | 結果 |
|---|---|
| 部品 | 84（関数 ＋ サーバーの `app.MapXxx` ごとの最上位の文 ＋ 管理画面の JS の関数・処理） |
| 辺 | 174。プロセスをまたぐ辺 11（HTTP の経路 9、SignalR のメッセージ 2: `changed`・`job`） |
| 要素の結び付き | **27/27（全部「確実」= 名前の文字列）**。WPF はコードで作る `Btn("登録", "btnSubmit", …)`、WinForms は欄の初期化子 `Name = "lstWaiting"`、Web は `data-testid` |
| 出来事の結び付き | 10/10（プローブの名前 `ticket.issued` など、ログの文の型 `registered` など） |
| 確認点 | 91（状態 30・操作 21・禁止 13・出来事 10・制約 13・一致 2・ダイアログの扱い 2）。部品に結び付いたもの 90 |

**仕込みのバグ 15 個を「変更」に見立てた選別**（バグの `Bugs.On("…")` の行の部品を変えたとみなし、流すシナリオを選ぶ。正解は `sample/eval.ps1` の `$Expect`）:

| 測ったもの | 結果 |
|---|---|
| 見つけるはずのシナリオを選んだ（取りこぼし 0） | **15/15** |
| 流すシナリオの数（平均） | **6.9 / 12**（全部を流すより 43% 少ない） |
| 絞れた例 | 取消の通知（`cancel-no-notify`）2、続けて呼び出し（`recall-no-notify`）3、切り出し（`crop-offset`・`slow-image`・`cancel-uploads`）2〜3 |
| 絞れなかった例 | 受付の登録の経路のバグ（`name-exception`・`double-register`・`race-number` など 10 個）は 9。登録はほとんどのシナリオが通るため |
| 最小の組（確認点の網羅だけで選んだもの）の取りこぼし | 7 割を取りこぼす（`name-exception` は `!` の入力のシナリオだけが見つける）→ **流すのは最小の組でなく、変更を実行して影響する確認点を見るシナリオ全部**（spec 04 §4.9 の規則 5） |

**過不足の指摘**（実行の記録はまだ無い。Windows のエージェントが要る）: 「シナリオなし」は**途中の状態**（`Sending`・`Preparing`・`Connecting`）に集中した。シナリオは通り過ぎるが `reach` で確かめない状態で、実行の網羅（`coverage.json`）で「通ったか」を足せば解ける。実行の記録の読み取り（`verdicts.json` の判定と制約のきっかけ、`coverage.json` の状態）は、架空の記録で経路だけ確かめた（不合格・きっかけの無い制約・記録の無いシナリオを出した）。

**試作で直した誤り**（最初は 15/15 だが 11.6/12 で絞れなかった）: (1) HTML の最上位のスクリプトがファイル全体だったので、管理画面を起動しただけで全部の API に届いていた → 関数の外の行だけに、(2) コンストラクタの中で処理を**登録する**行の呼び出し（`Btn(…, () => Submit())`）を実行と数えていた → 登録の行は除く（ただし `Load +=` などの起動の出来事は実行）、(3) 呼び出し元をコンストラクタまで上り、全部の要素に広がった → 入口で止める、(4) 欄の初期化子がどの関数にも入らず、表示端末の要素が結び付かなかった → コンストラクタに入れる。

### 10.3 見えた課題

| # | 対象 | 課題 | 案 |
|---|---|---|---|
| ~~V-1~~ | StateScope | ~~`coverage.json` が実行全体の数（シナリオ別でない）~~ → **StateScope 1.55A で解消**: `coverage.json` の `scenarios`（シナリオ別の状態・遷移・制約のきっかけ・出来事、1 回以上のものだけ）。`vertical.py --runs` が読み、2 本を流した記録 1 つで §10.4 と同じ結論が出た（2026-12-13） | 製品化（U-04-5）の記録の読み取りは `scenarios` を主に、無い古い記録だけ「1 本だけの実行なら実行全体の数」で補う |
| V-2 | TraceLoop | 解析部品が minimal API の lambda（`app.MapPost("/api/…", …)`）を 1 つの `<Main>$` にまとめ、行の範囲も 1 行になる | 経路ごとの入口（API の入口）として記号を分ける（解析部品の拡張。U-02-1 の入口の種類「API」） |
| V-3 | TraceLoop | 名前の文字列・HTTP の経路・メッセージ名の索引が無い（試作は Python で文字を探した） | 解析部品に**文字列リテラルの索引**（関数・行つき）を足す。結び付きと、プロセスをまたぐ辺の両方に使う |
| V-4 | 両方 | 入力の条件で決まる不具合（`!` を含む名前）は、静的には絞れない（登録を通るシナリオが全部残る） | 索引は値を出さない決まりなので、条件の文字と入力の値の照合は TraceLoop がシナリオの YAML を手元で読む案か、人の振り分けで。今は「流すシナリオ全部」で安全側 |
| ~~V-5~~ | 両方 | ~~実行の記録が無いので「通っていない・古い」は架空の記録でしか確かめていない~~ → **2026-12-13 に実際の記録で確かめた**（§10.4） | StateScope の Linux 対応（StateScope の開発のリポジトリの `docs/proposals/linux-support-2026-12-13.md` の L-1、ブランチ `claude/dazzling-archimedes-6asx88`）でサーバー＋Web＋データ源のシナリオをクラウドで流せれば、実際の記録で確かめられる |

### 10.4 実際の実行の記録で（2026-12-13、StateScope 1.51A の Linux のエージェント）

StateScope 1.51A でエージェントが Linux で動くようになり（Web・ログ・データ源）、サンプルの Linux の部分（`sample/statescope-linux`: サーバー・`db`・`jobs`・Web の管理画面、シナリオ `admin-call-empty`・`admin-send-image`）が**クラウドのセッションで流れた**（3 回とも合格）。その実行の記録（`verdicts.json`・`coverage.json`）を `vertical.py --runs` で読み、変更 4 件（架空。サーバーの関数・API を変えたとみなす）を点検した:

| 変更 | 流すシナリオ（2 本中） | 指摘 |
|---|---|---|
| `POST /api/jobs` を変える（日付が最後の実行より後） | `admin-send-image` だけ | **古い**（最後の実行が変更より前）、シナリオなし: `jobs.Saved`・`jobs.Canceled`（切り出し端末が無いと届かない状態） |
| 同じ（日付が実行より前） | `admin-send-image` だけ | 古いは出ない・判定は合格・1 シナリオの実行の網羅で状態も通っている → 残りは上の「シナリオなし」だけ |
| `TicketStore.CallNext` を変える | `admin-call-empty` だけ | 確認点なし（直接）: 呼び出しの結果を見るのは管理画面の文だけ |
| 切り出しの保存の API を変える | なし | **実行するシナリオなし**（Linux の定義に切り出し端末が無い）、シナリオなし: `server.cropSaved` |

- 「古い」「通っていない」「実行するシナリオなし」が、**架空でない記録で**出た。過剰（流さなくてよい）も 1 本ずつ出た。
- 網羅の割り当て: 2 シナリオを流した実行は、状態の訪問をシナリオに割り当てられない（V-1。制約のきっかけだけはシナリオ別に取れた）。1 シナリオだけの実行（`--scenario`）を 1 回足して、状態まで確かめた。
- 仕込みのバグのうち、Linux の 2 本で見つかるものは無い（通知・登録の経路は表示・受付端末が要る）。Linux の GUI（Qt）の端末は StateScope の L-2・L-3 で足す。

## 付録: 試行の再現

```bash
# StateScope のリポジトリ（読むだけ）を ../statescope-dev に置き、Windows 以外では復元に EnableWindowsTargeting
dotnet restore ../statescope-dev/StateScope.slnx -p:EnableWindowsTargeting=true
L=prototype/statescope-link/prototype-results/ledger
dotnet run --project src/TraceLoop.Cli -- init --ledger $L --system StateScope --root ss=../statescope-dev
#   ledger.yml の roots[0].exclude に "prototype/**" と "probes/**" を足す（試作を解析から外す）
dotnet run --project src/TraceLoop.Cli -- scan --reverse --ledger $L
cd prototype/statescope-link
python3 history.py ../../../statescope-dev
python3 assess.py ../../../statescope-dev --test-features   # テストのファイル → 機能
python3 make_import.py
dotnet run --project ../../src/TraceLoop.Cli -- import prototype-results/import-history.yaml --ledger prototype-results/ledger
python3 assess.py ../../../statescope-dev                   # assessment.md / .json、import-gaps.yaml
# 縦の 1 本（§10）: サンプルの索引（StateScope 1.50A）とサンプルのソースの台帳
dotnet run --project ../../../statescope-dev/src/StateScope.Host -- export ../../../statescope-dev/sample/statescope --index --out prototype-results/sample-index.json
dotnet run --project ../../src/TraceLoop.Cli -- init --ledger prototype-results/ledger-sample --system StateScope-sample --root sample=../../../statescope-dev/sample
dotnet run --project ../../src/TraceLoop.Cli -- scan --reverse --ledger prototype-results/ledger-sample
python3 vertical.py --source ../../../statescope-dev/sample --bugs [--changes prototype-results/changes-history.json] [--runs <runs/>]
# 実際の記録（§10.4）: StateScope の Linux の部分を流した runs/ と、その索引
python3 vertical.py --index prototype-results/linux-index.json --source ../../../statescope-dev/sample --changes prototype-results/changes-linux.json --runs ../../../statescope-dev/sample/statescope-linux/runs --out prototype-results/vertical-linux
dotnet run --project ../../src/TraceLoop.Cli -- import prototype-results/import-gaps.yaml --ledger prototype-results/ledger
dotnet run --project ../../src/TraceLoop.Cli -- backlog --ledger prototype-results/ledger
```

出力（`prototype-results/`）は再生成できるのでコミットしない（`.gitignore` 済み）。
