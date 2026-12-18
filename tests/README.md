# tests/

台帳操作のシナリオ（`scenarios/*.scn`、テキスト）。`dotnet test src/TraceLoop.Tests` の `ScenarioTests` が全部を流し、各ステップの期待と、全シナリオ共通の自動検査（台帳の検査の違反・ログに中身が漏れていないか）を確かめる。単体テスト（C#）は `src/TraceLoop.Tests/`。

- 書式は [spec 08 §8.2](../docs/spec/08-debug-logging.md)（`fixture` / `source` / `as` / コマンド / `!コマンド … code=E_X` / `expect out ~= …` / `expect yaml.<ID>.<道筋> == …` / ログの件数）
- `scenarios/fixtures/` は検査の失敗を作るための壊れた台帳など（架空）。見本の台帳・C# のサンプルは `samples/` を使う
- 1 本だけ流す: `dotnet test src/TraceLoop.Tests --filter "FullyQualifiedName~ScenarioTests"`（失敗した行と期待が出る）
- 実データ（顧客のソース・実物の Q&A）は置かない
