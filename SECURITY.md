# Security / セキュリティ

## Status

SprintEye (working title TraceLoop) is an alpha tool maintained by one person in spare time. There is **no security support or response-time commitment**. It has not been used on a real project yet.

## Reporting a vulnerability

Please do **not** open a public issue. Use GitHub's private vulnerability reporting ("Report a vulnerability" on the Security tab of this repository). Reports are read when time allows; there is no promised answer date.

## Security model and limitations

- **Local only by default.** Nothing leaves the machine unless you switch it on: registering the ledger in Git / SVN, writing to a pull request or issue, and any AI assistance are all off by default, and usage data is never sent. In the alpha the tool itself calls no AI and has no feature that sends data to a network service. `trace prompt generate` only writes instruction text that **you** may paste into a separate assistant; what you send there is your decision (check your organisation's rules first, because the instructions and the files you attach can contain source code).
- **It does not write to your source files, documents or Excel sheets.** It writes only its own ledger folder (YAML records, a rebuildable SQLite index, JSONL logs) the output files you ask for (`trace report`, exports) and, for the Windows window, a small WebView2 profile folder under `%LOCALAPPDATA%\TraceLoop` (window settings such as the language). Back the ledger up like any other work folder.
- **The ledger holds project content.** Records can contain feature names, function and file names, discussion texts and decisions of the system you analyse. Logs record file names, counts and IDs only, never source or discussion content. If the ledger is registered in a shared repository, everyone with access to that repository can read it. Do not commit a real customer's ledger, Q&A sheet or source to a public repository; everything under `samples/` and `tests/` here is fictitious.
- **It runs `git`.** Some commands (`impact`, `verify --diff`, scanning) start your installed `git` with read-only queries (log, diff, rev-parse) on the source folders you point at. As with any `git` command, that repository's own configuration applies; do not point the tool at a repository you do not trust.
- **The Windows window (WPF + WebView2) opens no network port.** The React page is served from a virtual host name mapped to a local folder. The window blocks outbound traffic from the page and from WebView2 itself (start-up arguments, settings, request / navigation handlers, a content-security policy; see `docs/spec/02-components-environment.md` §2.3.1). This was checked on one WebView2 Runtime version; re-check after a runtime update with the `netcheck` tool in `prototype/window-spike/`. The only exception is a debug port for development: it opens only when both environment variables `TRACELOOP_DEV=1` and `TRACELOOP_DEBUG_PORT=<port>` are set (the code is in every build, not only in development builds; it is not set by default and listens on the loopback address).
- **The source-code analysis reads files; it does not run them.** It uses Roslyn on the sources and project files and does not build or execute the analysed project.
- **Distribution.** This repository has no binary release yet. Executables built from it are unsigned (Windows SmartScreen may warn); when releases exist, compare the ZIP with its published SHA-256.
- **Not hardened for hostile input.** The ledger, import files (`traceloop-import/1`), Q&A workbooks and analysed sources are treated as trusted input from the person running the tool. Do not process files from untrusted parties.

---

## 状態

SprintEye（仮称 TraceLoop）は、個人が空き時間に保守するアルファ版。**セキュリティの対応や回答の期限は約束しない。** 実案件での運用はまだ。

## 脆弱性の報告

公開の Issue には書かず、このリポジトリの Security タブの「Report a vulnerability」（GitHub の非公開の脆弱性報告）を使ってください。返事は時間のあるときで、期日の約束はない。

## セキュリティの考え方と制限

- **既定は手元だけ。** Git / SVN への台帳の登録・PR や Issue への書き込み・AI の利用は、設定で ON にしたときだけ。利用状況の送信は一切しない。アルファ版は、ツール自身が AI を呼ばず、ネットワークのサービスへデータを送る機能も持たない。`trace prompt generate` は、**利用者が**別のアシスタントに貼る指示文を書き出すだけ。そこへ何を送るかは利用者の判断（指示文や添付ファイルにソースが含まれうるので、組織の規則を先に確かめる）。
- **元のソース・文書・Excel には書き込まない。** 書くのは台帳のフォルダ（YAML の記録・作り直せる SQLite の索引・JSONL のログ）と、頼まれた出力（`trace report`・書き出し）、Windows の窓の WebView2 のプロファイル（`%LOCALAPPDATA%\TraceLoop` の下。言語などの窓の設定）だけ。台帳は他の作業フォルダと同じようにバックアップする。
- **台帳には案件の中身が入る。** 機能名・関数名・ファイル名・協議の文・決定が入りうる。ログはファイル名・件数・ID だけで、ソースや協議の中身は書かない。共有のリポジトリに台帳を登録すると、そのリポジトリを読める人は全員読める。実在の顧客の台帳・Q&A 表・ソースを公開リポジトリへ入れない（このリポジトリの `samples/`・`tests/` はすべて架空）。
- **`git` を実行する。** 一部のコマンド（`impact`・`verify --diff`・走査）は、指定したソースのフォルダに対して、手元の `git` を読み取りの問い合わせ（log・diff・rev-parse）で起動する。`git` の通常の動きどおり、そのリポジトリの設定が効く。信用できないリポジトリを指定しない。
- **Windows の窓（WPF + WebView2）はネットワークのポートを開かない。** 画面は、フォルダに結び付けた仮想ホスト名で配信する。ページと WebView2 自身の外向きの通信は、起動引数・設定・要求と遷移のハンドラ・CSP で止める（`docs/spec/02-components-environment.md` §2.3.1）。確かめたのは 1 つの WebView2 Runtime の版だけで、更新後は `prototype/window-spike/` の `netcheck` で確かめ直す。例外は開発用のデバッグのポート: 環境変数 `TRACELOOP_DEV=1` と `TRACELOOP_DEBUG_PORT=<番号>` の両方があるときだけ開く（処理は開発版だけでなく全ビルドに入っている。既定では未設定で、ループバックのみ）。
- **ソースの解析は読むだけで、実行しない。** ソースとプロジェクトファイルを Roslyn で読む。解析対象のビルドも実行もしない。
- **配布。** このリポジトリにはまだバイナリの配布物が無い。ここから作った実行ファイルは署名していない（SmartScreen が警告することがある）。配布物ができたら、公開する SHA-256 と ZIP を照合する。
- **悪意のある入力への強化はしていない。** 台帳・取り込みファイル（`traceloop-import/1`）・Q&A のブック・解析対象のソースは、ツールを使う本人が用意した信頼できる入力として扱う。信用できない相手のファイルを処理しない。
