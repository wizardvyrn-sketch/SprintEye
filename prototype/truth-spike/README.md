# truth-spike（使い捨て）

「正解の機能拡張」の確認と、洗い出しの網羅率の測定（[docs/review/ground-truth-selection-2026-11-06.md](../../docs/review/ground-truth-selection-2026-11-06.md)）。MVP のコードではない。

- コミットの前後のソース（`git archive` で取り出したもの）を Roslyn で解析し、**前の版にあった関数のうち、空白・コメントを除いたトークンのハッシュが変わったもの**を「正解」にする（台帳の anchor と同じ考え方、spec 03 §3.6.3）
- 起点（キーワード。関数名に合うもの）から呼び出し関係をたどった「候補」が正解をどれだけ含むかを、方向（両方向／呼出先のみ）・共有関数の除外・距離の組み合わせで測る。起点を本文のキーワードまで広げた場合と、順位づけ（近い順・被呼び出しの少ない順）の上位 N 件も測る
- **信号の足し算**: 全関数を kw（名前・本文）・graph（距離）・near（同じ型・ファイル）・data（共有するフィールド/プロパティ/型）・hub 減点でスコア化して順位づけ、上位 20% の関数網羅・ファイル網羅と取りこぼしを出す（同点は名前と無関係なハッシュで崩す）

```
dotnet run -c Release -- --parent <前のソースのフォルダ> --commit <後のソースのフォルダ> --starts "Resume,Note" [--json out.json]
```

- フォルダは `src/` を含むもの。FocusCoach は読み取りのみ（`git archive` で別の場所に取り出す）
- 出力 JSON には FocusCoach の関数名が入る。**リポジトリには入れない**（`prototype/**/prototype-results/` に置く）
- 限界: ソースだけの解析（csproj の参照・WPF の型・ソースジェネレーターは無し）。メソッドとコンストラクタだけが対象で、プロパティ・フィールド・XAML・文書・テストは正解に含まない。共変更（Git）の信号は未実装。重みは手置きで、4 件に共通（調整していない）
- `--features <file>` で関数ごとの信号を書き出す（**関数名を含む。`prototype-results/` などに置き、コミットしない**）。`python analyze_signals.py <features のフォルダ> <FocusCoach のリポジトリ>` で、配線の規則・Git の共変更・ファイル単位の候補・重みの調整（leave-one-out）を集計する（`<sha>.json` のファイル名で読む。FocusCoach は `git log` を読むだけ）
- `--refs <フォルダ>` で追加の参照（WPF の参照アセンブリ。例 `C:/Program Files/dotnet/packs/Microsoft.WindowsDesktop.App.Ref/10.0.14/ref/net10.0`）、`--xaml` で XAML の `x:Name` とハンドラをデータの信号に足す。**解析の入力の有無で結果が大きく動くので、測定では両方を付ける**
- `--auto` で、参照・暗黙 using・NuGet・生成コードを csproj から自動で再現する（[input-spike](../input-spike/) の `InputBuilder` をリンク。`--refs` は不要。`--xaml` は併用可）。**製品と同じ経路の測定にはこれを使う**（結果は [入力の再現の結果](../../docs/review/input-reproduction-2026-11-07.md) §4）。`AUTO_GEN=none` で XAML の合成を外せる

## コミット番号の別名（`fc01`…）

FocusCoach は非公開なので、追跡ファイルには本当のコミット番号を書かず、`fc01`…`fc20` の別名を使う（`cases*.json`・`regression-baseline.json`・文書）。対応表は `commit-ids.local.json`（`{ "fc01": "<本当の番号>" }`、**git に入れない**）。`commit_ids.py` が、`git` と `trace` に渡す直前にだけ引き当てる（別名でない指定はそのまま通る。対応表が無ければ理由を出して止まる）。別の PC で測るときは対応表を手元から持っていく。

## 回帰検査（R-08、[spec 07 §7.3「洗い出しの回帰検査」](../../docs/spec/07-tech-stack.md)）

```
python run_regression.py --repo <FocusCoach のリポジトリ> [--work <作業フォルダ>] [--reuse] [--update-baseline] [--spike-args "--auto --xaml"]
```

- `cases.json` の 4 件を、取り出し → `--auto --xaml` で解析 → 順位づけ → 網羅率 → `regression-baseline.json`（件数のみ、名前なし）と比較。約 46 秒。終了コード 0=合格 1=失敗 2=準備の失敗
- 失敗の条件: 合格ライン割れ／網羅の低下／**入力の指標（入口・配線・データ・距離・共変更・関数数）が基準から 25% 以上ずれる**／**機能候補の分け方（hybrid）の変更の取り込みが 10 ポイント以上低下・最大の候補が 5 ポイント以上増加・候補の数が 25% 以上ずれる**（R-20。`partition_eval.py` の `hybrid`・`metrics` を使う）。意図した変更なら `--update-baseline`（理由を `Version.md` に書く）
- `--reuse` は作業フォルダの解析結果を使い回す（判定の変更だけ試すとき）。`--spike-args ""` は入力をわざと外す（検査が劣化を拾えることの確認）
- 作業フォルダ（既定 `prototype-results/regression-work`）には関数名入りの記録が入る。コミットしない
- `analyze_signals.py` は単体実行のほか、`run_regression.py` からモジュールとして使う

## 順位の説明（R-11、[spec 04 §4.3](../../docs/spec/04-functions.md) の `--explain` の原型）

```
python explain.py <features のフォルダ> <sha> [--top N] [--fn <部分一致>] [--missed] [--truth]
```

- 信号ごとの寄与（`analyze_signals.contributions`。回帰検査と同じ式で、スコアはその和）と、予算の境界・「境界まであと X」・足りない信号を出す。`--missed` は正解なのに入らなかった関数の理由と欠けていた信号の集計（測定のときだけ）
- **出力に関数名が入る**（端末だけ。コミットしない・ログに書かない）。FocusCoach を `--repo` で渡す（共変更の信号に Git の履歴を読むだけ）

## 人の判定を起点に戻す実験（R-12、[結果](../../docs/review/human-loop-2026-11-07.md)）

```
python human_loop.py <features のフォルダ(edges・dataSet を含む版)> <FocusCoach のリポジトリ>
```

- 人が 1 回に r 件を見て判定する模擬（oracle・noise）。「対象」を起点に足して並べ直す方式を、同じ手間（見る件数）で今の方式と比べる。`--features` の出力に型・データ・型の集合と呼び出しの辺（`edges`）が入るようになった（起点を替えた信号の再計算用）
- 出力は割合のみ（関数名なし）。features・結果には FocusCoach の関数名が入るので `prototype-results/` などに置く

## 別の題材・起点の自動化（R-13、[結果](../../docs/review/generalization-2026-11-07.md)）

```
python run_regression.py --repo <リポジトリ> --cases cases-old-history.json --work <作業> --no-baseline [--texts <依頼文のフォルダ>] [--spike-args "--auto --xaml --comments"]
```

- `cases-*.json` の `auto`: `subject`＝コミットメッセージ、`request`＝`--texts` の `<sha>.txt`（利用者の依頼文。**コミットしない**）から、固定の規則（`--starts auto:<text>`、`--starts-file`）で起点を取る。`AUTO_MAXHITS`・`AUTO_MAXWORDS` は感度の確認用の環境変数
- `cases-old-history.json`（別の自作ツール 旧履歴。bare clone を `--repo` に）・`cases-auto-subject.json`・`cases-request.json`（FocusCoach の依頼文 8 件）。`--no-baseline` は基準・合格ラインの判定をしない。`--comments` は本文のコメントも探す
- 依頼文は、Claude Code のセッション履歴（`~/.claude/projects`）から取り出してコミットに対応づけた（手作業）。作業用のフォルダに置く

## 正解の分類と関数以外の候補（R-14、[結果](../../docs/review/truth-classes-2026-11-07.md)）

```
python class_cov.py <features のフォルダ> <sha:ver,...> [<リポジトリ>]          # 分類（core・removed・ripple・minor・literal）ごとの網羅
python nonfunc_cov.py <features のフォルダ> <sha:ver[:起点のkw+kw],...> <リポジトリ> [--hist]   # 文書・テスト・XAML・C# のデータの型の候補の網羅（件数と割合のみ）
```

- truth-spike の `--features` の `cls`（トークンの差から機械的に分類）と `dtok`（差のトークン。**目視用で名前が入る。コミットしない**）。`run_regression.py` は「要望側（core + removed）」を出し、基準（`regression-baseline.json` の `req_pooled`）と比べる
- 関数以外の候補の規則は単純なテキストの規則（固定。最適化していない）。`--hist` は直近 20 コミットの 30% 以上で変わっている文書・テストを加点

## 機能候補の物差しと検査事項の粒度（R-15、[結果](../../docs/review/feature-candidates-2026-11-07.md)）

```
python partition_eval.py <features のフォルダ>[,<フォルダ>...] <sha,sha,...>
```

- 親の版の関数を、機能候補の分け方（type・file・nearest・hub3・merge・label・hybrid）で分け、**そのコミットで変わった関数がどれだけ少数の小さな候補に収まるか**（取り込み@10%・@20%）で比べる。人の正解は要らない。`--features` に `entry`（入口）・`br`（分岐の数）・`ifs`・`toks` が入る
- 出力は割合のみ（関数名なし）

## 起点の提案（R-18、[結果](../../docs/review/start-proposal-2026-11-07.md)）

```
python start_propose.py --feat <features> --repo <リポジトリ> --cases cases-request.json --texts <依頼文のフォルダ> [--show]
python eval_picks.py --feat <features> --repo <リポジトリ> --cases cases-request.json --picks <picks.json> [--texts <依頼文のフォルダ>] [--exclude <sha,...>]
```

- features は `run_regression.py --no-baseline` で作る（`short`・`ident`・`cmt` を含む版）。起点の集合だけを入れ替えて、`human_loop.Case.feats` と同じ信号・手置きの重みで網羅を測る（現行の規則の再現: 依頼 8 件 44.0%・手選び 4 件 62.9%）
- `start_propose.py`: 現行・V1（語の分割・語幹・IDF）・V2（＋同義語）・V3（＋日本語の 2 文字組とコメント・文字列）・V3'・oracle の選別・ランダム対照。`GLOSSARY` は一般的な用語で、題材ごとに調整しない（実験の前に固定）
- `eval_picks.py`: `{"picks": {"<sha>": ["Type.Method", ...]}}`（前から重要な順）の K=3・5・8 の網羅。AI の代役・人の選びの評価に使う。picks・依頼文・features には関数名や利用者の文章が入るのでコミットしない
- 出力は割合のみ（`--show` は端末への提案の一覧で、関数名が出る）

