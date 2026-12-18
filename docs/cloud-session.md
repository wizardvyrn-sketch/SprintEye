# Claude Code クラウドセッションでの検証

> **対象外（2026-12-13 利用者: Claude のクラウド環境での開発は、その制約ごと一旦除外する）。** 2026-11-05 から使っていない。開発はローカル端末だけで進め、クラウドで動くための準備・制約（この文書、`scripts/cloud-setup.sh`、CLAUDE.md を自己完結にする理由など）は保守しない。下の内容は 2026-11-05 時点の記録で、今の構成と合っている保証はない（再開するなら確かめ直す）。

FocusCoach の開発側（非公開）の cloud-session.md と同じ仕組みを使う。クラウドでは**技術要素の検証プロト**と仕様書の検討を行い、Windows 固有のものはローカルで確認する。

## 仕組み

- クラウドセッション(claude.ai/code)は、GitHub の `wizardvyrn-sketch/SprintEye` を Linux コンテナに clone して作業する。**リポジトリが GitHub にあることが前提**。
- 開始時に `.claude/settings.json` の SessionStart フックが `scripts/cloud-setup.sh`(.NET 10 SDK の導入。`CLAUDE_CODE_REMOTE=true` のときだけ)と `scripts/session-sync.sh`(リモートとの同期チェック)を実行する。
- 作業ルールはリポジトリ直下の `CLAUDE.md`(ホームの CLAUDE.md はクラウドから見えない)。

## 初回の準備(利用者が行う)

1. claude.ai/code で GitHub と連携し、`wizardvyrn-sketch/SprintEye` へのアクセスを許可する(Claude GitHub App)。
2. 環境(Environment)を作成または選択する。
3. **ネットワーク設定**: 次のドメインを許可する。ログに `[cloud-setup] WARNING` が出たら不足している。
   - `archive.ubuntu.com` / `security.ubuntu.com`(apt)
   - `dot.net`、`builds.dotnet.microsoft.com`(dotnet-install)
   - `api.nuget.org`(NuGet)
   - `registry.npmjs.org`(画面の試作を試すとき。Node が環境にあること)
4. 最初に「docs/plan.md を読んで、docs/review/ のプロトの手順から始めて」と指示する。

## クラウドでできること / できないこと

| できる | できない(ローカルで確認) |
|---|---|
| 仕様書の検討・編集 | WPF + WebView2 の窓、JSON メッセージの橋渡し |
| Roslyn による C# の入口・呼び出し関係の抽出プロト | `claude -p` をサブスクリプションのサインインで呼ぶ方式(U-06-2) |
| XAML の結び付けの抽出、YAML / SQLite / Excel 読み取りのプロト | 実物の Excel Q&A 表・顧客のソース(クラウドに載せない) |
| Git 履歴からの影響範囲・正解候補の洗い出し | 画面の見た目の最終確認 |
| 関係図(Cytoscape.js + ELK)のビルドとヘッドレス確認(Node と npm が使えるとき) | |

## 検証対象 FocusCoach の扱い

FocusCoach の開発側は別の非公開リポジトリ。**クラウドセッションが SprintEye と同時に読めるかは未確認。** 読めない場合は、解析対象の部分(`src/FocusCoach.Core` など)のスナップショットを `samples/focuscoach-snapshot/` に取り込み(自作コード)、`git log` が必要な検証はローカルで行う。プロトは解析対象のパスを引数で受け取る作りにしてある。

## ブランチ運用・同期

`CLAUDE.md` と `scripts/session-sync.sh` に従う(FocusCoach と同じ。rebase・force push・reset はしない)。コミットの件名に `[cloud]` / `[local]` を付ける。実機でしか確認できないことは `docs/plan.md` に「要ローカル確認」として追記する。
