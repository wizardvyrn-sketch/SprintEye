# stack-spike（使い捨て）

技術スタックの検討（[docs/review/tech-stack-study-2026-11-05.md](../../docs/review/tech-stack-study-2026-11-05.md)）のための検証。MVP のコードではない。

```
dotnet run -c Release -- yaml  ../../samples/ledger-focuscoach    # YAML の読み書き・往復・スキーマ検査
dotnet run -c Release -- excel <出力フォルダ>                      # xlsx / csv の読み取り比較（架空の表を作って読む）
dotnet run -c Release -- sqlite                                    # WAL・件数・FTS5 と日本語検索
dotnet run -c Release -- dump  <xlsx>                              # ブックの中身（シート・結合・セルの型）を ExcelDataReader で読んで表示
```

- `yaml`: 終了コード 0 = サンプルがすべて検査と往復を通る。壊した台帳を渡すと違反を 1 行ずつ出す
- **JsonSchema.Net 9.6.0 を検査に使っている。この版は OSMF 規約（収益活動で使い年間売上が US$10,000 以上なら費用）。検証のためだけに使い、配布物には入れない**（検討書 §2.2）。仕事で動かすかは利用者が判断する
- 出力 JSON などは一時フォルダ（`%TEMP%\stack-spike-out`）に出る
