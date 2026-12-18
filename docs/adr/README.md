# ADR（技術判断の記録）

重要な技術判断を 1 件 1 ファイル（`NNNN-短い題.md`）で残す。書式は 別の自作ツール の ADR に合わせる: Status / Date / Context / Decision / Consequences。

仕様書（`docs/spec/`）に書いた決定のうち、**理由と見送った案を残す価値が高いもの**を ADR にする。

作成候補:

| 候補 | 元 |
|---|---|
| 台帳は YAML（正本）+ SQLite（控え） | D-10 |
| 外部への登録・送信は既定で全部 OFF | D-05 |
| 画面は WPF + WebView2 + React | D-08 |
| ソースに ID を書き込まず外付けの anchor で追う | D-01 |
| AI は設定で ON のときのみ、変更案を人が承認して反映 | D-09 |

作成済み:

| ADR | 内容 |
|---|---|
| [0001](0001-system-map-as-main-screen.md) | メイン画面は「システムマップ」にする（2026-11-06） |
