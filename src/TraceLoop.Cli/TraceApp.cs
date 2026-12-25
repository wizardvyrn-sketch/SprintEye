using System.CommandLine;
using System.Diagnostics;
using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Cli;

/// <summary>
/// CLI `trace` の本体。Main から切り離して Run(args, out, err) の形にしてあり、テスト・シナリオ（spec 08 §8.2）から同じ経路で呼べる。
/// 終了コード: 0=正常 1=検査でエラーあり 2=使い方・台帳が開けないなど 3=書き込みに失敗（使用中・競合・読み取り専用・検査に違反。何も書いていない）
/// 70=想定外の内部エラー（内容は出さず、ログの ref だけを伝える）（spec 05 §5.3）。
/// </summary>
public static class TraceApp
{
    public const int Ok = 0, CheckFailed = 1, Usage = 2, WriteFailed = 3, Internal = 70;

    public static async Task<int> RunAsync(string[] args, TextWriter output, TextWriter error, Func<string, string?>? env = null, string? cwd = null,
        TimeProvider? clock = null, Action<string>? stepHook = null)
    {
        env ??= Environment.GetEnvironmentVariable;
        cwd ??= Directory.GetCurrentDirectory();
        var log = MakeLog(env, clock);
        var c = new CmdCtx(env, cwd, clock, log, stepHook, output, error);

        log.Cleanup();
        log.BeginRequest();
        log.Write(new StartEvent(DiagCommand.AppVersion(), "1.0", LedgerStore.SupportedSchema, DiagCommand.CurrentOs(), new ExternalState(false, false, false)));
        var sw = Stopwatch.StartNew();
        try
        {
            return await BuildRoot(c).Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error, EnableDefaultExceptionHandler = false });
        }
        catch (SimulatedCrashException)
        {
            throw;   // 故障の注入は、プロセスが落ちたのと同じ扱い（内部エラーの記録を通さない）
        }
        catch (Exception e)
        {
            // 想定外の例外: メッセージ・スタックは画面にもログにも出さない（内容が入り得る）。ref だけを伝える
            var rf = Guid.NewGuid().ToString("N")[..8];
            log.Write(new InternalErrorEvent(rf, LogTypeName.Of(e), RequestType(args)));
            error.WriteLine($"E_INTERNAL: 内部エラーが起きました（ref: {rf}）。ログの ref から調べられます");
            return Internal;
        }
        finally
        {
            log.Write(new ShutdownEvent(sw.ElapsedMilliseconds, 0));
        }
    }

    static TraceLog MakeLog(Func<string, string?> env, TimeProvider? clock)
    {
        var dir = env(CmdCtx.LogDirEnv) ?? (env(CmdCtx.LogSwitchEnv) == "off" ? null : TraceLog.DefaultDir());
        return new TraceLog(dir, clock ?? AmbientClock.Default, LogSource.Cli);
    }

    static LogRequestType RequestType(string[] args) => (args.ElementAtOrDefault(0), args.ElementAtOrDefault(1)) switch
    {
        ("import", _) => LogRequestType.Import,
        ("init", _) => LogRequestType.Init,
        ("prompt", _) => LogRequestType.Prompt,
        ("check", _) => LogRequestType.Check,
        ("config", _) => LogRequestType.Config,
        ("diag", _) => LogRequestType.Diag,
        ("cr", "new") => LogRequestType.CrNew,
        ("cr", "status") => LogRequestType.Item,
        ("cr", "close") => LogRequestType.Item,
        ("cr", "cancel") => LogRequestType.Item,
        ("cr", "reopen") => LogRequestType.Item,
        ("backlog", _) => LogRequestType.Backlog,
        ("report", _) => LogRequestType.Report,
        ("item", _) => LogRequestType.Item,
        ("scenario", _) => LogRequestType.ScenarioRun,
        ("scan", _) => LogRequestType.Scan,
        ("sweep", _) => LogRequestType.Sweep,
        ("impact", _) => LogRequestType.Impact,
        ("verify", _) => LogRequestType.Verify,
        ("screen", _) => LogRequestType.Screen,
        ("features", _) => LogRequestType.Features,
        ("qa", _) => LogRequestType.Qa,
        _ => LogRequestType.Unknown,
    };

    /// <summary>--diff の値: 無ければ null、値なしで付けたら ""（作業中の変更）、あれば版。</summary>
    static string? DiffValue(ParseResult pr, Option<string?> o) => pr.GetResult(o) is null ? null : pr.GetValue(o) ?? "";

    static RootCommand BuildRoot(CmdCtx c)
    {
        var root = new RootCommand("trace: 要件・仕様・コード・テスト・協議を ID でつなぐ台帳ツール（仮称 TraceLoop）");
        var ledger = new Option<string?>("--ledger") { Description = $"台帳のフォルダ（省略時は環境変数 {LedgerLocator.EnvName}、現在のフォルダ、既定の置き場所の順に探す）", Recursive = true };
        root.Options.Add(ledger);

        // ---- trace check ----
        var minLevel = new Option<string>("--min") { Description = "表示する重さの下限: error / warning / info", DefaultValueFactory = _ => "info" };
        var check = new Command("check", "台帳の検査（書式・参照・整合性・抜けの一覧）。エラーがあれば終了コード 1");
        check.Options.Add(minLevel);
        check.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(Commands.Check(pr.GetValue(ledger), pr.GetValue(minLevel)!, c)));
        root.Subcommands.Add(check);

        // ---- trace config ----
        var config = new Command("config", "設定の状態一覧（台帳・root・外部への送信の ON/OFF）");
        config.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(Commands.Config(pr.GetValue(ledger), c)));
        root.Subcommands.Add(config);

        // ---- trace cr new ----
        var cr = new Command("cr", "変更要求（C）の操作");
        var title = new Argument<string>("title") { Description = "変更要求の題名" };
        var from = new Option<string?>("--from") { Description = "洗い出しの起点にする機能の ID（例 F2611_001）" };
        var background = new Option<string?>("--background") { Description = "背景（任意）" };
        var crNew = new Command("new", "変更要求を起票して ID を振る（状態は「起票」。洗い出しは順 2 で実装）");
        crNew.Arguments.Add(title);
        crNew.Options.Add(from);
        crNew.Options.Add(background);
        crNew.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(Commands.CrNew(pr.GetValue(ledger), pr.GetValue(title)!, pr.GetValue(from), pr.GetValue(background), c)));
        cr.Subcommands.Add(crNew);
        var crId = new Argument<string>("cr") { Description = "変更要求の ID（例 C2611_004）" };
        var crSt = new Argument<string>("status") { Description = "起票 / 洗い出し中 / 対応中（完了・中止は別の操作）" };
        var crWhy = new Option<string?>("--reason") { Description = "理由（任意。履歴に残る）" };
        var crStatus = new Command("status", "変更要求の状態を変える（履歴に残る）");
        crStatus.Arguments.Add(crId); crStatus.Arguments.Add(crSt); crStatus.Options.Add(crWhy);
        crStatus.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.CrStatus(pr.GetValue(ledger), pr.GetValue(crId)!, pr.GetValue(crSt)!, pr.GetValue(crWhy), c)));
        cr.Subcommands.Add(crStatus);
        root.Subcommands.Add(cr);

        // ---- trace diag ----
        var bundle = new Option<string?>("--bundle") { Description = "問い合わせ用の zip の出力先（診断と直近のログ。内容は含まない。送るかは利用者が決める）" };
        var clArg = new Argument<string>("cr") { Description = "変更要求の ID" };
        var clForce = new Option<bool>("--force") { Description = "完了判定を満たしていなくても強制して閉じる（--reason が必要。台帳に「強制」と残り、点検が拾う）" };
        var clWhy = new Option<string?>("--reason") { Description = "理由（強制・中止で必須）" };
        var clCarry = new Option<string?>("--carry-over") { Description = "未了のアイテム・未決の協議を持ち越す先（変更要求の ID、または新しく作る変更要求＝バックログの題名）" };
        var crClose = new Command("close", "変更要求を完了にする。完了判定（全アイテムが確認済み/対象外・紐づく協議が決定）を満たすか、--carry-over で持ち越すか、--force --reason で強制する");
        crClose.Arguments.Add(clArg); crClose.Options.Add(clForce); crClose.Options.Add(clWhy); crClose.Options.Add(clCarry);
        crClose.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.CrClose(pr.GetValue(ledger), pr.GetValue(clArg)!, pr.GetValue(clForce), pr.GetValue(clWhy), pr.GetValue(clCarry), c)));
        var cnArg = new Argument<string>("cr") { Description = "変更要求の ID" };
        var cnWhy = new Option<string?>("--reason") { Description = "中止の理由（必須）" };
        var crCancel = new Command("cancel", "変更要求を中止する（理由が必須。アイテム・協議はそのまま残る）");
        crCancel.Arguments.Add(cnArg); crCancel.Options.Add(cnWhy);
        crCancel.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.CrCancel(pr.GetValue(ledger), pr.GetValue(cnArg)!, pr.GetValue(cnWhy), c)));
        var rpArg = new Argument<string>("cr") { Description = "変更要求の ID" };
        var rpWhy = new Option<string?>("--reason") { Description = "開き直す理由（必須。履歴に残る）" };
        var crReopen = new Command("reopen", "閉じた（完了・中止の）変更要求を「対応中」に開き直す（理由が必須。アイテム・協議は変えない）");
        crReopen.Arguments.Add(rpArg); crReopen.Options.Add(rpWhy);
        crReopen.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.CrReopen(pr.GetValue(ledger), pr.GetValue(rpArg)!, pr.GetValue(rpWhy), c)));
        cr.Subcommands.Add(crClose); cr.Subcommands.Add(crCancel); cr.Subcommands.Add(crReopen);

        var diag = new Command("diag", "診断（版・台帳・root・ロック・ログ。実データの中身は出さない）");
        diag.Options.Add(bundle);
        diag.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(DiagCommand.Run(pr.GetValue(ledger), pr.GetValue(bundle), c)));
        root.Subcommands.Add(diag);

        // ---- trace scan ----
        var rebuild = new Option<bool>("--rebuild") { Description = "索引（SQLite）を捨てて、YAML から作り直す" };
        var scan = new Command("scan", "索引（SQLite）を YAML の今の状態に合わせ、root のソースの場所とファイル数を調べる（解析は順 2）");
        scan.Options.Add(rebuild);
        var reverse = new Option<bool>("--reverse") { Description = "逆解析: root のソースを解析して、記号・呼び出し・データ・入口・分岐を索引に保存する（ソースの版が前回と同じなら飛ばす）" };
        scan.Options.Add(reverse);
        scan.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(Commands.Scan(pr.GetValue(ledger), pr.GetValue(rebuild), pr.GetValue(reverse), c)));
        root.Subcommands.Add(scan);

        // ---- trace sweep ----
        var sweep = new Command("sweep", "台帳全体の点検: 検査・索引・（--reverse でソースの解析をやり直して前回と比較）・記録どうしの食い違いと放置の指摘。何も書かない");
        var sweepReverse = new Option<bool>("--reverse") { Description = "ソースの解析をやり直して、前回との違いと、機能の範囲・洗い出しとの照合を出す" };
        var sweepDays = new Option<int>("--days") { Description = "この日数を超えた未決・確認の放置を指摘する（0 = 指摘しない）", DefaultValueFactory = _ => LedgerSweep.DefaultLongDays };
        var sweepMin = new Option<string>("--min") { Description = "出す指摘の下限: warning / info", DefaultValueFactory = _ => "info" };
        sweep.Options.Add(sweepReverse); sweep.Options.Add(sweepDays); sweep.Options.Add(sweepMin);
        sweep.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(SweepCommand.Run(pr.GetValue(ledger), pr.GetValue(sweepReverse), pr.GetValue(sweepDays), pr.GetValue(sweepMin)!, c)));
        root.Subcommands.Add(sweep);

        // ---- trace impact ----
        var kw = new Option<string[]>("--keyword", "-k") { Description = "起点の語（関数の名前・本文に合う。カンマ区切り・複数指定可）", AllowMultipleArgumentsPerToken = true };
        var fn = new Option<string[]>("--fn") { Description = "起点の関数（記号の一部。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var fl = new Option<string[]>("--file") { Description = "起点のファイル（パスの一部。そのファイルの関数すべて。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var iroot = new Option<string?>("--root") { Description = "対象の root（省略時は解析結果のある最初の root）" };
        var top = new Option<int>("--top") { Description = "表示する件数（0 = 予算の件数。予算より大きくすると圏外の上位も見える）", DefaultValueFactory = _ => 0 };
        var explain = new Option<bool>("--explain") { Description = "順位の内訳（信号ごとの寄与）と、圏外の関数が入るのに足りない点を出す" };
        var comments = new Option<bool>("--comments") { Description = "語をコメントにも探す（日本語の説明に依頼の言葉があるとき）" };
        var nocc = new Option<bool>("--no-cochange") { Description = "git の履歴（共変更）の信号を使わない" };
        var at = new Option<string?>("--at") { Description = "共変更を見る履歴の終点（既定は HEAD）" };
        var json = new Option<bool>("--json") { Description = "JSON で出す（関数名が入る。端末のみ）" };
        var ifeat = new Option<string[]>("--feature", "-F") { Description = "起点の機能（確定済みの機能の ID。その範囲の関数を起点にする。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var isuggest = new Option<string?>("--suggest") { Description = "依頼文から起点の語を提案する（機械の提案。起点には自動で入れない。合う関数の件数つき）" };
        var icr = new Option<string?>("--cr") { Description = "洗い出しの実行をこの変更要求（例 C2611_004）に記録し、候補を保存する（振り分けは `trace screen`）" };
        var ianalysis = new Option<string?>("--analysis") { Description = "（開発用）索引の代わりに analysis/1 の JSON を読む", Hidden = true };
        var irepo = new Option<string?>("--repo") { Description = "（開発用）--analysis のとき、共変更を見る git リポジトリ", Hidden = true };
        var impact = new Command("impact", "洗い出し: 起点から、変更の影響を受けそうな関数を順位づけて候補に出す（先に `trace scan --reverse`）");
        var isib = new Option<string[]>("--sibling") { Description = "種類の起点: 既存の種類の名前（例 reload）。その種類を文字列の定数・欄や値として扱う関数を起点にする（新しい種類を足すときの足し忘れ探し。カンマ区切り・複数指定可）", AllowMultipleArgumentsPerToken = true };
        var iwt = new Option<bool>("--with-tests") { Description = "テストの関数も予算の席に入れる（0.88A までの動き。既定は、テストは別の欄に出し、席は製品の関数だけで使う）" };
        impact.Options.Add(iwt);
        foreach (var opt in new Option[] { kw, fn, fl, iroot, top, explain, comments, nocc, at, json, icr, isuggest, ifeat, ianalysis, irepo, isib }) impact.Options.Add(opt);
        impact.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ImpactCommand.Run(pr.GetValue(ledger),
            new ImpactCommand.Options(pr.GetValue(iroot), pr.GetValue(kw) ?? [], pr.GetValue(fn) ?? [], pr.GetValue(fl) ?? [], pr.GetValue(top), pr.GetValue(explain), pr.GetValue(comments), pr.GetValue(nocc), pr.GetValue(at), pr.GetValue(json), pr.GetValue(ianalysis), pr.GetValue(irepo), pr.GetValue(icr), pr.GetValue(isuggest), pr.GetValue(ifeat) ?? [], pr.GetValue(isib) ?? [], WithTests: pr.GetValue(iwt)), c)));
        root.Subcommands.Add(impact);

        // ---- trace verify（FN-14、0.66A）----
        var vindex = new Option<string?>("--index") { Description = "StateScope の定義の索引（`statescope export <defs> --index --out <file>` の JSON、statescope-index/1。省略時は local.yml の verify.statescope.index）" };
        var vsource = new Option<string?>("--source") { Description = "対象のソースのフォルダ（読むだけ。省略時は台帳の root の場所）" };
        var vroot = new Option<string?>("--root") { Description = "対象の root（省略時は解析結果のある最初の root）" };
        var vruns = new Option<string?>("--runs") { Description = "StateScope の実行の記録のフォルダ（runs/。verdicts.json と coverage.json を読む。値は読まない。省略時は local.yml の verify.statescope.runs）" };
        var vcr = new Option<string?>("--cr") { Description = "変更要求（例 C2611_004）: 振り分けで「対象」にした関数を変更として照合する" };
        var vharness = new Option<string[]>("--harness") { Description = "道具モード: 照合の対象のソースが試験する側の道具（StateScope 自身）のとき、道具のプロジェクトのフォルダ（例 src/StateScope.Host,src/StateScope.Agent,src/StateScope.Core）。どのシナリオでも動く部品として扱う（アダプタ別のファイルはその端末を起動するときだけ）。省略時は local.yml の verify.statescope.harness", AllowMultipleArgumentsPerToken = true };
        var vapply = new Option<bool>("--apply") { Description = "（--cr と）足りない確認を、その変更要求の開発アイテム（追加テスト・影響確認）として足す。同じ要約のアイテムは足さない" };
        var vdiff = new Option<string?>("--diff") { Description = "git の差分の行を変更として照合する（読むだけ）。値なし = 作業中の変更（HEAD と作業ツリー、管理の外の新しいファイルも）、A = A と作業ツリー、A..B・A...B、A^! = コミット A だけ。名前は root（--source）からの相対", Arity = ArgumentArity.ZeroOrOne };
        var vnore = new Option<bool>("--no-reanalyze") { Description = "（--diff と）差分の新しい側の版が作業ツリーと違っても、取り出して解析し直さず、今の解析とソースで照らす（行がずれることがある）" };
        var vchanges = new Option<string?>("--changes") { Description = "変更の一覧の JSON（[{key, title, units:[ファイル|名前], lines:[ファイル:行], at}]）" };
        var vfn = new Option<string[]>("--fn") { Description = "変えた部品（型.メンバー、Main:MapPost /api/…、ファイル|名前。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var vline = new Option<string[]>("--line") { Description = "変えた行（root からの相対のファイル:行。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var vat = new Option<string?>("--at") { Description = "変更の日（yyyy-mm-dd。最後の実行がこれより前なら「古い」）" };
        var vtitle = new Option<string?>("--title") { Description = "変更の題（表示だけ）" };
        var vjson = new Option<bool>("--json") { Description = "機械向けの JSON で出す" };
        var vanalysis = new Option<string?>("--analysis") { Description = "（開発用）索引の代わりに analysis/1 の JSON を読む", Hidden = true };
        var verify = new Command("verify", "動作確認の充分性（StateScope との照合、FN-14）");
        var vcheck = new Command("check", "変更ごとに、流す StateScope のシナリオと、足りない確認（確認点なし・シナリオなし・通っていない・古い・実行するシナリオなし）を出す（台帳には書かない）");
        foreach (var opt in new Option[] { vindex, vsource, vroot, vruns, vcr, vapply, vharness, vdiff, vnore, vchanges, vfn, vline, vat, vtitle, vjson, vanalysis }) vcheck.Options.Add(opt);
        vcheck.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(VerifyCommand.Check(pr.GetValue(ledger),
            new VerifyCommand.Options(pr.GetValue(vindex), pr.GetValue(vsource), pr.GetValue(vroot), pr.GetValue(vruns), pr.GetValue(vchanges), pr.GetValue(vfn) ?? [],
                pr.GetValue(vline) ?? [], pr.GetValue(vat), pr.GetValue(vtitle), pr.GetValue(vjson), pr.GetValue(vanalysis), pr.GetValue(vcr), pr.GetValue(vapply), Harness: pr.GetValue(vharness),
                Diff: DiffValue(pr, vdiff), NoReanalyze: pr.GetValue(vnore)), c)));
        verify.Subcommands.Add(vcheck);
        var vplan = new Command("plan", "流す StateScope のシナリオだけを、`statescope run <defs> --scenario …` の形で出す（--cr・--fn・--line・--changes）");
        foreach (var opt in new Option[] { vindex, vsource, vroot, vruns, vcr, vharness, vdiff, vnore, vchanges, vfn, vline, vanalysis }) vplan.Options.Add(opt);
        vplan.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(VerifyCommand.Check(pr.GetValue(ledger),
            new VerifyCommand.Options(pr.GetValue(vindex), pr.GetValue(vsource), pr.GetValue(vroot), pr.GetValue(vruns), pr.GetValue(vchanges), pr.GetValue(vfn) ?? [],
                pr.GetValue(vline) ?? [], null, null, false, pr.GetValue(vanalysis), pr.GetValue(vcr), false, PlanOnly: true, Harness: pr.GetValue(vharness),
                Diff: DiffValue(pr, vdiff), NoReanalyze: pr.GetValue(vnore)), c)));
        verify.Subcommands.Add(vplan);
        var vdefs = new Argument<string>("defs") { Description = "StateScope の定義のフォルダ（system.yaml・screens/・model/・scenarios/）" };
        var vout = new Option<string?>("--out") { Description = "書き出すファイル（省略時は標準出力）" };
        var vidx = new Command("index", "StateScope の定義のフォルダから、StateScope なしで照合用の索引を作る（制約・一致・出来事・探索は入れない。0.79A）");
        vidx.Arguments.Add(vdefs); vidx.Options.Add(vout);
        vidx.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(VerifyCommand.Index(pr.GetValue(vdefs)!, pr.GetValue(vout), c)));
        verify.Subcommands.Add(vidx);
        root.Subcommands.Add(verify);

        // ---- trace features ----
        var features = new Command("features", "機能 F: 逆解析の機能候補を出し（propose）、人が名前を付けて確定し（accept）、一覧し（list）、名前を付け直し（rename）、範囲を直す（scope）");
        var fmin = new Option<int>("--min") { Description = "この関数の数より小さい候補を隠す", DefaultValueFactory = _ => 0 };
        var fall = new Option<bool>("--all") { Description = "確定済みの候補も出す" };
        var froot = new Option<string?>("--root") { Description = "対象の root（省略時は解析結果のある最初の root）" };
        var propose = new Command("propose", "機能候補（下書き）を出す。型ごと、25 関数以上の型だけ入口の近さで分ける");
        propose.Options.Add(fmin); propose.Options.Add(fall); propose.Options.Add(froot);
        propose.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(FeaturesCommand.Propose(pr.GetValue(ledger), pr.GetValue(froot), pr.GetValue(fmin), pr.GetValue(fall), c)));
        var fcand = new Option<string[]>("--cand") { Description = "確定する候補の番号（`propose` の表示。例 1,3,5-8。複数は 1 つの機能に結合）", AllowMultipleArgumentsPerToken = true };
        var fname = new Option<string?>("--name") { Description = "機能の名前（人が付ける）" };
        var fsum = new Option<string?>("--summary") { Description = "1〜2 行の説明（任意）" };
        var accept = new Command("accept", "候補を機能 F として確定して ID を振る（`F2611_001` から連番）");
        accept.Options.Add(fcand); accept.Options.Add(fname); accept.Options.Add(fsum); accept.Options.Add(froot);
        accept.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(FeaturesCommand.Accept(pr.GetValue(ledger),
            new FeaturesCommand.AcceptOptions(pr.GetValue(fcand) ?? [], pr.GetValue(fname), pr.GetValue(fsum), pr.GetValue(froot)), c)));
        var flist = new Command("list", "確定済みの機能の一覧");
        flist.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(FeaturesCommand.List(pr.GetValue(ledger), c)));
        var fid = new Argument<string>("id") { Description = "機能の ID（例 F2611_001）" };
        var fnew = new Argument<string>("name") { Description = "新しい名前" };
        var frename = new Command("rename", "機能の名前を付け直す（履歴に残る）");
        frename.Arguments.Add(fid); frename.Arguments.Add(fnew);
        frename.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(FeaturesCommand.Rename(pr.GetValue(ledger), pr.GetValue(fid)!, pr.GetValue(fnew)!, c)));
        var sid = new Argument<string>("id") { Description = "機能の ID（例 F2611_001）" };
        var sinc = new Option<string[]>("--include") { Description = "範囲に含める指定（フォルダ `src/Foo/`・ファイル `src/Foo/Bar.cs`・型 `T:Ns.Type`・関数 `M:...`。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var sexc = new Option<string[]>("--exclude") { Description = "範囲から除く指定（書き方は --include と同じ）", AllowMultipleArgumentsPerToken = true };
        var srem = new Option<string[]>("--remove") { Description = "含める・除くから取り除く指定（入口は外せない）", AllowMultipleArgumentsPerToken = true };
        var sdry = new Option<bool>("--dry-run") { Description = "書かずに、関数の数の今 → 後と警告だけ見せる" };
        var fscope = new Command("scope", "機能の範囲（含める・除く）を直す。直す前後の関数の数と、当たらない指定の理由を見せる（履歴に残る）");
        fscope.Arguments.Add(sid); fscope.Options.Add(sinc); fscope.Options.Add(sexc); fscope.Options.Add(srem); fscope.Options.Add(sdry); fscope.Options.Add(froot);
        fscope.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(FeaturesCommand.Scope(pr.GetValue(ledger),
            new FeaturesCommand.ScopeOptions(pr.GetValue(sid)!, pr.GetValue(sinc) ?? [], pr.GetValue(sexc) ?? [], pr.GetValue(srem) ?? [], pr.GetValue(froot), pr.GetValue(sdry)), c)));
        features.Subcommands.Add(propose); features.Subcommands.Add(accept); features.Subcommands.Add(flist); features.Subcommands.Add(frename); features.Subcommands.Add(fscope);
        root.Subcommands.Add(features);

        // ---- trace qa ----
        var qa = new Command("qa", "協議（Q&A 表）: 取り込み（import）・未決一覧（list）・採用案の決定（decide）・回答（answer）・追加回答なしで進める（proceed）・保留（defer）・取り下げ（withdraw）・再協議（reopen）・案の追加（alt-add）・変更要求への紐づけ（link）・協議待ち（wait）");
        var qfile = new Argument<string>("file") { Description = "Q&A 表（.xlsx / .csv）。読むだけで書き換えない" };
        var qprofile = new Option<string>("--profile") { Description = "取り込み設定（ファイルのパス、または台帳の profiles/<名前>.yml の名前）", Required = true };
        var qdry = new Option<bool>("--dry-run") { Description = "何も書かずに、取り込んだらどうなるかだけ出す" };
        var qimport = new Command("import", "Q&A 表を協議事項 Q（と案）として取り込む。再取り込みは元の位置で同じ Q を見つけ、変わったものだけ更新して「要確認」を付ける");
        qimport.Arguments.Add(qfile); qimport.Options.Add(qprofile); qimport.Options.Add(qdry);
        qimport.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Import(pr.GetValue(ledger), pr.GetValue(qfile)!, pr.GetValue(qprofile)!, pr.GetValue(qdry), c)));
        var qall = new Option<bool>("--all") { Description = "保留・取り下げ・回答済み・決定も出す" };
        var qstatus = new Option<string?>("--status") { Description = "状態を 1 つ指定して、その個別リストだけ出す（例: 取り下げ。理由つき）" };
        var qdays = new Option<int>("--days") { Description = "この日数を超えた未決を「長期」と示す（0 = 示さない）", DefaultValueFactory = _ => 14 };
        var qlist = new Command("list", "未決一覧（未回答と決定待ちを分け、経過日数・相手・止めているアイテムつき）");
        qlist.Options.Add(qall); qlist.Options.Add(qdays); qlist.Options.Add(qstatus);
        qlist.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.List(pr.GetValue(ledger), pr.GetValue(qall), pr.GetValue(qdays), pr.GetValue(qstatus), c)));
        var qid = new Argument<string>("q") { Description = "協議事項の ID（例 Q2611_003）" };
        var qalt = new Option<string>("--alt") { Description = "採用する案（記号 A または ID Q2611_003-A）", Required = true };
        var qby = new Option<string?>("--by") { Description = "決めた人（省略時は更新者）" };
        var qat = new Option<string?>("--at") { Description = "決めた日（省略時は今日）" };
        var qnote = new Option<string?>("--note") { Description = "メモ（任意）" };
        var qdecide = new Command("decide", "採用する案を決める（案の採否と決定を書き、状態を「決定」にする）");
        qdecide.Arguments.Add(qid); qdecide.Options.Add(qalt); qdecide.Options.Add(qby); qdecide.Options.Add(qat); qdecide.Options.Add(qnote);
        qdecide.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Decide(pr.GetValue(ledger), pr.GetValue(qid)!, pr.GetValue(qalt)!, pr.GetValue(qby), pr.GetValue(qat), pr.GetValue(qnote), c)));
        var qcr = new Argument<string>("cr") { Description = "変更要求の ID（例 C2611_004）" };
        var qq2 = new Argument<string>("q") { Description = "協議事項の ID" };
        var qlink = new Command("link", "変更要求に協議事項を結び付ける（C.questions）");
        qlink.Arguments.Add(qcr); qlink.Arguments.Add(qq2);
        qlink.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Link(pr.GetValue(ledger), pr.GetValue(qcr)!, pr.GetValue(qq2)!, c)));
        var qitem = new Argument<string>("item") { Description = "開発アイテムの ID（例 C2611_004-01）か、取り込みの key" };
        var qq3 = new Argument<string>("q") { Description = "止めている協議事項の ID" };
        var qwait = new Command("wait", "開発アイテムを「協議待ち」にして、止めている協議事項を結び付ける");
        qwait.Arguments.Add(qitem); qwait.Arguments.Add(qq3);
        qwait.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Wait(pr.GetValue(ledger), pr.GetValue(qitem)!, pr.GetValue(qq3)!, c)));
        var rItem = new Option<string?>("--item") { Description = "このアイテムだけ（例 C2611_004-01）" };
        var rQ = new Option<string?>("--q") { Description = "この協議事項で止まっているものだけ" };
        var qrelease = new Command("release", "決定済みの協議で止まっているアイテムの待ちを解除する（採用した案を decided_by に反映し、協議待ちを未着手に戻す。省略時は全部）");
        qrelease.Options.Add(rItem); qrelease.Options.Add(rQ);
        qrelease.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Release(pr.GetValue(ledger), pr.GetValue(rItem), pr.GetValue(rQ), c)));
        var qaQ = () => new Argument<string>("q") { Description = "協議事項の ID（例 Q2611_003）" };
        var qaText = new Argument<string>("text") { Description = "回答の文" };
        var qaBy = new Option<string?>("--by") { Description = "回答した人（省略時は更新者）" };
        var qaAt = new Option<string?>("--at") { Description = "回答した日（省略時は今日）" };
        var qanswer = new Command("answer", "回答を記録する（案が無ければ「回答済み（決定不要）」。案があれば回答だけ書き、採用案は decide で決める）");
        var qanswerQ = qaQ(); qanswer.Arguments.Add(qanswerQ); qanswer.Arguments.Add(qaText); qanswer.Options.Add(qaBy); qanswer.Options.Add(qaAt);
        qanswer.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Answer(pr.GetValue(ledger), pr.GetValue(qanswerQ)!, pr.GetValue(qaText)!, pr.GetValue(qaBy), pr.GetValue(qaAt), c)));
        var qpReason = new Option<string?>("--reason") { Description = "理由（任意。履歴に残る）" };
        var qproceed = new Command("proceed", "追加の回答なしで進める（案が無い協議を「回答済み（決定不要）」にする。理由は履歴に残る）");
        var qproceedQ = qaQ(); qproceed.Arguments.Add(qproceedQ); qproceed.Options.Add(qpReason);
        qproceed.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Proceed(pr.GetValue(ledger), pr.GetValue(qproceedQ)!, pr.GetValue(qpReason), c)));
        var qdReason = new Option<string>("--reason") { Description = "保留の理由", Required = true };
        var qdUntil = new Option<string?>("--until") { Description = "いつまで（日付。任意）" };
        var qdefer = new Command("defer", "保留にする（時期を改めて決める。保留は未決とは別に数える）");
        var qdeferQ = qaQ(); qdefer.Arguments.Add(qdeferQ); qdefer.Options.Add(qdReason); qdefer.Options.Add(qdUntil);
        qdefer.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Defer(pr.GetValue(ledger), pr.GetValue(qdeferQ)!, pr.GetValue(qdReason)!, pr.GetValue(qdUntil), c)));
        var qwReason = new Option<string>("--reason") { Description = "取り下げの理由", Required = true };
        var qwithdraw = new Command("withdraw", "取り下げる（質問自体が不要になった。決定済みは取り下げられない）");
        var qwithdrawQ = qaQ(); qwithdraw.Arguments.Add(qwithdrawQ); qwithdraw.Options.Add(qwReason);
        qwithdraw.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Withdraw(pr.GetValue(ledger), pr.GetValue(qwithdrawQ)!, pr.GetValue(qwReason)!, c)));
        var qrefQ = qaQ(); var qrefCr = new Option<string?>("--cr") { Description = "足す先の変更要求（協議に結び付いた終わっていないものが 1 つなら省略可）" };
        var qrefSummary = new Option<string?>("--summary") { Description = "アイテムの要約（省略時は採用案の文）" };
        var qreflect = new Command("reflect", "決定を反映する開発アイテムを足す（決定済みの協議の採用案を decided_by に持つ、未着手の「変更箇所」）");
        qreflect.Arguments.Add(qrefQ); qreflect.Options.Add(qrefCr); qreflect.Options.Add(qrefSummary);
        qreflect.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Reflect(pr.GetValue(ledger), pr.GetValue(qrefQ)!, pr.GetValue(qrefCr), pr.GetValue(qrefSummary), c)));
        var qripQ = qaQ();
        var qripple = new Command("ripple", "決定・回答の波及先（効きそうな未決の協議・開発アイテム）、または未決の協議に関係しそうな結論済みの協議を出す（何も書かない）");
        qripple.Arguments.Add(qripQ);
        qripple.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Ripple(pr.GetValue(ledger), pr.GetValue(qripQ)!, c)));
        var qrelQ = qaQ(); var qrelTo = new Argument<string>("to") { Description = "相手の協議（Q）か機能（F）の ID" };
        var qrelKind = new Option<string>("--kind") { Description = "関連 / 関係なし", Required = true };
        var qrelNote = new Option<string?>("--note") { Description = "メモ（任意）" };
        var qrelate = new Command("relate", "別の協議・機能との関連を記録する（関連 / 関係なし。人が確かめた結果。相手の決定が後から出るまで、点検は同じ確認を促さない）");
        qrelate.Arguments.Add(qrelQ); qrelate.Arguments.Add(qrelTo); qrelate.Options.Add(qrelKind); qrelate.Options.Add(qrelNote);
        qrelate.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Relate(pr.GetValue(ledger), pr.GetValue(qrelQ)!, pr.GetValue(qrelTo)!, pr.GetValue(qrelKind)!, pr.GetValue(qrelNote), c)));
        var qrbQ = qaQ(); var qrbBy = new Argument<string>("by") { Description = "根拠の協議（決定・回答済み）の ID" };
        var qrbKind = new Option<string>("--kind") { Description = "付随解決（回答済みにする。案が無い協議だけ）/ 重複（取り下げる）", Required = true };
        var qrbNote = new Option<string?>("--note") { Description = "メモ（任意）" };
        var qresolveBy = new Command("resolve-by", "別の協議の結論で解決する（付随解決 = 回答済み／重複 = 取り下げ。関連も一緒に記録する）");
        qresolveBy.Arguments.Add(qrbQ); qresolveBy.Arguments.Add(qrbBy); qresolveBy.Options.Add(qrbKind); qresolveBy.Options.Add(qrbNote);
        qresolveBy.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.ResolveBy(pr.GetValue(ledger), pr.GetValue(qrbQ)!, pr.GetValue(qrbBy)!, pr.GetValue(qrbKind)!, pr.GetValue(qrbNote), c)));
        var qaddTitle = new Argument<string>("title") { Description = "協議の見出し" };
        var qaddQuestion = new Option<string?>("--question") { Description = "質問の本文" };
        var qaddParent = new Option<string?>("--parent") { Description = "派生元の協議（Q）" };
        var qaddRef = new Option<string[]>("--ref") { Description = "関係する機能・検査事項（複数指定可）", AllowMultipleArgumentsPerToken = true, DefaultValueFactory = _ => [] };
        var qadd = new Command("add", "新しい協議を起こす（決定・回答から新たな事項が出たとき。状態は未回答）");
        qadd.Arguments.Add(qaddTitle); qadd.Options.Add(qaddQuestion); qadd.Options.Add(qaddParent); qadd.Options.Add(qaddRef);
        qadd.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.AddQ(pr.GetValue(ledger), pr.GetValue(qaddTitle)!, pr.GetValue(qaddQuestion), pr.GetValue(qaddParent), pr.GetValue(qaddRef)!, c)));
        var qrReason = new Option<string>("--reason") { Description = "再協議の理由", Required = true };
        var qreopen = new Command("reopen", "取り下げ・保留の協議を再協議に戻す（案が無ければ未回答、あれば案提示・決定待ち。止めていたアイテムの待ちは戻らない）");
        var qreopenQ = qaQ(); qreopen.Arguments.Add(qreopenQ); qreopen.Options.Add(qrReason);
        qreopen.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.Reopen(pr.GetValue(ledger), pr.GetValue(qreopenQ)!, pr.GetValue(qrReason)!, c)));
        var qaSummary = new Argument<string>("summary") { Description = "案の内容" };
        var qaPros = new Option<string?>("--pros") { Description = "メリット" };
        var qaCons = new Option<string?>("--cons") { Description = "デメリット" };
        var qaltAdd = new Command("alt-add", "案を足す（次の記号を付け、状態を「案提示・決定待ち」にする）");
        var qaltQ = qaQ(); qaltAdd.Arguments.Add(qaltQ); qaltAdd.Arguments.Add(qaSummary); qaltAdd.Options.Add(qaPros); qaltAdd.Options.Add(qaCons);
        qaltAdd.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(QaCommand.AltAdd(pr.GetValue(ledger), pr.GetValue(qaltQ)!, pr.GetValue(qaSummary)!, pr.GetValue(qaPros), pr.GetValue(qaCons), c)));
        foreach (var sc in new[] { qimport, qlist, qdecide, qanswer, qproceed, qdefer, qwithdraw, qreopen, qaltAdd, qripple, qrelate, qresolveBy, qadd, qreflect, qlink, qwait, qrelease }) qa.Subcommands.Add(sc);
        root.Subcommands.Add(qa);

        // ---- trace item ----
        var item = new Command("item", "開発アイテム: 足す（add。洗い出しの候補を経ない仕事）・状態を変える（status）");
        var iCr = new Argument<string>("cr") { Description = "変更要求の ID" };
        var iSum = new Argument<string>("summary") { Description = "何をするか（1 行）" };
        var iKind = new Option<string?>("--kind") { Description = "変更箇所（既定）/ 影響確認 / 追加テスト / 文書更新" };
        var iFeat = new Option<string?>("--feature") { Description = "対象の機能の ID（例 F2611_003）" };
        var iStat = new Option<string?>("--status") { Description = "始める状態: 未着手（既定）/ 実装済み / テスト済み（すでに終わった仕事の記録用）" };
        var iAdd = new Command("add", "開発アイテムを足す（`C2611_004-01` から連番）");
        iAdd.Arguments.Add(iCr); iAdd.Arguments.Add(iSum); iAdd.Options.Add(iKind); iAdd.Options.Add(iFeat); iAdd.Options.Add(iStat);
        iAdd.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.Add(pr.GetValue(ledger), pr.GetValue(iCr)!, pr.GetValue(iSum)!, pr.GetValue(iKind), pr.GetValue(iFeat), pr.GetValue(iStat), c)));
        var iId = new Argument<string>("item") { Description = "開発アイテムの ID（例 C2611_004-01）か、取り込みの key" };
        var iTo = new Argument<string>("status") { Description = "未着手 / 実装済み / テスト済み / 対象外" };
        var iWhy = new Option<string?>("--reason") { Description = "理由（対象外では必須。履歴に残る）" };
        var iSt = new Command("status", "開発アイテムの状態を変える（履歴に残る。協議待ちは `trace qa wait`）");
        iSt.Arguments.Add(iId); iSt.Arguments.Add(iTo); iSt.Options.Add(iWhy);
        iSt.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.Status(pr.GetValue(ledger), pr.GetValue(iId)!, pr.GetValue(iTo)!, pr.GetValue(iWhy), c)));
        var iRe = new Command("reconfirm", "決定の変更を確かめ直す（決定が変わって decided_by が付け替わったアイテムを、見直した印として記録。状態は変えない。コード・見失いの確かめ直しは未実装）");
        var iReId = new Argument<string>("item") { Description = "開発アイテムの ID（例 C2611_004-01）か、取り込みの key" };
        iRe.Arguments.Add(iReId);
        iRe.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.Reconfirm(pr.GetValue(ledger), pr.GetValue(iReId)!, c)));
        var vId = new Argument<string>("item") { Description = "開発アイテムの ID（例 C2611_004-01）か、取り込みの key" };
        var vMethod = new Option<string>("--method") { Description = "確認の方法: 実機 / レビュー / その他 / 整理（動作は確認していない。未着手も可）（必須）" };
        var vNote = new Option<string?>("--note") { Description = "確認の記録（任意）" };
        var iVer = new Command("verify", "開発アイテムを確認済みにする（実装済み・テスト済みのものを、確認者・日時・方法つきで）");
        iVer.Arguments.Add(vId); iVer.Options.Add(vMethod); iVer.Options.Add(vNote);
        iVer.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.Verify(pr.GetValue(ledger), pr.GetValue(vId)!, pr.GetValue(vMethod), pr.GetValue(vNote), c)));
        // 一括（D）: 1 つの変更要求の中を、条件で選んで 1 回の操作で変える。--dry-run で対象の件数と一覧だけ見る
        var bCr = new Option<string?>("--cr") { Description = "対象の変更要求の ID（必須）" };
        var bFrom = new Option<string[]>("--from") { Description = "今の状態で絞る（カンマ区切り・複数指定可。例 未着手,実装済み）", AllowMultipleArgumentsPerToken = true };
        var bMatch = new Option<string?>("--match") { Description = "要約に含まれる文字で絞る" };
        var bKind = new Option<string?>("--kind") { Description = "種類で絞る（変更箇所 / 影響確認 / 追加テスト / 文書更新）" };
        var bFeat = new Option<string?>("--feature") { Description = "機能の ID で絞る" };
        var bDry = new Option<bool>("--dry-run") { Description = "書かずに、対象の件数と一覧だけ見せる" };
        var bMethod = new Option<string>("--method") { Description = "確認の方法: 実機 / レビュー / その他 / 整理（動作は確認していない。未着手も完了にできる）" };
        var bNote = new Option<string?>("--note") { Description = "確認の記録（任意）" };
        var bTo = new Option<string>("--to") { Description = "未着手 / 実装済み / テスト済み / 対象外" };
        var bWhy = new Option<string?>("--reason") { Description = "理由（対象外では必須）" };
        var iBv = new Command("bulk-verify", "条件に合うアイテムを、まとめて確認済みにする（1 回の操作 = 1 トランザクション）");
        foreach (var x in new Option[] { bCr, bFrom, bMatch, bKind, bFeat, bDry, bMethod, bNote }) iBv.Options.Add(x);
        iBv.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.BulkVerify(pr.GetValue(ledger),
            new ItemCommand.BulkOptions(pr.GetValue(bCr), pr.GetValue(bFrom) ?? [], pr.GetValue(bMatch), pr.GetValue(bKind), pr.GetValue(bFeat), pr.GetValue(bDry), null, pr.GetValue(bMethod), null, pr.GetValue(bNote)), c)));
        var iBs = new Command("bulk-status", "条件に合うアイテムの状態を、まとめて変える（対象外は理由が必須）");
        foreach (var x in new Option[] { bCr, bFrom, bMatch, bKind, bFeat, bDry, bTo, bWhy }) iBs.Options.Add(x);
        iBs.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ItemCommand.BulkStatus(pr.GetValue(ledger),
            new ItemCommand.BulkOptions(pr.GetValue(bCr), pr.GetValue(bFrom) ?? [], pr.GetValue(bMatch), pr.GetValue(bKind), pr.GetValue(bFeat), pr.GetValue(bDry), pr.GetValue(bTo), null, pr.GetValue(bWhy), null), c)));
        item.Subcommands.Add(iAdd); item.Subcommands.Add(iSt); item.Subcommands.Add(iRe); item.Subcommands.Add(iVer); item.Subcommands.Add(iBv); item.Subcommands.Add(iBs);
        root.Subcommands.Add(item);

        // ---- trace screen ----
        var scr = new Argument<string>("cr") { Description = "変更要求の ID（例 C2611_004）" };
        var srun = new Option<long?>("--run") { Description = "洗い出しの実行の番号（省略時は最新）" };
        var srank = new Option<string[]>("--rank") { Description = "振り分ける候補の順位（例 1,3,5-8。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var sfn = new Option<string[]>("--fn") { Description = "振り分ける候補を関数名の一部で指定（複数指定可）", AllowMultipleArgumentsPerToken = true };
        var sdec = new Option<string?>("--decision") { Description = "決定: 対象 / 対象外 / 要調査（省略すると候補の一覧と決定の状況を出す）" };
        var sreason = new Option<string?>("--reason") { Description = "理由 1 行（対象外では必須）" };
        var ssum = new Option<string?>("--summary") { Description = "開発アイテムの要約（対象のとき。省略時は「<関数> を変更する」）" };
        var skind = new Option<string?>("--kind") { Description = "開発アイテムの種類: 変更箇所（既定）/ 影響確認 / 追加テスト / 文書更新" };
        var sall = new Option<bool>("--all") { Description = "一覧で予算の外（保存した「もっと見る」の分）も出す" };
        var sundo = new Option<bool>("--undo") { Description = "決定を取り消して未決に戻す（対象外・要調査だけ。附番済みは戻せない）" };
        var screen = new Command("screen", "洗い出しの候補を振り分ける（対象・対象外・要調査）。対象には開発アイテムの ID を振る");
        screen.Arguments.Add(scr);
        foreach (var opt in new Option[] { srun, srank, sfn, sdec, sreason, ssum, skind, sall, sundo }) screen.Options.Add(opt);
        screen.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ScreenCommand.Run(pr.GetValue(ledger),
            new ScreenCommand.Options(pr.GetValue(scr)!, pr.GetValue(srun), pr.GetValue(srank) ?? [], pr.GetValue(sfn) ?? [], pr.GetValue(sdec), pr.GetValue(sreason), pr.GetValue(ssum), pr.GetValue(skind), pr.GetValue(sall), pr.GetValue(sundo)), c)));
        root.Subcommands.Add(screen);

        // ---- trace backlog / report ----
        var backlog = new Command("backlog", "未了の一覧（終わっていない変更要求ごとの、未了のアイテムと未決の協議）");
        backlog.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ReportCommand.Backlog(pr.GetValue(ledger), c)));
        root.Subcommands.Add(backlog);
        var repOut = new Option<string?>("--out") { Description = "出力するフォルダ（省略時は現在のフォルダ。ソースの中には出せない）" };
        var report = new Command("report", "保守資料（台帳の写し: 機能一覧・変更要求と経緯・決定事項・未了・対応表）を HTML と Markdown で出力する。台帳は読むだけ");
        report.Options.Add(repOut);
        report.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ReportCommand.Report(pr.GetValue(ledger), pr.GetValue(repOut), c)));
        root.Subcommands.Add(report);

        // ---- trace init / import / prompt ----
        var initSystem = new Option<string?>("--system") { Description = "システム（プロジェクト）の名前。台帳の system になる" };
        var initRoot = new Option<string[]>("--root") { Description = "ソースの場所（名前=フォルダ。例 app=C:/src/MyApp。複数指定可）。ソースには何も書かない", AllowMultipleArgumentsPerToken = true };
        var initUser = new Option<string?>("--user") { Description = "記録の更新者名（省略時は Windows のユーザー名）" };
        var init = new Command("init", "台帳を作る（ledger.yml と local.yml を書く。--ledger で場所を指定、省略時は %LOCALAPPDATA%/TraceLoop/ledgers/<system>）");
        init.Options.Add(initSystem); init.Options.Add(initRoot); init.Options.Add(initUser);
        init.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ImportCommand.Init(pr.GetValue(ledger), pr.GetValue(initSystem), pr.GetValue(initRoot) ?? [], pr.GetValue(initUser), c)));
        root.Subcommands.Add(init);

        var impFile = new Argument<string>("file") { Description = "取り込みファイル（traceloop-import/1 の YAML）" };
        var impDry = new Option<bool>("--dry-run") { Description = "検査と予行だけ（何も書かない）。台帳がなくても検査できる" };
        impDry.Aliases.Add("--check");
        var impSrc = new Option<string[]>("--source") { Description = "ソースの場所（名前=フォルダ。台帳の local.yml に無いとき・台帳なしの検査で、ファイル・記号名の照合に使う。複数指定可）", AllowMultipleArgumentsPerToken = true };
        var import = new Command("import", "取り込みファイル（別の Claude や人が作った、機能・変更要求・アイテム・協議の下書き）を検査して台帳に取り込む。同じ key は上書きしない");
        import.Arguments.Add(impFile); import.Options.Add(impDry); import.Options.Add(impSrc);
        import.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ImportCommand.Run(pr.GetValue(ledger), pr.GetValue(impFile)!, pr.GetValue(impDry), pr.GetValue(impSrc) ?? [], c)));
        root.Subcommands.Add(import);

        var pKind = new Argument<string>("kind") { Description = "generate（取り込みファイルの作成の指示）/ check（作ったファイルの点検の指示）" };
        var pProject = new Option<string?>("--project") { Description = "プロジェクト名（台帳があれば省略可）" };
        var pRoot = new Option<string?>("--root") { Description = "root の名前（台帳があれば省略可）" };
        var pSource = new Option<string?>("--source") { Description = "ソースのフォルダ（相手の PC でのパス。台帳の local.yml の値と違うときに指定）" };
        var pManual = new Option<string[]>("--manual") { Description = "手作業で整理した資料のファイル名（複数指定可。相手の Claude に読ませる）", AllowMultipleArgumentsPerToken = true };
        var pOut = new Option<string?>("--out") { Description = "相手が作る取り込みファイルの名前（既定 traceloop-import.yml）" };
        var pView = new Option<string[]>("--viewpoint") { Description = "追加の観点（複数指定可）", AllowMultipleArgumentsPerToken = true };
        var pSave = new Option<string?>("--save") { Description = "標準出力でなく、このファイルに UTF-8 で保存する（PowerShell の「>」は文字化けするので、こちらを使う）" };
        var prompt = new Command("prompt", "別の Claude に渡す指示（作成用・点検用）を出す。出力をそのまま貼り付けて使う");
        prompt.Arguments.Add(pKind); foreach (var o in new Option[] { pProject, pRoot, pSource, pManual, pOut, pView, pSave }) prompt.Options.Add(o);
        prompt.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(ImportCommand.Prompt(pr.GetValue(ledger), pr.GetValue(pKind)!, pr.GetValue(pProject), pr.GetValue(pRoot), pr.GetValue(pSource), pr.GetValue(pManual) ?? [], pr.GetValue(pOut), pr.GetValue(pView) ?? [], pr.GetValue(pSave), c)));
        root.Subcommands.Add(prompt);

        // ---- trace gen-ts（隠し）----
        var genOut = new Option<string>("--out") { Description = "出力先（.ts）", Required = true };
        var genTs = new Command("gen-ts", "（開発用）画面の契約の型を C# の登録から TypeScript に生成する") { Hidden = true };
        genTs.Options.Add(genOut);
        genTs.SetAction((ParseResult pr, CancellationToken _) =>
        {
            var br = new TraceLoop.Bridge.Bridge(_ => Task.CompletedTask);
            TraceLoop.Bridge.AppHandlers.Register(br, ".");
            TraceLoop.Bridge.WorkflowHandlers.Register(br, new TraceLoop.Bridge.WorkflowEnv { Host = new TraceLoop.Bridge.NullHostServices(), OnLedger = _ => { } });
            File.WriteAllText(Path.GetFullPath(pr.GetValue(genOut)!, c.Cwd), TraceLoop.Bridge.TsGen.Generate(br.Handlers), new System.Text.UTF8Encoding(false));
            c.Out.WriteLine("wrote " + pr.GetValue(genOut));
            return Task.FromResult(Ok);
        });
        root.Subcommands.Add(genTs);

        // ---- trace analyze（隠し）----
        var adir = new Argument<string>("dir") { Description = "解析するフォルダ" };
        var rootName = new Option<string>("--root-name") { Description = "出力の source.root", DefaultValueFactory = _ => "app" };
        var ascm = new Option<string?>("--scm") { Description = "git のときだけ版（rev・dirty）を調べる" };
        var aout = new Option<string?>("--out") { Description = "analysis/1 の JSON の出力先" };
        var analyze = new Command("analyze", "（開発用）台帳を使わずフォルダの C# を解析して analysis/1 を出す") { Hidden = true };
        analyze.Arguments.Add(adir); analyze.Options.Add(rootName); analyze.Options.Add(ascm); analyze.Options.Add(aout);
        analyze.SetAction((ParseResult pr, CancellationToken _) => Task.FromResult(AnalyzeCommand.Run(pr.GetValue(adir)!, pr.GetValue(rootName)!, pr.GetValue(ascm), pr.GetValue(aout), c)));
        root.Subcommands.Add(analyze);

        // ---- trace scenario run ----
        var scenario = new Command("scenario", "シナリオ（台帳操作のテキスト）の実行");
        var file = new Argument<string>("file") { Description = "シナリオのファイル（.scn）" };
        var run = new Command("run", "シナリオを流して、期待と全シナリオ共通の自動検査（検査の違反・ログの漏れ）を確かめる。失敗があれば終了コード 1");
        run.Arguments.Add(file);
        run.SetAction(async (ParseResult pr, CancellationToken _) => await ScenarioRunner.RunCommandAsync(pr.GetValue(file)!, c));
        scenario.Subcommands.Add(run);
        root.Subcommands.Add(scenario);

        return root;
    }
}
