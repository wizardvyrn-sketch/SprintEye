namespace TraceLoop.Core.Logging;

/// <summary>
/// ログのイベント（spec 08 §8.1.4）。<b>イベントごとの型（record）で受ける</b>ので、一覧にない <c>ev</c> も、型にない項目も書けない。
/// 項目は <see cref="LogWriter"/> の型付きの口だけで書く。新しいイベントは、仕様の表と、ここへの型の追加が先。
/// </summary>
public abstract record LogEvent
{
    public abstract string Ev { get; }
    public virtual LogLevel Level => LogLevel.Info;
    /// <summary>台帳の書き込み 1 操作の ID（16 進 8 桁。ジャーナルの名前・履歴の ref と同じ）。</summary>
    public string? Op { get; init; }
    /// <summary>この事象に由来する要求の ID（画面の契約の要求 id。省略時は実行中の CLI の要求）。</summary>
    public string? ReqOverride { get; init; }
    public abstract void Fields(LogWriter w);

    /// <summary>仕様の表にある ev の名前（閉じた一覧）。実装済みかどうかに関わらず、書いてよい名前はここだけ。</summary>
    public static readonly IReadOnlySet<string> Catalog = new HashSet<string>
    {
        "start", "shutdown", "config.changed", "bridge", "internal_error", "ui.error", "ledger.op", "ledger.lock", "ledger.recover", "ledger.backup",
        "ledger.conflict", "ledger.stale", "scan.start", "scan.done", "impact.done", "verify.check", "analysis.run", "anchor.track", "import.qa", "import.package", "check.run", "sweep.run", "external.consent",
        "external.send", "diag",
    };
}

/// <summary>外部送信の種類ごとの ON/OFF（<c>start</c> の項目）。</summary>
public sealed record ExternalState(bool Ai, bool Pr, bool Scm);

public sealed record StartEvent(string App, string Contract, long LedgerSchema, LogOs Os, ExternalState External) : LogEvent
{
    public override string Ev => "start";
    public override void Fields(LogWriter w)
    {
        w.Text("app", App, LogWriter.VersionForm);
        w.Text("contract", Contract, LogWriter.VersionForm);
        w.Count("ledger_schema", LedgerSchema);
        w.Enum("os", Os);
        w.Bool("external_ai", External.Ai);
        w.Bool("external_pr", External.Pr);
        w.Bool("external_scm", External.Scm);
    }
}

public sealed record ShutdownEvent(long Ms, long Inflight) : LogEvent
{
    public override string Ev => "shutdown";
    public override void Fields(LogWriter w) { w.Ms("ms", Ms); w.Count("inflight", Inflight); }
}

/// <summary>想定外の例外。<b>メッセージ・スタックは書かない</b>。利用者には <see cref="Ref"/> だけを伝える。</summary>
public sealed record InternalErrorEvent(string Ref, LogTypeName Exception, LogRequestType Type) : LogEvent
{
    public override string Ev => "internal_error";
    public override LogLevel Level => LogLevel.Error;
    public override void Fields(LogWriter w) { w.Ref("ref", LogRef.From(Ref)); w.TypeName("exception", Exception); w.Enum("type", Type); }
}

public sealed record LedgerOpEvent(LogOpType Type, IReadOnlyList<LogId> Ids, long Files, LogOutcome Outcome, long Ms, LogCode? Code = null) : LogEvent
{
    public override string Ev => "ledger.op";
    public override LogLevel Level => Outcome == LogOutcome.Ok ? LogLevel.Info : LogLevel.Warn;
    public override void Fields(LogWriter w) { w.Enum("type", Type); w.Ids("ids", Ids); w.Count("files", Files); w.Enum("outcome", Outcome); w.Ms("ms", Ms); if (Code is { } c) w.Code("code", c); }
}

/// <summary>ロックの待ち・失敗（待たずに取れたときは出さない）。</summary>
public sealed record LedgerLockEvent(long WaitedMs, LogLockOutcome Outcome) : LogEvent
{
    public override string Ev => "ledger.lock";
    public override LogLevel Level => Outcome == LogLockOutcome.Busy ? LogLevel.Warn : LogLevel.Info;
    public override void Fields(LogWriter w) { w.Ms("waited_ms", WaitedMs); w.Enum("outcome", Outcome); }
}

public sealed record LedgerRecoverEvent(LogRecoverAction Action, string JournalOp, long Files) : LogEvent
{
    public override string Ev => "ledger.recover";
    public override LogLevel Level => LogLevel.Warn;
    public override void Fields(LogWriter w) { w.Enum("action", Action); w.Ref("journal", LogRef.Op(JournalOp)); w.Count("files", Files); }
}

public sealed record LedgerBackupEvent(long Files, long Kept) : LogEvent
{
    public override string Ev => "ledger.backup";
    public override void Fields(LogWriter w) { w.Count("files", Files); w.Count("kept", Kept); }
}

public sealed record LedgerConflictEvent(IReadOnlyList<LogId> Ids, long Files) : LogEvent
{
    public override string Ev => "ledger.conflict";
    public override LogLevel Level => LogLevel.Warn;
    public override void Fields(LogWriter w) { w.Ids("ids", Ids); w.Count("files", Files); }
}

/// <summary>索引（SQLite）が古かった・作り直した（YAML の外からの変更を検知した）。件数だけ。</summary>
public sealed record LedgerStaleEvent(long Changed, long Added, long Removed, LogStaleAction Action, long Ms) : LogEvent
{
    public override string Ev => "ledger.stale";
    public override LogLevel Level => Action == LogStaleAction.Rebuild ? LogLevel.Warn : LogLevel.Info;
    public override void Fields(LogWriter w) { w.Count("changed", Changed); w.Count("added", Added); w.Count("removed", Removed); w.Enum("action", Action); w.Ms("ms", Ms); }
}

public sealed record ScanStartEvent(LogRootName Root) : LogEvent
{
    public override string Ev => "scan.start";
    public override void Fields(LogWriter w) { w.RootName("root", Root); }
}

/// <summary>解析の要約（件数と入力の品質だけ。関数名は出さない）。</summary>
public sealed record ScanAnalysis(long Symbols, long Calls, long Unresolved, LogInputLevel Level, bool Skipped);

public sealed record ScanDoneEvent(LogRootName Root, long Files, long Bytes, long Ms, LogOutcome Outcome, ScanAnalysis? Analysis = null) : LogEvent
{
    public override string Ev => "scan.done";
    public override LogLevel Level => Outcome == LogOutcome.Ok && Analysis?.Level is null or LogInputLevel.Good ? LogLevel.Info : LogLevel.Warn;
    public override void Fields(LogWriter w)
    {
        w.RootName("root", Root); w.Count("files", Files); w.Count("bytes", Bytes); w.Ms("ms", Ms); w.Enum("outcome", Outcome);
        if (Analysis is { } a) { w.Count("symbols", a.Symbols); w.Count("calls", a.Calls); w.Count("unresolved", a.Unresolved); w.Enum("level", a.Level); w.Bool("skipped", a.Skipped); }
    }
}

/// <summary>洗い出し（trace impact）の要約。件数だけ。起点の語・関数名は出さない。</summary>
public sealed record ImpactDoneEvent(LogRootName Root, long Symbols, long Starts, long Budget, long Shown, long Ms, LogOutcome Outcome) : LogEvent
{
    public override string Ev => "impact.done";
    public override void Fields(LogWriter w) { w.RootName("root", Root); w.Count("symbols", Symbols); w.Count("starts", Starts); w.Count("budget", Budget); w.Count("shown", Shown); w.Ms("ms", Ms); w.Enum("outcome", Outcome); }
}

/// <summary>0.66A（FN-14）: 動作確認の充分性の照合（trace verify check）の要約。件数だけ。関数名・確認点の名前・シナリオの ID は出さない。</summary>
/// <remarks>0.70A: <c>--diff</c> のときだけ <c>files</c>（差分のファイルの数）。ファイル名は出さない。</remarks>
public sealed record VerifyCheckEvent(LogRootName Root, long Points, long Linked, long Scenarios, long Changes, long Plan, long Findings, long Ms, LogOutcome Outcome, long? DiffFiles = null, long? ReanalyzedSymbols = null) : LogEvent
{
    public override string Ev => "verify.check";
    public override void Fields(LogWriter w) { w.RootName("root", Root); w.Count("points", Points); w.Count("linked", Linked); w.Count("scenarios", Scenarios); w.Count("changes", Changes); w.Count("plan", Plan); w.Count("findings", Findings); if (DiffFiles is { } df) w.Count("files", df); if (ReanalyzedSymbols is { } rs) w.Count("reanalyzed_symbols", rs); w.Ms("ms", Ms); w.Enum("outcome", Outcome); }
}

/// <summary>Q&amp;A 表の取り込み（trace qa import）の要約。件数とファイル名だけ。質問・回答・シート名・No は出さない。</summary>
public sealed record ImportQaEvent(LogFileName File, long Created, long Updated, long Skipped, long Alternatives, long Warnings, long Ms, LogOutcome Outcome) : LogEvent
{
    public override string Ev => "import.qa";
    public override LogLevel Level => Outcome != LogOutcome.Ok ? LogLevel.Warn : Warnings > 0 ? LogLevel.Info : LogLevel.Info;
    public override void Fields(LogWriter w) { w.FileName("file", File); w.Count("created", Created); w.Count("updated", Updated); w.Count("skipped", Skipped); w.Count("alternatives", Alternatives); w.Count("warnings", Warnings); w.Ms("ms", Ms); w.Enum("outcome", Outcome); }
}

/// <summary>取り込みファイル（trace import）の要約。件数とファイル名だけ。名前・要約・パス・記号名は出さない。</summary>
public sealed record ImportPackageEvent(LogFileName File, bool Applied, long Features, long Changes, long Items, long Questions, long Skipped, long Errors, long Warnings, long Ms, LogOutcome Outcome) : LogEvent
{
    public override string Ev => "import.package";
    public override LogLevel Level => Outcome != LogOutcome.Ok ? LogLevel.Warn : LogLevel.Info;
    public override void Fields(LogWriter w)
    {
        w.FileName("file", File); w.Bool("applied", Applied); w.Count("features", Features); w.Count("changes", Changes); w.Count("items", Items); w.Count("questions", Questions);
        w.Count("skipped", Skipped); w.Count("errors", Errors); w.Count("warnings", Warnings); w.Ms("ms", Ms); w.Enum("outcome", Outcome);
    }
}

/// <summary>画面の要求 1 件（spec 08 §8.1.4 の <c>bridge</c>）。<see cref="Type"/> は登録された要求の種類（<c>qa.list</c> など）か <c>unknown</c>。内容は書かない。</summary>
public sealed record BridgeEvent(LogBridgeKind Kind, string Type, LogOutcome Outcome, LogCode? Code, long Ms) : LogEvent
{
    internal static readonly System.Text.RegularExpressions.Regex TypeForm = new(@"^[a-z][a-z0-9_.]{0,47}$", System.Text.RegularExpressions.RegexOptions.Compiled);
    public override string Ev => "bridge";
    public override LogLevel Level => Outcome == LogOutcome.Ok ? LogLevel.Info : LogLevel.Warn;
    public override void Fields(LogWriter w) { w.Enum("kind", Kind); w.Text("type", Type, TypeForm); w.Enum("outcome", Outcome); if (Code is { } c) w.Code("code", c); w.Ms("ms", Ms); }
}

public sealed record CheckRunEvent(IReadOnlyDictionary<string, long> Violations, long Ms) : LogEvent
{
    public override string Ev => "check.run";
    public override void Fields(LogWriter w) { w.RuleCounts("violations", Violations); w.Ms("ms", Ms); }
}

public sealed record SweepRunEvent(IReadOnlyDictionary<string, long> Findings, bool Reverse, long Ms) : LogEvent
{
    public override string Ev => "sweep.run";
    public override void Fields(LogWriter w) { w.RuleCounts("findings", Findings); w.Bool("reverse", Reverse); w.Ms("ms", Ms); }
}

public sealed record DiagEvent(IReadOnlyDictionary<string, bool> Ok) : LogEvent
{
    public override string Ev => "diag";
    public override void Fields(LogWriter w) { w.BoolMap("ok", Ok); }
}
