# scripts/

## 配布・手元での CI

- `publish.ps1` — 業務試行用の配布物（自己完結の win-x64 の zip）を `dist/` に作る（`-SkipUi` で画面のビルドを省略、`-Manual` で画像つきの手順書も作って同梱）。`package/` の `setup.cmd`・`setup.ps1` は配布物に入る（`dist/` は .gitignore なので `package/` に置く）。手順書は `docs/trial/TRIAL-GUIDE.md`
- `build-manual.py` — 画面の画像つきの操作手順書（HTML 1 枚）を作る。先に `TraceLoop.exe shots --out dist/shots` で画像を作る（`publish.ps1 -Manual` が両方行う）。画面の文言を変えたら、ここの手順の文も見直す
- `ci-local.ps1` — `.github/workflows/ci.yml` と同じ手順を手元の Windows で流す（`-Only portable|windows|statescope`）。PowerShell 5.1 で読めるよう ASCII だけで書く
- `statescope-check.ps1` — `statescope/` の定義を Release の窓に対して流す（画面と窓のビルド → エージェントの起動 → 実行 → 停止）。`-StateScope <host\ と agent\ のあるフォルダ、または配布物のフォルダ>`（既定は `STATESCOPE_HOME`）・`-Scenario <ID>`・`-SkipBuild`。書き方は [statescope/GUIDE.md](../statescope/GUIDE.md)

## 測定（回帰の物差し）

- `impact-regression.py` — 洗い出しの回帰検査（正解の機能拡張 4 件で、製品の解析部品と `trace impact` の網羅率を測る。MVP 順 2e）
- `impact-cases.py` — 任意の題材・任意のコミットで洗い出しを測る（上の汎用版。実データの使い心地の確認用。結果はコミットしない）
- `verify-regression.py` — `trace verify check` が StateScope のサンプルの仕込みのバグを取りこぼさないか（FN-14、0.66A）。環境変数 `TRACELOOP_TRACE` に作ってある trace の実行ファイルを渡すと `dotnet run` を使わない（速い。ほかの物差しと並行に流せる。`verify-selftest-regression.py` も同じ）
- `verify-selftest-regression.py` — StateScope 自身のソースの変更で、流す自己試験のシナリオに正解が入るか（0.68A）
- `verify-self-regression.py` — SprintEye 自身の履歴で、`trace verify plan --diff` が流すシナリオを測る（拡張サイクルの段 B、0.79A。0.82A で 0.80A・0.81A を足して 6 コミット）

## 台帳・セッション

- `build-self-ledger.py` — SprintEye 自身の開発の残件を台帳にする（製品の CLI だけで作る）
- `cascade-probe.py` / `cascade-probe-refs.py` — 使い捨ての見積もり（協議どうし・協議と機能のつながりを機械的な手がかりで数える。台帳は読むだけ）
- `session-context-cost.py` — Claude Code のセッションの記録から、コンテキストの大きさ・キャッシュ・費用の内訳と、区切り（`/clear`・`/compact`）の試算を出す（数だけ。[review/token-efficiency-study-2026-11-22.md](../docs/review/token-efficiency-study-2026-11-22.md)）
- `session-failures.py` — セッションの記録から、コンパイルエラー・テストの失敗・編集の失敗を数える（バグ分析用。結果はコミットしない）
- `session-sync.sh` — セッション開始時の同期の確認（`.claude/settings.json` の SessionStart フックから）
- `cloud-setup.sh` — クラウドのセッション（Linux）の準備。手元の Windows では何もしない（クラウドは休止中。`docs/cloud-session.md`）

## 予定

- 公開前チェック（個人情報・社内情報の混入確認）— `git-publish-check-n-execute` の手順に従う
