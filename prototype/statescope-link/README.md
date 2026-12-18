# statescope-link（試作・使い捨て）

TraceLoop と StateScope の連携の検討（[docs/review/statescope-integration-2026-12-12.md](../../docs/review/statescope-integration-2026-12-12.md)）のための試作。StateScope 自身の開発履歴を TraceLoop の台帳に取り込み、版ごとに「動作確認は足りていたか」を機械で点検する。

| ファイル | 役割 |
|---|---|
| `history.py` | StateScope の git 履歴と `docs/plan.md` から、版ごとの変えたもの（ファイル・関数・定義のキー・画面の名前）と関門の記録を `history.json` に |
| `make_import.py` | `history.json` → `traceloop-import/1`（機能 17・変更要求・アイテム）。機能の割り当て表 `FEATURES` もここ |
| `vertical.py` | 縦の 1 本（2026-12-13）: StateScope の定義の索引（`export --index`）× サンプルのソースの台帳 → 部品・辺（HTTP の経路・SignalR のメッセージ名でプロセスをまたぐ）・名前の結び付き・確認点・シナリオの見る点 → 変更ごとの過不足と流すシナリオ。`--bugs` で仕込みのバグを変更に見立て `eval.ps1` の `$Expect` と比べる、`--runs` で実行の記録（`verdicts.json`・`coverage.json`）を読む |
| `assess.py` | 版ごとの点検（層 L・書き方 K・画面 N・関数 U・残り R）→ `assessment.md` / `.json`、不足を未着手のアイテムにする `import-gaps.yaml`、`test-features.json` |

手順は検討の文書の付録。出力は `prototype-results/`（再生成できる。コミットしない）。StateScope のリポジトリは読むだけ（`dotnet restore` で `obj/` ができる以外は何も書かない）。

製品にはしない。点検の規則（`REQUIRED` の表・判定の閾値）は仮置き。
