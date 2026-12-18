# Windows での確認の手順（画面の目視・自己検査・StateScope・手元でのコマンド）

Linux（クラウドのセッション）で確かめられるのは、C# のテスト・画面の純粋なロジックのテスト・型検査・契約の生成物の差分までです。**WPF の窓・WebView2・実際の見た目は Windows でしか確かめられません。** この文書は、Windows の PC（手元の PC や VM）で「何を・どの順で・どう見るか」をまとめたものです。クラウド側が「未確認」と書いた項目は、ここで確かめて結果を返します。

結果の返し方は §9 の書式で、`docs/plan.md` の「現在のステップ」の「未確認」を消すか、残る問題を書き足します。

## 0. 先に知っておくこと

| 確かめられる場所 | 内容 |
|---|---|
| Linux（クラウド）で済んでいる | `dotnet test src/TraceLoop.Tests`（C# のテスト・シナリオ）、`npm test` / `npm run build`（画面のロジックと型）、契約 `contract.generated.ts` の差分なし |
| **Windows だけ** | 窓の自己検査（`selftest`）、画面の目視（`shots` の PNG・`demo`）、StateScope による外からの操作、配布物（`publish.ps1`）、PowerShell 5.1 での文字コード・実行ポリシー |

- Windows の VM を使うときは、**デスクトップに対話できる**（RDP などでログオンしている）ことと、**WebView2 Runtime**（Windows 11 は標準）が要ります。ログオンしていない自動実行では `selftest` が終了コード 3 になります。
- 台帳・ソースは**架空の見本**（`samples/`）で確かめます。実業務の台帳・ソースを VM に置かないでください（CLAUDE.md の方針）。

## 1. 用意するもの

- .NET 10 SDK、Node 24（`node -v` `dotnet --version`）、git、Python 3（`jsonschema` 入り。台帳のスキーマ検査と `ci-local.ps1` で使う）
- StateScope を使う場合: StateScope 1.49A 以上のホストとエージェント（`statescope/README.md`）

PowerShell で、リポジトリのルートから始めます（以下の `npm` は **`npm.cmd`** と書きます。Windows PowerShell の実行ポリシーが `npm.ps1` を止めることがあり、その状態で `dotnet build` に進むと**古い画面の窓**ができて自己検査だけが通る事故が起きた: 0.73B）。

```powershell
git fetch origin
git switch claude/dazzling-archimedes-6asx88      # 確認する版（またはマージ後の main）
git pull
```

## 2. ビルド（画面 → 窓の順。順序が大事）

```powershell
cd src\TraceLoop.App\ui
npm.cmd ci
npm.cmd run build            # ← 成功（「built in …」）を目で確かめてから次へ。失敗したら dotnet build に進まない
cd ..\..\..
dotnet build -c Release src\TraceLoop.App
```

実行ファイル: `src\TraceLoop.App\bin\Release\net10.0-windows\TraceLoop.exe`。以下 `$exe` とします。

```powershell
$exe = "src\TraceLoop.App\bin\Release\net10.0-windows\TraceLoop.exe"
```

## 3. 一括の検査（Linux と同じ手順を Windows で）

```powershell
powershell -NoProfile -File scripts\ci-local.ps1 -Python <python.exe のパス> -Only portable
powershell -NoProfile -File scripts\ci-local.ps1 -Python <python.exe のパス> -Only windows
```

- `portable` = C# テスト・契約・画面のテスト・型検査・ビルド・解析の見本（Linux のジョブと同じ）。`windows` = 窓のビルドと自己検査など。
- 各段は `PASS` / `FAIL` / `SKIP` と所要秒を出します。`FAIL` のときは最後の 15 行が出て、全文は `%TEMP%\traceloop-ci-local\*.log` にあります。
- `SKIP`（終了コード 3 か 4）= 対話できるデスクトップが無い・WebView2 Runtime が無い。**SKIP は確認できていないということ**で、成功ではありません。

## 4. 窓の自己検査（`selftest`）

```powershell
& $exe selftest --repo (Get-Location).Path --timeout-ms 90000
echo $LASTEXITCODE
```

見本の台帳で窓を画面の外に開き、主な操作を本物の経路（画面 → 契約 → C#）で順に確かめます。

| 終了コード | 意味 |
|---|---|
| 0 | 全手順が成功 |
| 1 | 失敗した手順がある（出力の最後に手順名と理由） |
| 2 | 時間切れ（`--timeout-ms` を増やして再実行。WebView2 の初回起動は遅いことがある） |
| 3 | 対話できるデスクトップが無い（VM にログオンしてから） |
| 4 | WebView2 Runtime が無い |

**見るところ**: 手順ごとの「成功」の列。画面が変わった版では、手順の詳細の文言が**新しい画面のもの**になっていること（古い `ui\dist` のままだと、詳細に新しい語が出ない。0.73B の事故）。0.73A は詳細に「未完了の一覧 n」が出る。0.80A からは手順「変更要求の「振り分け」…」があり、0.81A からその詳細が「… ・附番 C…・未決に戻す・起点 … → 実行 3: …」になる（取り消しと起点の追加まで通った印）。

## 5. 画面の目視（`shots` の PNG を読む）

テストは「assert していないこと」を見ません。画面を変えた版は、必ず PNG を見ます。

```powershell
$out = Join-Path $env:TEMP "traceloop-shots"
& $exe shots --out $out
explorer $out
```

`shots` は窓を画面の外に開き、WebView2 の画面を PNG に保存します（デスクトップの操作は要らず、フォーカスも奪いません）。

**`shots` が撮るのは「はじめる」の流れと、取り込み後の概要・地図・未決一覧の 14 枚だけです**（手順書 `build-manual.py` の画像）。変更要求の画面（開発アイテム・振り分け・完了・中止）・機能候補の確定は写りません。下の表で画面が「変更要求」「機能候補の確定」の行は、**§6 の `demo` を開いて目で見ます**（`demo` は見本の台帳なので、操作して壊しても構いません）。

**見るところ（版ごとの「未確認」の項目）**:

| 版 | 画面 | 確かめること |
|---|---|---|
| 0.74A（範囲の理由） | システムマップ → 機能を選ぶ → 右パネル | 実装リングが「抜け」の機能に「範囲の指定に当たる C# の関数がありません」と指定・理由（ディスクに見つからない／当たらない／「除く」指定で全部外れている）が出る。C# 以外だけの機能は「C# 以外のファイルだけの範囲です（解析の対象外）」で、リングが「抜け」でなく「未連携」 |
| 0.75A（整理） | 変更要求の画面、地図の変更要求の欄 | 確認方法「整理」のアイテムがあれば、一覧に「アイテム n/m 済み（うち整理 k）」、アイテムの札に「（整理）」 |
| 0.76A（紐づかない） | システムマップの概要（何も選ばない） | 機能に紐づかないアイテムがあれば「機能に紐づかないアイテム n 件（うち未完了 m 件）」の折りたたみ。開くと未完了が先に並ぶ |
| 0.76A（含まれる候補） | 機能候補の確定 | すでにある機能の範囲に大半が含まれる未確定の候補に「F… に含まれる」の札 |
| 0.77A（アイテムの操作） | 変更要求 → `C2611_001` →「開発アイテム」タブ | 行の左にチェック、上に「未完了を選ぶ」「選びをはずす」「n 件選択中」、操作・状態（または確認方法）・理由の欄と「選んだアイテムに適用」。対象外を選ぶと理由が空の間は押せない。中止・完了の変更要求ではチェックと操作が出ない |
| 0.78A（完了・中止） | 変更要求 → `C2611_001` →「完了・中止」タブ | 「完了の条件を満たしていません（5 件）」と止めているもの 5 行（`demo` はアイテムを 1 件足して開く。見本の台帳の複製を開くと 4 件）。持ち越し・強制・中止のボタンは欄が空の間は押せない。持ち越すと帯の変更要求が 2 になり、タブが「完了しました（日付）」と開き直しの欄に変わる。開き直しは 0.78A からこのタブ（アイテムのタブには無い） |
| 0.80A（振り分け）`demo` | 変更要求 → `C2611_001` →「振り分け」タブ | 帯「実行 2: 候補 3 件のうち決定済み 0 件・未決 3 件」、行ごとの順位・関数・ファイル・理由・決定の札。対象・対象外・要調査の押しボタンと「選んだ候補に適用」（対象外は理由が空の間は押せない）。附番すると行のチェックが押せなくなり札が「対象 C2611_001-05」。「もっと見る」で予算の外の行が薄く出る。狭い窓で押しボタンと欄が折り返して重ならない |
| 0.81A（起点・取り消し）`demo` | 同じタブの上の「起点: memo」 | 見出しを開くと札「キーワード memo · 関数 n 件」と ×、語の欄・機能の選択・依頼文の欄・「提案」。語を足すと札に件数が付き、ボタンが「この起点で洗い出す」に変わる。広すぎる語（合う関数が 25 件を超える語）で黄色の警告。洗い出すと帯が「実行 3: …」になり、見出しが新しい起点になる。要調査にした行を選ぶと「未決に戻す」が押せ、押すと札が「未決」に戻る。英語表示でも欄の案内が欠けない |
| 共通 | すべての画面 | 帯（上の件数）・左の帯・文字の欠け・重なり・はみ出し。日本語と English の両方（左下の切り替え） |

見本の台帳（`demo`）には、範囲の抜けや整理済みのアイテムが**無い**ことがあります。その場合は §7 のコマンドで見本の複製に状態を作ってから、同じ手順で見ます（見本そのもの `samples/ledger-focuscoach` は書き換えない）。

## 6. 手で触る（`demo`）

```powershell
& $exe demo
```

見本の台帳を一時の場所に作って開きます（WebView2 の設定も毎回使い捨て。閉じると消える）。次を触って、おかしな動きを見ます。

1. 左の帯から 5 画面すべてへ移れる（戻るボタンで元の画面に戻る）
2. 地図で機能の泡を選ぶと右パネルに状況が出る。機能候補の確定で候補を選び名前を付けて確定すると、候補の件数と帯の件数が変わる
3. 未決一覧で協議を選び、「追加回答なしで進める」や回答を記録すると、帯の未決の件数が減る
4. 変更要求の画面で、動作確認のタブが出る（StateScope の索引を設定していなければ「設定がありません」の案内が出る）
5. 英語に切り替えても、文字が欠けない（新しい文言が日本語のまま残っていないか）

## 7. コマンドで新しい機能を確かめる（見本の複製で）

見本を複製して試します（見本そのものを書き換えない）。

```powershell
$led = Join-Path $env:TEMP "tl-try"
Remove-Item -Recurse -Force $led -ErrorAction SilentlyContinue
Copy-Item samples\ledger-focuscoach $led -Recurse
$t = "dotnet run -c Release --project src\TraceLoop.Cli --"
# 例: 範囲を直す（0.74A）。--dry-run は書かない
Invoke-Expression "$t features list --ledger $led"
Invoke-Expression "$t features scope F2611_001 --include src/Nothing/ --dry-run --ledger $led"
# 例: 一括と開き直し（0.75A）
Invoke-Expression "$t cr new `"試す`" --ledger $led"
Invoke-Expression "$t item add C2612_001 `"整理その 1`" --ledger $led"        # ID の月は実行した月（12 月なら 2612）
Invoke-Expression "$t item bulk-verify --cr C2612_001 --method 整理 --dry-run --ledger $led"
Invoke-Expression "$t item bulk-verify --cr C2612_001 --method 整理 --ledger $led"
Invoke-Expression "$t cr close C2612_001 --ledger $led"
Invoke-Expression "$t cr reopen C2612_001 --reason 試し --ledger $led"
```

- **ID の月は実際の月で決まります**（`2611` と決め打ちしない。CLAUDE.md の固定時計の注意）。コマンドが「見つかりません」と言ったら、`cr new` の出力の ID を使う。
- 日本語の出力が文字化けする場合は、PowerShell で `chcp 65001` と `$OutputEncoding = [Text.UTF8Encoding]::new()` を先に実行（PowerShell 5.1 の既定は ANSI）。
- 解析の除外に git の無視の指定を使う（0.76A）: git の root で `trace scan --reverse` すると「git の無視の指定で解析から除外: n 件」の行が出る。`.gitignore` に当たるフォルダ（例 自己試験の写しの `.selftest/`）が解析されないことを、ファイル数（`csharp n ファイル`）で確かめる。同じ型の写しは記号の数が変わらない。

## 8. StateScope で外から確かめる（任意）

1 コマンドで流せます（画面と窓を作り直し、エージェントを起動して、終わったら止める）。流している間は PC を触りません。

```powershell
$env:STATESCOPE_HOME = "<StateScope の bin フォルダ（host と agent がある所）>"
powershell -NoProfile -File scripts\ci-local.ps1 -Python <python.exe のパス> -Only statescope
```

`SKIP`（終了コード 5）= StateScope が指定されていない・見つからない。以下は手で分けて動かす場合です。

窓の外から UI Automation で操作して確かめる手順は `statescope/README.md` に書いてあります（14 シナリオ。書き方は `statescope/GUIDE.md`）。

```powershell
cd statescope
& "$ss\host\statescope.exe" token new secrets\agent.token       # PC ごとに 1 回
# 別の窓で開いたままにする:
& "$ss\agent\StateScope.Agent.exe" --token-file secrets\agent.token --port 7730 --probe-pipe statescope-probe-traceloop --no-tray
& "$ss\host\statescope.exe" validate .
& "$ss\host\statescope.exe" run .
```

- **キーボードやマウスの合成入力はこの手順の外**（フォーカスを奪う。CLAUDE.md）。StateScope は UI Automation で読み・操作するので、動かしている間は PC を触らない。
- 記録は `statescope\runs\`（Git に入れない）。落ちたシナリオは、証拠の画像を見る。
- 0.77A でシナリオ `cr-items`（変更要求のアイテムの操作）、0.78A で `cr-close`（持ち越して閉じる）、0.79B で `map-scope-reason`（範囲の理由）、0.80A で `cr-triage`（振り分け）、0.81A で `cr-starts`（起点を変えて洗い出す）・`cr-undo`（振り分けの取り消し）を足した。`unlinked-items`・「整理」・「含まれる」の札は、見本の台帳にその状態が無いので**シナリオがありません**。目視（§5）で確かめる。

## 9. 結果の返し方（書式）

確認した版・日付・環境（手元 / VM、Windows のバージョン）を書いたうえで、次の表を埋めて `docs/plan.md` の「現在のステップ」に反映します（または依頼元に伝える）。

```
確認: 版 0.81B / 2026-12-xx / Windows 11 (VM)
| 項目 | 結果 | メモ |
| ci-local portable | PASS | |
| ci-local windows | PASS / SKIP(3) | |
| selftest | 0 | 振り分けの手順の詳細に「未決に戻す・起点 … → 実行 3」 |
| 目視: 地図の右パネル（範囲の理由） | OK / 問題あり | 見た画面 |
| 目視: 整理の表示 | | |
| 目視: 紐づかないアイテム | | |
| 目視: 「含まれる」の札 | | |
| demo: 振り分けタブ（0.80A） | | |
| demo: 起点・未決に戻す（0.81A） | | |
| demo の手操作 | | |
| コマンド（scope / bulk / reopen） | | |
| StateScope（14 本） | 実施 / 未実施 | 落ちたシナリオ名。`cr-starts` は見出し（`<summary>`）を押せたか |
```

- 「確かめた」と「確かめていない」を分けて書く。SKIP・未実施は未確認として残す。
- 問題を見つけたら、再現の手順・見えたもの・期待したものを 1 件ずつ。画面の問題は PNG を添える。

## 10. つまずいたとき

| 症状 | 原因と手当て |
|---|---|
| `npm : このシステムではスクリプトの実行が無効…` | 実行ポリシー。`npm.cmd` を使う（`scripts` は対応済み）。`dotnet build` の前に `npm.cmd run build` の成功を確認 |
| selftest が通るが画面が古い | `ui\dist` が古い。§2 をやり直し、手順の詳細の文言（版ごとの目印）で新しい画面か確かめる |
| selftest が 3 / 4 | 3 = ログオンしていない（VM に RDP でログオン）、4 = WebView2 Runtime が無い（Microsoft の Evergreen Runtime を入れる） |
| selftest が 2（時間切れ） | 初回の WebView2 起動が遅い。`--timeout-ms 180000` で再実行 |
| `%TEMP%\traceloop-wv2-…` が残る | 窓を強制終了すると使い捨てのプロファイルが消し残る。手で消してよい |
| 日本語が文字化け | §7 の `chcp 65001`。ファイルを PowerShell 5.1 の `>` で書き出すと BOM 付きの UTF-16 になる（取り込みのファイルは UTF-8 で書く） |
| 日付・月で期待値がずれる | 新しい記録の ID は実際の月（`2612_…`）。自己検査・StateScope の定義で `2611` を決め打ちしていないか |
