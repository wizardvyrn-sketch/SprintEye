# ledger-schema-check（使い捨て）

台帳の YAML が [docs/spec/schema/ledger.schema.json](../../docs/spec/schema/ledger.schema.json) に合うかを検査する。spec 03 §3.6 の項目定義を実物（サンプル台帳）で確かめるためのもので、MVP のコードではない。

```
pip install pyyaml jsonschema
python validate_ledger.py ../../samples/ledger-focuscoach
```

- 終了コード 0 = すべて適合、1 = 違反あり（`ERROR ファイル: 場所: 内容`）
- YAML は spec 03 §3.6.2 の「YAML 1.2 コア相当」（`no`/`yes`/日付は文字列、真偽値は `true`/`false` だけ）に寄せて読む。PyYAML は 1.1 のため、リゾルバを差し替えている
- 確認済み（2026-11-05）: サンプル 10 ファイルが通る。壊した例（条件付き必須の欠落、未知のキー、`no` を数値で書いた、ハッシュの書式違い、統合済みで `merged_into` なし、対象外で理由なし）は全部落ちる
- スキーマで書けない検査（参照 ID の存在、`seq.yml` との整合など）は spec 03 §3.6.12。実装時に Core に作る
