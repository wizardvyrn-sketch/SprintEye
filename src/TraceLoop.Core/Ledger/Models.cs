using TraceLoop.Core.Yaml;

namespace TraceLoop.Core.Ledger;

// 台帳の記録（spec 03 §3.6、docs/spec/schema/ledger.schema.json）。YAML のキーは英語、値は日本語（列挙型と Jp 属性で対応）。
// 子（開発アイテム・案）は親のファイルに内包する。解析が出したままのつながり・候補は YAML に書かず SQLite に置く（このファイルには出てこない）。

public sealed record Stamp(string By, string At);

public sealed record Anchor
{
    public required string Root { get; init; }
    public required string File { get; init; }
    public AnchorKind? Kind { get; init; }
    public string? Symbol { get; init; }
    public string? Hash { get; init; }
    public string? Rev { get; init; }
    public string? Locator { get; init; }
}

public sealed record DocumentRef(string Root, string File, string? Section);

public sealed record HistoryEntry
{
    public required string At { get; init; }
    public required string By { get; init; }
    public required string Field { get; init; }
    public string? From { get; init; }
    public string? To { get; init; }
    public required HistoryCause Cause { get; init; }
    public string? Ref { get; init; }
    public string? Reason { get; init; }
}

public sealed record DataTarget(DataKind Kind, string Name);

public sealed record Relation
{
    public required RelationType Type { get; init; }
    public string? To { get; init; }
    public DataTarget? ToData { get; init; }
    public required Certainty Certainty { get; init; }
    public string? Basis { get; init; }
    public Stamp? Decided { get; init; }
}

/// <summary>全記録に共通の項目（spec 03 §3.6.2）。</summary>
public abstract record Entity
{
    public required string Id { get; init; }
    public IReadOnlyList<string> FormerIds { get; init; } = [];
    public Stamp? Created { get; init; }
    public Stamp? Updated { get; init; }
    public IReadOnlyList<HistoryEntry> History { get; init; } = [];
    public string? Notes { get; init; }
    /// <summary>取り込みファイル（<c>trace import</c>）での名前（key）。同じ key の再取り込みを重複させないための印（spec 04 §4.7）。</summary>
    public string? ImportKey { get; init; }
}

// ---- 機能 F ----
public sealed record Origin(OriginKind Kind, string? Run, string? Note);
public sealed record ScopeEntry(Anchor Anchor, EntryKind Kind, Certainty? Certainty);
public sealed record Scope(IReadOnlyList<ScopeEntry> Entries, IReadOnlyList<Anchor> Include, IReadOnlyList<Anchor> Exclude);
public sealed record DocInfo(DocState State, IReadOnlyList<DocumentRef> Refs);

public sealed record Feature : Entity
{
    public required string Name { get; init; }
    public string? Summary { get; init; }
    public required RecordStatus Status { get; init; }
    public string? MergedInto { get; init; }
    public string? RetiredReason { get; init; }
    public Origin? Origin { get; init; }
    public Scope? Scope { get; init; }
    public DocInfo? Doc { get; init; }
    public IReadOnlyList<Relation> Relations { get; init; } = [];
}

// ---- 検査事項 T ----
public sealed record ExistingTest(Anchor Anchor, Certainty Certainty, MatchedBy? MatchedBy);
public sealed record Verification(string By, string At, VerifyMethod Method, VerifyResult Result, string? Note);

public sealed record TestItem : Entity
{
    public required string Feature { get; init; }
    public required Aspect Aspect { get; init; }
    public required string Statement { get; init; }
    public Anchor? Basis { get; init; }
    public required RecordStatus Status { get; init; }
    public string? MergedInto { get; init; }
    public string? RetiredReason { get; init; }
    public IReadOnlyList<ExistingTest> ExistingTests { get; init; } = [];
    public IReadOnlyList<Verification> Verifications { get; init; } = [];
}

// ---- 変更要求 C（開発アイテム・洗い出しの記録を内包） ----
public sealed record StartSpec(StartKind Kind, string? Feature, string? Keyword, Anchor? Anchor);
public sealed record SourceVersion(string Root, Vcs Vcs, string? Rev, bool? Dirty, string Tree);
public sealed record AnalyzerInfo(string Id, string Version, string? Engine);
public sealed record RulesInfo(string Profile, string Params);
public sealed record InputInfo(InputLevel Level, long Calls, long UnresolvedCalls, IReadOnlyList<string> Missing);
public sealed record ResultInfo(long Candidates, long Shown, string Digest);

public sealed record AnalysisRun
{
    public required long Run { get; init; }
    public required string At { get; init; }
    public required string By { get; init; }
    public IReadOnlyList<YNode> Starts { get; init; } = [];   // 起点の写し（形は変更要求の starts と同じだが、スキーマは自由。そのまま保持する）
    public required SourceVersion Source { get; init; }
    public required AnalyzerInfo Analyzer { get; init; }
    public required RulesInfo Rules { get; init; }
    public required InputInfo Input { get; init; }
    public required ResultInfo Result { get; init; }
}

public sealed record ScreeningTarget(string? Feature, string? Test, Anchor? Anchor, DocumentRef? Document);

public sealed record Screening
{
    public required ScreeningTarget Target { get; init; }
    public long? Run { get; init; }
    public long? Distance { get; init; }
    public string? Why { get; init; }
    public required Decision Decision { get; init; }
    public string? Reason { get; init; }
    public string? Item { get; init; }
    public required Stamp Decided { get; init; }
}

public sealed record Evidence(EvidenceKind Kind, string? Root, string? Rev, string? Ref, string At);
public sealed record Verified(string By, string At, VerifyMethod Method, string? Note);

public sealed record DevItem : Entity
{
    public required ItemKind Kind { get; init; }
    public required string Summary { get; init; }
    public string? Function { get; init; }
    public Anchor? Anchor { get; init; }
    public string? Test { get; init; }
    public DocumentRef? Document { get; init; }
    public required ItemStatus Status { get; init; }
    public IReadOnlyList<string> WaitingFor { get; init; } = [];
    public string? DecidedBy { get; init; }
    public string? Reason { get; init; }
    public IReadOnlyList<Evidence> Evidence { get; init; } = [];
    public Verified? Verified { get; init; }
}

public sealed record Closed(string By, string At, bool? Forced, string? Reason);

public sealed record ChangeRequest : Entity
{
    public required string Title { get; init; }
    public string? Background { get; init; }
    public required CrStatus Status { get; init; }
    public IReadOnlyList<StartSpec> Starts { get; init; } = [];
    public IReadOnlyList<string> Questions { get; init; } = [];
    public IReadOnlyList<string> ExternalRefs { get; init; } = [];
    public IReadOnlyList<AnalysisRun> AnalysisRuns { get; init; } = [];
    public IReadOnlyList<Screening> Screening { get; init; } = [];
    public IReadOnlyList<DevItem> Items { get; init; } = [];
    public Closed? Closed { get; init; }
}

// ---- 協議事項 Q（案を内包） ----
public sealed record PersonAt(string? By, string? At);
public sealed record QSource(QSourceKind Kind, string? File, string? Sheet, long? Row, string? No, string? Hash);
public sealed record Alternative
{
    public required string Id { get; init; }
    public required string Summary { get; init; }
    public string? Pros { get; init; }
    public string? Cons { get; init; }
    public string? ProposedBy { get; init; }
    public string? ProposedAt { get; init; }
    public Outcome? Outcome { get; init; }
    public string? RejectedReason { get; init; }
}
public sealed record QDecision(string Alternative, string By, string At, string? Note);
public sealed record Deferred(string? Until, string? Reason);
public sealed record QRef(string To, Certainty Certainty, RefBasis? Basis);
/// <summary>協議 Q から、別の協議 Q・機能 F への「関連」。人が見て決めた結果（<see cref="RelatedKind"/>）。<c>At</c> より後に相手の決定が出たら、もう一度確認を促す。</summary>
public sealed record QRelated(string To, RelatedKind Kind, string By, string At, string? Note);
public sealed record NeedsReview(string Reason, string At);

public sealed record Discussion : Entity
{
    public required string Title { get; init; }
    public string? Question { get; init; }
    public PersonAt? Asked { get; init; }
    public string? Answer { get; init; }
    public PersonAt? Answered { get; init; }
    public required QStatus Status { get; init; }
    public string? Parent { get; init; }
    public QSource? Source { get; init; }
    public IReadOnlyList<Alternative> Alternatives { get; init; } = [];
    public QDecision? Decision { get; init; }
    public Deferred? Deferred { get; init; }
    public string? WithdrawnReason { get; init; }
    public IReadOnlyList<QRef> Refs { get; init; } = [];
    public IReadOnlyList<QRelated> Related { get; init; } = [];
    public NeedsReview? NeedsReview { get; init; }
}

// ---- 設定・採番 ----
public sealed record RootConfig(string Name, Vcs Scm, IReadOnlyList<Lang> Lang, IReadOnlyList<string> Exclude, string? Path);

public sealed record LedgerConfig
{
    public required long Schema { get; init; }
    public required string System { get; init; }
    public LedgerMode Mode { get; init; } = LedgerMode.Solo;
    public required IReadOnlyList<RootConfig> Roots { get; init; }
    public IReadOnlyDictionary<string, string> Prefixes { get; init; } = new Dictionary<string, string>();
}

public sealed record LocalConfig(string? UserName, IReadOnlyDictionary<string, string> Roots, VerifyStateScope? StateScope = null);

/// <summary>0.67A（FN-14 の段 2）: StateScope との照合の、この PC での場所（local.yml の <c>verify.statescope</c>）。索引・実行の記録はこの PC のファイルなので local.yml に置く。</summary>
/// <param name="Index">定義の索引（statescope export --index の JSON）。</param>
/// <param name="Runs">実行の記録のフォルダ（runs/）。</param>
/// <param name="Root">照らす root の名前（省略時は解析結果のある最初の root）。</param>
/// <param name="Harness">0.69A（道具モード）: 照合の対象のソースが試験する側の道具（StateScope 自身）のとき、道具のプロジェクトのフォルダ（root からの相対）。</param>
public sealed record VerifyStateScope(string? Index, string? Runs, string? Root, IReadOnlyList<string>? Harness = null)
{
    public bool Equals(VerifyStateScope? o) => o is not null && Index == o.Index && Runs == o.Runs && Root == o.Root && (Harness ?? []).SequenceEqual(o.Harness ?? []);
    public override int GetHashCode() => HashCode.Combine(Index, Runs, Root);
}

public sealed record Seq(IReadOnlyDictionary<string, IReadOnlyDictionary<string, long>> Counters, IReadOnlyDictionary<string, string> TempIds);
