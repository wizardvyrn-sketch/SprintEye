# 入力の再現の第 2 題材: 別の C# の題材（R-19）

2026-11-07 / 0.39A。試作は [prototype/input-spike](../../prototype/input-spike/)（`InputBuilder.cs`・`Emit.cs`・`Program.cs`）。回帰の守りは [samples/csharp-mini](../../samples/csharp-mini/)。

## 1. 問い

[R-02](input-reproduction-2026-11-07.md) の「csproj → Roslyn の入力の再現」は **FocusCoach 1 題材**だけで確かめた（クリーンな取り出しで本物のビルドと同じ関数・辺、エラー 0）。構成の違う題材（別の C# の題材: Windows サービス（Worker SDK）・WPF・CLI・xUnit のテスト・NuGet のワイルドカード版・**3 段のプロジェクト参照**）で、FocusCoach に合わせて作った規則が通用するか。穴は何か。

題材: `C:\Users\<user>\別の C# の題材`（C# 64 ファイル・XAML 3・5 プロジェクト: Core(net8.0)・Service(Worker, net8.0-windows)・App(WPF)・Cli・Core.Tests(xUnit)）。**git のコミットは 0 件**なので、洗い出しの網羅（正解）は作れない。入力の再現だけを測る。**読み取りのみ**（`obj` を含む作業ツリーを基準に、`obj`・`bin` を除いたコピーでも確認）。

## 2. 結果

### 2.1 修正前（FocusCoach で作った規則のまま）

「+xaml」（製品の経路。NuGet のキャッシュ＋XAML から合成）の結果。**本物のビルドの入力（`project.assets.json`＋`obj` の生成コード）を使う基準でも同じ 82 エラー**で、再現の差ではなく**入力の再現の規則そのものの穴**だった。

| 指標 | 修正前 | 修正後 |
|---|---|---|
| エラー（5 プロジェクトの合計） | **82**（CS0246×28・CS0103×25・CS0234×11・CS0012×9・CS1061×6・CS8130×2）。Service に CS8805 | **0** |
| 呼び出しの解決率 | 96.4%（未解決 64・候補のみ 12） | **100%**（未解決 0。残っていた 14 件はすべて `nameof` で、呼び出しではないので数えないことにした。候補のみ 0） |
| 関数・辺 | 352・633 | 352・**673**（失われていた辺 40 本が戻った） |
| 暗黙の using の再現（`obj` の `GlobalUsings.g.cs` と比較） | Service が不一致（4 つ不足） | **5 プロジェクトすべて一致** |
| 入口 | 13（XAML イベント 10・main 3） | **14**（＋Worker の常駐処理 1） |

### 2.2 見つかった穴と修正

| # | 穴 | 症状 | 修正 |
|---|---|---|---|
| 1 | **プロジェクト参照が推移的でない**（App → Service → Core のとき Core が渡らない） | App・Cli で `CatalogRepository`・`AppPaths` などの Core の型が見つからず 81 エラー、Core への辺が 40 本欠落 | 参照先の参照を再帰的にたどって `CompilationReference` を渡す（SDK 形式の既定の動き）。**FocusCoach は参照が浅く（直接参照）、気づかなかった** |
| 2 | **Worker・Web の SDK は `OutputType` の既定が Exe** | Service（トップレベルステートメント）が DLL 扱いで CS8805 | SDK 名から既定の出力種別を決める（`OutputType` の明示があればそれ） |
| 3 | **Worker SDK の暗黙の using**（`Microsoft.Extensions.Configuration`・`DependencyInjection`・`Hosting`・`Logging`） | 暗黙の using の再現が 4 つ不足（Service はソースに明示の using があり、エラーにはならなかった＝潜在） | Worker SDK なら 4 つを足す（`obj` の `GlobalUsings.g.cs` で確認。Web SDK は未確認のまま未対応） |
| 4 | **Worker の常駐処理（`BackgroundService.ExecuteAsync` の上書き）が入口でない** | 入口 13 件に周期処理がない。洗い出しの「入口」（配線の規則）にも入らない | 入口の規則に「フレームワークの基底の `ExecuteAsync` の上書き」を追加（`周期処理`・確実）。洗い出しの配線の規則にも同じ追加（FocusCoach の基準は不変） |

穴 1 は**製品の入力の再現で最も効く**（参照が 3 段以上のソリューションは普通）。FocusCoach の 1 題材だけでは見つからなかった。

### 2.3 見つけて直さなかったもの

- **xUnit のテスト（[Fact]・[Theory]）が入口でも印でもない**: 解析の出力は、テストを呼び出す側（テスト → 対象の関数）の辺は返すが、**関数が「テスト」であること**を示さない。「既存のテストを候補に出す」（spec 04 §4.2）には、テストの関数の識別が要る。出力の形（`analysis/1`）に `role`（test など）を足すかは**仕様の決定が先**なので、未決事項にした（spec 02 §2.5 の未決）。この題材のテストは 19+ 関数で、ファイル名（`*Tests.cs`）・プロジェクト（テスト SDK の参照）・属性（Fact/Theory）のどれでも識別できる
- **NuGet のワイルドカード版**（`8.0.*`・`17.*`）は、`project.assets.json` があれば解決される。**クリーンな取り出し（assets なし）では `~/.nuget` のキャッシュ＋nuspec で解決**して、Core・Core.Tests は 0 エラー、Service で `Microsoft.Bcl.AsyncInterfaces`（推移的な依存）がキャッシュに無い旨の注意が出た（解析は進む。未取得の PC では一部の型が欠ける）。**NuGet 未取得の PC の扱い**は、R-02 の残りのまま
- `nameof(...)` は常に「未解決」に見える（コンパイル時の演算子で、呼び出しではない）。**入力の品質の集計から除いた**（分母・分子とも。別の C# の題材 の未解決 14 → 0、FocusCoach の 7 → 4）

## 3. 回帰の守り

- **架空のサンプル `samples/csharp-mini` に中間のプロジェクトを足した**（`MiniApp.Cli` → `MiniApp.Report` → `MiniApp.Core`。Cli は Core を直接参照せず、Report 経由で使う）。golden を更新（入力の品質は「良好」のまま）。**推移的な参照の修正を外すと golden が不一致になる**ことを確認した（修正を stash して `check.py` → 不一致、戻して合格）
- FocusCoach の洗い出しの回帰検査は**基準どおり**（関数 64.0%・ファイル 86.4%・要望側 62.8%、1 件ごとの差 0）。FocusCoach の入力の再現も R-02 の値のまま（関数 595・辺 1223・エラー 0、呼び出しの解決 99.9%。未解決は `nameof` を除いて 7 → 4）
- 修正 2〜4（Worker SDK）は、NuGet が要るため架空のサンプルでは守れていない（Linux の CI には NuGet のキャッシュがない）。**手元の 別の C# の題材 での確認のみ**（実機の確認）

## 4. 洗い出しへの影響

別の C# の題材 は履歴がなく網羅を測れない。ただし、**辺が 40 本戻り、入口が 1 つ増えた**ので、これまで App・Cli から Core へつながらなかった呼び出し関係で候補が出る。FocusCoach の基準の値が変わらないのは、FocusCoach に推移参照・Worker がないため（回帰検査は**この穴を検出できない**。穴の検出は golden と第 2 題材の入力の指標で守る）。

## 5. 限界

- **題材は 2 つ（FocusCoach・別の C# の題材）**。**測れたのは入力の再現（エラー・解決率・辺・入口・暗黙の using）だけで、洗い出しの網羅は測れていない**（履歴なし）
- Worker SDK の穴（修正 2〜4）の守りは手元のみ。**Web SDK の暗黙の using・出力種別は未確認**（手元に題材がない）。中央管理のパッケージ・`Compile` の Include/Remove・複数 TFM・旧形式の csproj は引き続き未対応（R-02 の残り）
- ソリューションファイル（.sln）・`Directory.Packages.props` は読んでいない。`ProjectReference` の `PrivateAssets`・`ReferenceOutputAssembly=false` も読んでいない（推移の遮断・参照しない指定は未対応）
- `ExecuteAsync` の規則は名前の一致（基底がソース外のとき）。`IHostedService.StartAsync` を直接実装する形・Windows サービスの `ServiceBase.OnStart` は `On*` の規則で拾われる（確認はしていない）
- 修正前の数値の再現: 同じ入力の再現の表を 2 回（作業ツリーと `obj` なしのコピー）取り、同じ値（82 エラー）だった
