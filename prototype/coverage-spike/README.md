# coverage-spike（使い捨て）

「変化点 → 通るコードルート → シナリオの選択 → 実測の C0」の試作（検討: [docs/review/coverage-scenarios-study-2026-12-19.md](../../docs/review/coverage-scenarios-study-2026-12-19.md)）。製品のコードではない。題材は SprintEye 自身の履歴（42 コミット）と、`tests/scenarios/*.scn`（23 本）を「シナリオ」に見立てたもの。

## 仕組み

| 部品 | 内容 |
|---|---|
| `dump/` | C# 解析部品で、ソースのフォルダの analysis/1 の JSON（関数の行範囲・呼び出し）を書く |
| `covspike.py` | シナリオごとの Cobertura と履歴（`git blame` で、コミットの行が HEAD の今どの行か）から、コミットごとに U（変化点の実行できる行）・全シナリオでの C0・静的な到達で選んだ集合での C0・貪欲な最小被覆を出す |
| `pyspike.py` | `covspike.py` の Python 版（C# の解析 `dump/` は要らない）。`ast` だけで関数の行範囲・呼び出しを作り、StateScope の定義（`model/` と `scenarios/`）から「シナリオ → 通る画面 → 入口」を作る。`python -X utf8 pyspike.py --repo <git> --src <ソース> --cov <Cobertura のフォルダ> --defs <定義のフォルダ>`。出力は数だけ（`--json` は関数名を含むので追跡の外へ）。二段目の結果は検討文書の §10 |

## 再現（Linux で動く。窓は要らない）

```
# 1. 計測用の作業ツリー（製品のファイルは変えない）: coverlet.collector を足す
git worktree add --detach <wt> HEAD
#    <wt>/src/Directory.Packages.props に <PackageVersion Include="coverlet.collector" Version="6.0.4" />、
#    <wt>/src/TraceLoop.Tests/TraceLoop.Tests.csproj に <PackageReference Include="coverlet.collector" /> を足す
dotnet build <wt>/src/TraceLoop.Tests
# 2. シナリオごとに 1 本ずつ流して Cobertura を集める
for f in <wt>/tests/scenarios/*.scn; do n=$(basename $f)
  dotnet test <wt>/src/TraceLoop.Tests --no-build --filter "FullyQualifiedName~Scenario_passes&DisplayName~$n" \
    --collect:"XPlat Code Coverage" --results-directory <cov>/$n
  cp <cov>/$n/*/coverage.cobertura.xml <cov>/$n.cobertura.xml; done
# 3. 解析と測定
dotnet run --project prototype/coverage-spike/dump -- src <analysis.json> "TraceLoop.Tests/**" "TraceLoop.App/**"
python -X utf8 prototype/coverage-spike/covspike.py --repo . --analysis <analysis.json> --cov <cov> --scn tests/scenarios --since 120
```

## 限界（試作として）

- 計測は HEAD の版だけ（過去の版を作り直して流してはいない）。過去のコミットの行は `git blame` で HEAD の行に結ぶ。HEAD で消えた行は数えない。
- 「シナリオ」は画面を操作しない CLI の台帳シナリオ。画面の StateScope のシナリオの計測は Windows が要る（二段目）。
- 別のプロセスを起こすシナリオ（クラッシュ・排他）の子プロセスの分は数えていない。
- 静的な到達は、コマンドの入口（`TraceApp.cs` の `SetAction` の呼び先）からの呼び出しの辿りだけ。仮想呼び出し・リフレクション・ラムダの先は呼び出し関係の精度に従う。
