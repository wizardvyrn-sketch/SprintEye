# csharp-mini（架空のサンプル）

解析部品の golden テスト用の、**架空**の小さな C# サンプル（メモ帳。実在の顧客・製品とは無関係）。spec 08 §8.2.2。

- `v1/`・`v2/`: 同じアプリの 2 つの版。3 つのプロジェクト（`MiniApp.Core`・`MiniApp.Report`・`MiniApp.Cli`、NuGet なし）。**`MiniApp.Cli` は `MiniApp.Report` だけを参照し、Core は Report 経由の推移的な参照**（R-19。プロジェクト参照の推移を外すと golden が不一致になる）
- v1 → v2 の変更（意図して作った）:
  - シグネチャ変更: `MemoService.Add(string, string)` → `Add(string, string, string[])`（記号 ID が変わる。anchor の追跡 S1 の例）
  - 本体の変更: `Search`（大文字小文字を無視）、`Program.Main`（呼び出しの変更）、`Add(string)`（呼び先の変更）
  - 削除: `Archive`
  - 改名: `Normalize` → `Clean`
  - 追加: `Tags`
- 含む要素: インターフェース経由の呼び出し（推定の辺）、イベントの購読（`Changed += OnChanged`）、オーバーロード、レコード、`static Main`（入口）
- `golden/`: 解析部品の返す形（`analysis/1`）の期待値と、v1 → v2 の「正解」（変更・削除・追加の関数）
- `check.py`: 試作の解析（`prototype/input-spike --emit`）で v1・v2 を解析して golden と比べる。`--jsonschema` でスキーマも検査、`--update` で golden を更新

```
python check.py --jsonschema       # 0=合格
```

限界: WPF・XAML・ソースジェネレーター・NuGet は含まない。試作の解析は関数だけを出す（型の記号・イベント購読の入口は製品で足す）。
