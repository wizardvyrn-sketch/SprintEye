# input-spike（使い捨て）

R-02「解析の入力の再現」（spec 02 U-02-3）の試作。結果は [docs/review/input-reproduction-2026-11-07.md](../../docs/review/input-reproduction-2026-11-07.md)。MVP のコードではない。

csproj（と `Directory.Build.props`）から、Roslyn の `Compilation` に要る入力を再現する（MSBuild は呼ばない）:

- 設定: TargetFramework・LangVersion・Nullable・ImplicitUsings（SDK ごとの差）・`Using`・`InternalsVisibleTo`・シンボル
- 参照: 参照パック（SDK 同梱）／共有ランタイム／NuGet（`project.assets.json`、無ければ `~/.nuget` + nuspec）／ProjectReference（`CompilationReference`）。同名は版が高いほう
- 生成コード: `obj` の本物（`*.g.cs`）／XAML から合成（`x:Name`・ハンドラ・`Main`）／参照パックのソースジェネレーター

```
dotnet run -c Release -- <リポジトリのフォルダ> [--exclude publish,prototype] [--detail]
DIAG=<設定名の先頭> dotnet run ...   # その設定のエラーのメッセージ
```

- 入力の再現の度合いを変えた 7 設定を比べ、エラー・呼び出しの解決率・関数と辺の数・入口を表で出す。基準は「`project.assets.json` + `obj` の本物の生成コード」（作業ツリーでのみ有効）
- FocusCoach は読み取りのみ。クリーンな取り出しは `git archive HEAD | tar -x -C <別の場所>`
- `InputBuilder.cs` は `prototype/truth-spike` が `--auto` でリンクして使う
- 限界: 1 題材（FocusCoach）、単一 TFM、中央管理のパッケージ・`Compile` の Include/Remove・Web SDK・旧形式の csproj は未対応

R-03: `--emit <file>` で、解析部品が返す形（[analysis.schema.json](../../docs/spec/schema/analysis.schema.json)、spec 02 §2.5）の JSON を FocusCoach から作る（記号・入口・呼び出し・データ・入力の診断）。**関数名が入るので出力はリポジトリに入れない**。スキーマの検査は `pip install jsonschema` のうえ `Draft202012Validator` で。
- `--emit` の出力の `symbols[]` には、追跡（R-05）のための `tokens`（トークン数）と `fp`（本体の指紋 `tokenbag/1`）も入る
