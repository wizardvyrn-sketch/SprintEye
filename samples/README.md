# samples/

**架空の**入力例と台帳の例を置く場所（FocusCoach を題材にする）。実データは置かない。

| 場所 | 内容 | 状態 |
|---|---|---|
| [ledger-focuscoach/](ledger-focuscoach/) | 台帳の例（YAML）。再開カードに中断理由を出す架空の変更要求 `C2611_001`、機能 2・検査事項 2・協議事項 2（案の比較・決定・派生した質問・協議待ちのアイテムを含む）。項目定義は spec 03 §3.6 | あり（0.2A）。**架空**。記号名・ハッシュ・経緯は実在とは限らない |
| [qa/](qa/) | **架空の Q&A 管理表**（`FC_QA_sample.xlsx` の 3 シートと Shift_JIS の CSV）。FocusCoach の機能を題材にした架空の質問 53 件（現行 10 + 過去ログ 43）。案の書き方 3 通り（枝番の行・同じ行の列・別シート）と、実物にありがちな癖（結合セル・混在した型・数式・表記ゆれ・存在しない ID）入り。`ledger-focuscoach/discussions/` の Q2611_001（行 4）・002（行 7）と対応。期待する取り込み結果つき | あり（0.10A）。**架空** |
| [qa/fc-qa.profile.yml](qa/fc-qa.profile.yml) | Q&A 表の取り込み設定（列の対応）の例。`trace qa import samples/qa/FC_QA_sample.xlsx --profile samples/qa/fc-qa.profile.yml` | あり（0.50A）。**架空** |
| [csharp-mini/](csharp-mini/) | 解析部品の golden テスト用の小さな C# サンプル（メモ帳、`v1`・`v2` の 2 版、3 プロジェクト）。洗い出しのシナリオと、画面の `demo` の解析の題材 | あり。**架空** |
| [import/example-import.yml](import/example-import.yml) | 取り込みファイル（`traceloop-import/1`）の例。別の Claude が `csharp-mini/v1` を題材に作る想定の下書き。`trace import <file> --check` で検査できる | あり（0.62A）。**架空** |

画面の `TraceLoop.exe demo` は、`ledger-focuscoach` の複製に `csharp-mini/v1` の解析と `qa/` の取り込みを足した一時の台帳を開く（ここのファイルは書き換えない。帯の件数は「機能 4・変更要求 1・未決 8」。`statescope/GUIDE.md` の見本の値の表）。

検査: `pip install pyyaml jsonschema` のうえ `python prototype/ledger-schema-check/validate_ledger.py samples/ledger-focuscoach`。
