# src/

製品のコード（.NET 10、C#）。層の考え方は [spec 02 §2.1](../docs/spec/02-components-environment.md)、技術スタックは [spec 07](../docs/spec/07-tech-stack.md)。版は `Directory.Build.props` の `DisplayVersion`（[docs/Version.md](../docs/Version.md) とそろえる）。

| プロジェクト | 内容 |
|---|---|
| `TraceLoop.Core` | 台帳（YAML の読み書き・検査・ID の払い出し・トランザクション〔journal・鍵・照合〕）、索引（SQLite、作り直せる）、洗い出し（`Impact/`）、取り込み（`Import/`）、動作確認の照合（`Verify/`）、ログ（JSONL、件数・ID だけ）。OS に依らない |
| `TraceLoop.Analyzer.CSharp` | Roslyn による C# の逆解析（入口・呼び出し・データの読み書き・分岐、確実／推定。XAML の名前も入口にする） |
| `TraceLoop.Cli` | `trace` コマンド。使い方は [spec 05](../docs/spec/05-ui-cli.md) の CLI の表、または `trace --help` |
| `TraceLoop.Bridge` | 画面と C# の間の JSON の契約（`AppContract.cs`・`AppHandlers.cs`）。画面の型は `gen-ts` で `TraceLoop.App/ui/src/contract.generated.ts` に作る（CI が差分を見る） |
| `TraceLoop.App` | 画面の窓（WPF + WebView2 + React）。Windows だけ。[TraceLoop.App/README.md](TraceLoop.App/README.md) |
| `TraceLoop.Tests` | xUnit のテスト（Core・CLI・契約・シナリオ `tests/scenarios/*.scn`・乱数の歩き）。窓なしで Linux でも流れる |

```
dotnet test src/TraceLoop.Tests                                                   # 全部（窓は要らない）
TRACELOOP_WALK=24 dotnet test src/TraceLoop.Tests --filter OpsRandomWalk          # 台帳の操作を乱数の順で長めに
TRACELOOP_BENCH=1 dotnet test src/TraceLoop.Tests --filter Benchmark              # 規模の測定
dotnet run -c Release --project src/TraceLoop.Cli -- gen-ts --out src/TraceLoop.App/ui/src/contract.generated.ts   # 契約を変えたら
```

- テストは固定の時計（`TestClock`、2026-11-08。ID は `2611`）で動く。本物の時計（`DateTime.Now`）を読まない（[CLAUDE.md](../CLAUDE.md) の Bug-prevention rules）
- 台帳を変える操作を足したら、`OpsRandomWalkTests` の `Step` にも足す
