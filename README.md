# SprintEye (working title: TraceLoop)

*English first, 日本語は後半 ([下へ](#日本語)).*

A traceability tool for derivative development on existing systems whose documents are incomplete. It links requirements, specifications, code, tests, verification results and discussion records by ID and keeps their state in a local **ledger**.

- **Reverse analysis of an existing system**: builds features, relations and check items from the implementation (C# first; Roslyn, with XAML as entry points).
- **Change requests**: starts from the feature you want to change, lists the affected functions and files (ranked, a draft for a person to confirm), numbers the work items, and follows them until the change request is closed.
- **Discussions**: ties decisions and open questions from notes or Excel / CSV Q&A sheets to the work items.
- **New development**: rebuilds the hand-written correspondence table from the artifacts.

It never writes to your source files or documents. Registering the ledger in Git / SVN, writing to a PR or issue, and any external sending (AI included) happen only when you switch them on explicitly; in the alpha the tool itself calls no AI. Logs record file names, counts and IDs only, never source or discussion content.

> **Status: alpha, working title.** The CLI (`trace`) works end to end headlessly: ledger read / validation / index, C# reverse analysis, impact ranking and triage, discussions (Excel / CSV Q&A import), change-request closing and carry-over, a maintenance report. The Windows window (`TraceLoop.exe`: WPF + WebView2 hosting a React UI) has a start-up workflow, a system map, an overview, feature-candidate confirmation, change requests (items, triage, verification, close / cancel) and open discussions. The official name is undecided. Many design choices are still tentative (`[仮案-NN]` in the specification) and the tool has **not yet been used on a real project**. Interfaces and file formats may change without notice. Version history: [docs/Version.md](docs/Version.md).

## Try it

```
dotnet test src/TraceLoop.Tests                                                   # Linux / Windows, no window needed
dotnet run --project src/TraceLoop.Cli -- check --ledger samples/ledger-focuscoach   # validate the fictional sample ledger
```

The window (Windows): see [src/TraceLoop.App/README.md](src/TraceLoop.App/README.md); `TraceLoop.exe demo` opens a fictional sample ledger. Requirements: .NET 10 SDK; Node 24 for the UI build.

Impact analysis was measured against one WPF application of the author's ([FocusCoach](https://github.com/wizardvyrn-sketch/FocusCoach), a separate public project; function recall about 63 %, file recall about 86 % within the budget, `scripts/impact-regression.py`); the pass line and its reasoning are in [docs/spec/](docs/spec/).

## Checking the window from outside (StateScope)

`statescope/` holds 14 scenarios for [StateScope](https://github.com/wizardvyrn-sketch/StateScope) (a separate tool, 1.61A or later) that drive the real window through UI Automation, including checks that read the ledger file written by the screen. Opt-in because it drives a visible window: `scripts/statescope-check.ps1` (guide: [statescope/GUIDE.md](statescope/GUIDE.md)).

## Known limitations

- Verified on one development PC (Windows 11) and on CI; **not used on a real project yet**. Linux runs the tests and the CLI but not the window.
- Only C# is analysed in full. Since 0.85A, `trace verify check` also reads Java / Kotlin function boundaries and string literals to infer cross-language links (nothing more). Links that cannot be traced statically are shown as inferred (推定); automatic output is a draft that a person confirms.
- Impact analysis was measured on one main subject and one second subject; other systems may rank differently.
- The specification, plan and review records are in Japanese (this README, the CLI help and the UI have English where noted in the specification).
- Most of the code and documents were written with an AI coding assistant (Claude Code) under human direction and review.

## License

MIT, see [LICENSE](LICENSE). Third-party packages keep their own licenses: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). Security policy and how to report a vulnerability: [SECURITY.md](SECURITY.md). The publication policy and procedure: [docs/publishing.md](docs/publishing.md).

---

## 日本語

# SprintEye（仮称 TraceLoop）

要件・仕様・コード・テスト・確認結果・協議の記録を ID でつなぎ、手元の「台帳」で状態を管理するトレーサビリティ管理ツール。文書がそろっていない既存システムの派生開発が主な対象。

- **既存システムの逆解析**: 実装から機能・関係構造・検査事項を組み立てる
- **機能拡張**: 変更したい機能から関連事項を洗い出し、ID を振って完了まで追う
- **協議事項**: メモや Excel の Q&A 表の決定・未決を、開発アイテムとつなぐ
- **新規開発**: 手で書く対応表を、成果物から自動で作り直す

元のソースや文書には書き込まない。Git / SVN への登録や外部への送信（AI を含む）は、設定で明示的に ON にしたときだけ行う（アルファ版にはその機能自体が無い）。

> **状態: アルファ版・仮称。** 台帳の読み書き・検査・索引、C# の逆解析と洗い出し（`trace impact`）・振り分け、協議（Excel / CSV の Q&A 表の取り込みを含む）、変更要求の完了・持ち越し、保守資料の出力が CLI（`trace`）で動く。画面（`TraceLoop.exe`）は「はじめる」（台帳の作成〜取り込み）・システムマップ・台帳の概要・機能候補の確定・変更要求（開発アイテム・振り分け・動作確認・完了・中止）・未決一覧。正式名は未定、多くの決定は仮案のままで、**実案件での運用はまだ**。形式や使い方は予告なく変わる。版の履歴は [docs/Version.md](docs/Version.md)、再開点と次の作業は [docs/plan.md](docs/plan.md)。

## 試す

```
dotnet test src/TraceLoop.Tests                                   # Linux / Windows（窓は要らない）
dotnet run --project src/TraceLoop.Cli -- check --ledger samples/ledger-focuscoach
```

画面（Windows）は [src/TraceLoop.App/README.md](src/TraceLoop.App/README.md)（`TraceLoop.exe demo` で架空の見本の台帳を開く）。業務試行の配布物と手順は [docs/trial/TRIAL-GUIDE.md](docs/trial/TRIAL-GUIDE.md)。

## 既知の制限

- 確かめたのは開発に使う PC（Windows 11）と CI だけで、**実案件での運用はまだ**。Linux ではテストと CLI は動くが、窓は動かない。
- 本格的な解析は C# だけ。0.85A から `trace verify check` は Java・Kotlin の関数の切れ目と文字列の定数だけを読み、言語の境目の結び付きを推定する。静的にたどれない結びは「推定」と表示し、自動の出力は人が確かめる下書き。
- 洗い出しの測定は主な題材 1 つと 2 つ目の題材 1 つだけ。ほかのシステムでは順位が変わりうる。
- 仕様書・計画・レビューの記録は日本語。
- コードと文書の多くは、人の指示とレビューのもとで AI のコーディング支援（Claude Code）が書いた。

## フォルダ

| 場所 | 内容 |
|---|---|
| [src/](src/) | 製品のコード（Core・解析部品・CLI・画面の窓・契約・テスト）。[src/README.md](src/README.md) |
| [tests/](tests/) | 台帳操作のシナリオ（`*.scn`。`dotnet test` の中で流れる） |
| [samples/](samples/) | **架空の**見本（台帳・C# のサンプル・Q&A 表・取り込みファイル） |
| [statescope/](statescope/) | 画面を外から確かめる StateScope の定義（14 シナリオ）。書き方は [statescope/GUIDE.md](statescope/GUIDE.md) |
| [scripts/](scripts/) | 配布・CI の手元実行・測定・公開前の点検のスクリプト |
| [prototype/](prototype/) | 使い捨ての検証（スパイク）。製品のコードではない |

## 文書

| 場所 | 内容 |
|---|---|
| [docs/spec/](docs/spec/) | 仕様書（決定の正）。01 概要 / 02 構成・環境・外部送信 / 03 台帳と ID / 04 機能 / 05 画面と CLI / 06 AI 補助 / 07 技術スタックと段階 / 08 デバッグ・ログ |
| [docs/plan.md](docs/plan.md) | 進捗、現在のステップ、次の作業、注意点 |
| [docs/Version.md](docs/Version.md) | 版の履歴 |
| [docs/trial/](docs/trial/) | 業務試行の手順書・計画・記録用紙 |
| [docs/guides/](docs/guides/) | Windows での確認の手順・実装のときの注意 |
| [docs/review/](docs/review/) | 設計検討・レビュー・測定の記録 |
| [docs/background/](docs/background/) | 入力資料（提案書、検討記録）。仕様書と食い違うときは仕様書が優先 |
| [docs/adr/](docs/adr/) | 技術判断の記録 |
| [docs/publishing.md](docs/publishing.md) | 公開の方針と手順 |

AI（Claude Code）で作業するときの指示は [CLAUDE.md](CLAUDE.md)。

## ライセンス

MIT（[LICENSE](LICENSE)）。依存パッケージは各自のライセンス: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。セキュリティの方針と脆弱性の報告: [SECURITY.md](SECURITY.md)。
