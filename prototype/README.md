# prototype/

使い捨ての検証プロト置き場。MVP のコードではない（CLAUDE.md「Working approach」）。結果は `docs/review/` に書き、確定したことは `docs/spec/` に移す。

| フォルダ | 目的 | 結果 |
|---|---|---|
| [roslyn-entry-spike/](roslyn-entry-spike/) | Roslyn（ソースだけ解析）で C# の入口・呼び出し関係を取る。Linux（クラウド）でも動く方式か | [docs/review/roslyn-entry-spike-2026-11-04.md](../docs/review/roslyn-entry-spike-2026-11-04.md) |

予定: `ui-graph/`（Cytoscape.js + ELK の関係図の試作。Node が必要）、`ledger-yaml/`（YAML の正本 + SQLite の再構築、スキーマ検査）、`excel-qa/`（架空の Q&A 表の取り込み）。
