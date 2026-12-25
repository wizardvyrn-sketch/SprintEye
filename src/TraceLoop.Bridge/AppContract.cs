namespace TraceLoop.Bridge;

// 画面が呼ぶ要求の入出力の型（型の正本。TypeScript に生成される）。台帳・ソースの内容は、画面に出す必要のあるものだけを返す
// （ログには決して書かない。08 章 §8.1）。線の上の名前は camelCase。

public sealed record AnalysisInfo { public required string Level { get; init; } public required int Symbols { get; init; } public required string At { get; init; } }
public sealed record RootInfo { public required string Name { get; init; } public AnalysisInfo? Analysis { get; init; } }
public sealed record CountsInfo
{
    public required int Features { get; init; } public required int Tests { get; init; } public required int Changes { get; init; }
    public required int Discussions { get; init; } public required int OpenDiscussions { get; init; }
}
public sealed record AppInfoResult
{
    public required string Ledger { get; init; } public required string System { get; init; } public required int Schema { get; init; }
    public required string Version { get; init; } public required List<RootInfo> Roots { get; init; } public required CountsInfo Counts { get; init; }
}

// ---- 機能候補 ----
public sealed record CandidatesRequest { public string? Root { get; init; } public int? Min { get; init; } }
public sealed record EntryInfo { public required string Name { get; init; } public required string Kind { get; init; } }
public sealed record CandidateInfo
{
    public required string Key { get; init; } public required string Name { get; init; } public required string Type { get; init; } public required bool Split { get; init; }
    public required int Functions { get; init; } public required List<string> Files { get; init; } public required List<EntryInfo> Entries { get; init; }
    public required List<string> Members { get; init; } public string? AcceptedBy { get; init; } public string? CoveredBy { get; init; }
}
public sealed record CandidatesResult
{
    public required string Root { get; init; } public required int Total { get; init; } public required int Accepted { get; init; } public required string Level { get; init; }
    public required List<CandidateInfo> Items { get; init; }
}
public sealed record AcceptRequest { public required List<string> Keys { get; init; } public required string Name { get; init; } public string? Summary { get; init; } public string? Root { get; init; } }
public sealed record AcceptResult { public required string Id { get; init; } public required string Name { get; init; } public required int Entries { get; init; } }
public sealed record FeatureInfo
{
    public required string Id { get; init; } public required string Name { get; init; } public required string Status { get; init; } public string? Summary { get; init; }
    public required int Entries { get; init; } public required int Include { get; init; } public required int Exclude { get; init; } public required bool FromAnalysis { get; init; }
}
public sealed record FeatureListResult { public required List<FeatureInfo> Items { get; init; } }
public sealed record RenameRequest { public required string Id { get; init; } public required string Name { get; init; } }

// ---- 協議（未決一覧） ----
public sealed record AltInfo
{
    public required string Id { get; init; } public required string Letter { get; init; } public required string Summary { get; init; } public string? Pros { get; init; } public string? Cons { get; init; }
    public required string Outcome { get; init; } public string? RejectedReason { get; init; }
}
public sealed record DecisionInfo { public required string Alternative { get; init; } public required string By { get; init; } public required string At { get; init; } }
public sealed record RelatedInfo { public required string To { get; init; } public required string Kind { get; init; } public required string By { get; init; } public required string At { get; init; } public string? Note { get; init; } }
public sealed record QaItem
{
    public required string Id { get; init; } public required string Title { get; init; } public required string Status { get; init; }
    public string? Question { get; init; } public string? Answer { get; init; }
    public string? AskedBy { get; init; } public string? AskedAt { get; init; } public string? AnsweredBy { get; init; } public string? AnsweredAt { get; init; }
    public int? ElapsedDays { get; init; } public string? Parent { get; init; }
    public required List<AltInfo> Alternatives { get; init; } public DecisionInfo? Decision { get; init; }
    public required List<string> Refs { get; init; } public required List<string> Changes { get; init; } public required List<string> BlockingItems { get; init; }
    public string? NeedsReview { get; init; } public string? SourceFile { get; init; } public string? SourceSheet { get; init; }
    /// <summary>保留（いつまで・理由）・取り下げの理由・直近の状態変更の理由（追加回答なしで進める、など）。台帳の記載のまま返す。</summary>
    public required List<RelatedInfo> Related { get; init; }
    public required List<string> ReflectedBy { get; init; }
    public string? DeferredUntil { get; init; } public string? DeferredReason { get; init; } public string? WithdrawnReason { get; init; } public string? StatusNote { get; init; }
}
public sealed record QaListResult { public required List<QaItem> Items { get; init; } public required Dictionary<string, int> Counts { get; init; } }
public sealed record DecideRequest { public required string Id { get; init; } public required string Alt { get; init; } public string? By { get; init; } public string? At { get; init; } public string? Note { get; init; } }
public sealed record DecideResult { public required string Id { get; init; } public required string Alternative { get; init; } public required List<string> Repointed { get; init; } }
// 案の無い協議・決める前の扱い（0.57A）。回答・追加回答なし・保留・取り下げ・案の追加
public sealed record QaAnswerRequest { public required string Id { get; init; } public required string Answer { get; init; } public string? By { get; init; } public string? At { get; init; } }
public sealed record QaProceedRequest { public required string Id { get; init; } public string? Reason { get; init; } }
public sealed record QaDeferRequest { public required string Id { get; init; } public required string Reason { get; init; } public string? Until { get; init; } }
public sealed record QaWithdrawRequest { public required string Id { get; init; } public required string Reason { get; init; } }
public sealed record QaReopenRequest { public required string Id { get; init; } public required string Reason { get; init; } }
public sealed record QaAltAddRequest { public required string Id { get; init; } public required string Summary { get; init; } public string? Pros { get; init; } public string? Cons { get; init; } }
// 決定・回答の波及先と、関連する決定（段階 B）。何も書かない
public sealed record RippleRequest { public required string Id { get; init; } }
public sealed record RipplePairInfo
{
    public required string Subject { get; init; } public required string Source { get; init; } public required string Via { get; init; } public required string Feature { get; init; }
    public string? ViaFeature { get; init; } public required string SourceStatus { get; init; } public required string SourceOn { get; init; }
}
public sealed record RippleItemInfo { public required string Item { get; init; } public required string Cr { get; init; } public required string Via { get; init; } public required string Feature { get; init; } public string? ViaFeature { get; init; } public required string Status { get; init; } }
public sealed record RippleResult { public required string Id { get; init; } public required string Direction { get; init; } public required List<RipplePairInfo> Pairs { get; init; } public required List<RippleItemInfo> Items { get; init; } public required bool Analysed { get; init; } }
public sealed record QaRelateRequest { public required string Id { get; init; } public required string To { get; init; } public required string Kind { get; init; } public string? Note { get; init; } }
public sealed record QaAddRequest { public required string Title { get; init; } public string? Question { get; init; } public string? Parent { get; init; } public List<string>? Refs { get; init; } }
public sealed record QaReflectRequest { public required string Id { get; init; } public string? Cr { get; init; } public string? Summary { get; init; } }
public sealed record QaReflectResult { public required string Item { get; init; } public required string Cr { get; init; } }
public sealed record QaAddResult { public required string Id { get; init; } }
public sealed record QaStatusResult { public required string Id { get; init; } public required string Status { get; init; } }
public sealed record QaAltAddResult { public required string Id { get; init; } public required string Alt { get; init; } public required string Letter { get; init; } }
public sealed record QaReleaseRequest { public string? Q { get; init; } public string? Item { get; init; } }
public sealed record QaReleaseResult { public required List<string> Released { get; init; } }
public sealed record QaLinkRequest { public required string Cr { get; init; } public required string Q { get; init; } }
public sealed record QaWaitRequest { public required string Item { get; init; } public required string Q { get; init; } }
public sealed record DoneResult { public required bool Done { get; init; } }

// ---- 台帳の点検（trace sweep と同じ計算。何も書かない） ----
public sealed record SweepFindingInfo
{
    public required string Code { get; init; } public required string Label { get; init; } public required string Severity { get; init; }
    public required string Subject { get; init; } public string? Related { get; init; } public required string Message { get; init; } public string? Suggest { get; init; }
}
public sealed record SweepResult { public required List<SweepFindingInfo> Findings { get; init; } public required bool Analysed { get; init; } public required int Warnings { get; init; } public required int Infos { get; init; } }

// ---- 変更要求（紐づけの選択肢） ----
public sealed record CrItemInfo { public required string Id { get; init; } public required string Summary { get; init; } public required string Status { get; init; } public required string Kind { get; init; } public string? Method { get; init; } }
/// <summary>Blockers = 完了判定で閉じるのを止めているもの（開いている変更要求だけ。0 件なら閉じられる）。Closed* は閉じた変更要求の記録（0.78A）。</summary>
public sealed record CrInfo
{
    public required string Id { get; init; } public required string Title { get; init; } public required string Status { get; init; } public required List<CrItemInfo> Items { get; init; }
    public required List<string> Blockers { get; init; } public string? ClosedAt { get; init; } public required bool ClosedForced { get; init; } public string? ClosedNote { get; init; }
}
public sealed record CrListResult { public required List<CrInfo> Items { get; init; } }

// ---- 変更要求の画面の操作（0.77A、spec 05 §5.5.13）: アイテムの状態・確認済み・変更要求の開き直し ----
/// <summary>Action は "status"（To = 未着手・実装済み・テスト済み・対象外）か "verify"（Method = 実機・レビュー・その他・整理）。Ids は同じ変更要求のアイテム。</summary>
public sealed record ItemApplyRequest { public required string Action { get; init; } public required List<string> Ids { get; init; } public string? To { get; init; } public string? Method { get; init; } public string? Reason { get; init; } public string? Note { get; init; } }
public sealed record ItemApplyResult { public required int Count { get; init; } public required List<string> Ids { get; init; } }
public sealed record CrReopenRequest { public required string Id { get; init; } public required string Reason { get; init; } }
/// <summary>0.78A: Mode は "close"（完了判定を満たすとき）・"carry"（CarryTo = 持ち越し先の変更要求の ID か新しい題名）・"force"（Reason が必須）。</summary>
public sealed record CrCloseRequest { public required string Id { get; init; } public required string Mode { get; init; } public string? CarryTo { get; init; } public string? Reason { get; init; } }
public sealed record CrCloseResult { public required string Status { get; init; } public required bool Forced { get; init; } public string? Note { get; init; } }
public sealed record CrCancelRequest { public required string Id { get; init; } public required string Reason { get; init; } }

// ---- 振り分け（変更要求の「振り分け」タブ、0.80A、spec 05 §5.5.14）: trace screen / trace impact --cr と同じ計算 ----
public sealed record ScreenListRequest { public required string Cr { get; init; } }
/// <summary>候補 1 件。Decision / Item / Reason はこの実行での決定（無ければ未決）。Prev* は前の実行での最後の決定（印だけ。引き継がない）。</summary>
public sealed record ScreenCandidateInfo
{
    public required int Rank { get; init; } public required string Name { get; init; } public required string File { get; init; } public required double Score { get; init; }
    public required int Dist { get; init; } public required bool InBudget { get; init; } public required string Why { get; init; }
    public string? Decision { get; init; } public string? Item { get; init; } public string? Reason { get; init; }
    public string? Prev { get; init; } public string? PrevItem { get; init; } public long? PrevRun { get; init; }
}
/// <summary>最新の実行の候補（保存分すべて。予算の中かは InBudget）。Problem: <c>no_runs</c>（洗い出しがまだ）・<c>expired</c>（候補が索引に無い）。
/// Closed = 完了・中止（読むだけ）。CanRun = 記録した起点で洗い出しをやり直せる（開いていて起点がある）。Hint = 最初の洗い出しの CLI の案内（起点が無いとき）。</summary>
public sealed record ScreenListResult
{
    public required string Cr { get; init; } public required string Status { get; init; } public required bool Closed { get; init; } public required bool CanRun { get; init; } public string? Hint { get; init; }
    public long? Run { get; init; } public required int Runs { get; init; } public string? Problem { get; init; } public string? Level { get; init; }
    public required int Budget { get; init; } public required int Decided { get; init; } public required List<ScreenCandidateInfo> Candidates { get; init; }
    /// <summary>0.81A: 変更要求に記録した起点（次の「やり直す」が使う）。</summary>
    public required List<StartInfo> Starts { get; init; }
}
/// <summary>Decision は 対象・対象外・要調査。対象外は Reason が必須。対象は Kind（変更箇所・影響確認・追加テスト・文書更新。既定 変更箇所）と Summary（無ければ既定の文）で附番。</summary>
public sealed record ScreenDecideRequest
{
    public required string Cr { get; init; } public required long Run { get; init; } public required List<int> Ranks { get; init; } public required string Decision { get; init; }
    public string? Reason { get; init; } public string? Summary { get; init; } public string? Kind { get; init; }
}
public sealed record ScreenOutcomeInfo { public required int Rank { get; init; } public required string Decision { get; init; } public string? Item { get; init; } public required bool Replaced { get; init; } }
public sealed record ScreenDecideResult { public required List<ScreenOutcomeInfo> Outcomes { get; init; } }
/// <summary>0.81A: 起点 1 つ。Kind は 機能・キーワード・関数。Value は機能の ID・語・関数の記号。Label は表示名（機能の名前・関数の短い名前・語）。</summary>
public sealed record StartInfo { public required string Kind { get; init; } public required string Value { get; init; } public required string Label { get; init; } }
/// <summary>Starts を省くと記録した起点でやり直す。指定すると、その起点で洗い出し、変更要求の起点も置き換える [仮案-67]（関数は記録済みのものだけ）。</summary>
public sealed record ImpactRunRequest { public required string Cr { get; init; } public List<StartInfo>? Starts { get; init; } }
/// <summary>0.81A: 組み立て中の起点の合い具合（trace impact -k の「語ごとの合う関数」と同じ StartAdvisor）。</summary>
public sealed record ImpactHitsRequest { public required List<string> Words { get; init; } public required List<string> Features { get; init; } }
/// <summary>0.91A: 広すぎる語の代わりに使える語（型の名前）と、合う関数の件数。</summary>
public sealed record NarrowerWord { public required string Word { get; init; } public required int Total { get; init; } }
/// <summary>Narrower は広すぎる語（TooBroad）のときだけ中身がある。</summary>
public sealed record WordHitInfo { public required string Word { get; init; } public required int Total { get; init; } public required int Name { get; init; } public required int Body { get; init; } public required List<string> Samples { get; init; } public required bool TooBroad { get; init; } public required List<NarrowerWord> Narrower { get; init; } }
public sealed record FeatureHitInfo { public required string Id { get; init; } public required string Name { get; init; } public required int Functions { get; init; } }
/// <summary>TooBroadAt = 語が広すぎる件数（超えたら警告）、WarnAt = 起点の数の警告、RecommendedMax = 起点の数の目安の上限。</summary>
public sealed record ImpactHitsResult
{
    public required List<WordHitInfo> Words { get; init; } public required List<FeatureHitInfo> Features { get; init; }
    public required int TooBroadAt { get; init; } public required int WarnAt { get; init; } public required int RecommendedMax { get; init; }
}
public sealed record ImpactSuggestRequest { public required string Text { get; init; } }
/// <summary>依頼文からの提案（trace impact --suggest と同じ）。提案は自動で起点に入れない。Candidates = 依頼文の語の数、NoMatch / TooBroad = 合わなかった・広すぎた語の数。</summary>
public sealed record ImpactSuggestResult { public required List<WordHitInfo> Words { get; init; } public required int Candidates { get; init; } public required int NoMatch { get; init; } public required int TooBroad { get; init; } }
public sealed record ScreenUndoRequest { public required string Cr { get; init; } public required long Run { get; init; } public required List<int> Ranks { get; init; } }
public sealed record ScreenUndoResult { public required int Count { get; init; } }
public sealed record ImpactRunResult { public required long Run { get; init; } public required int Total { get; init; } public required int Budget { get; init; } public required int Stored { get; init; } public required string Level { get; init; } public required string Cochange { get; init; } }

// ---- 動作確認（変更要求の「動作確認」タブ、FN-14 の段 3）: trace verify check --cr と同じ計算 ----
public sealed record VerifyCrRequest { public required string Cr { get; init; } }
public sealed record VerifyFindingInfo { public required string Kind { get; init; } public string? Point { get; init; } public string? Scenario { get; init; } public required string Detail { get; init; } }
public sealed record VerifyProposalInfo { public required string Kind { get; init; } public required string Summary { get; init; } public required string Reason { get; init; } }
public sealed record VerifyStatsInfo
{
    public required int Units { get; init; } public required int Elements { get; init; } public required int ElementsLinked { get; init; }
    public required int Points { get; init; } public required int PointsLinked { get; init; } public required int Scenarios { get; init; } public required int Runs { get; init; }
}
/// <summary>照合の結果。Problem: <c>not_configured</c>（local.yml に索引が無い）・<c>no_targets</c>（「対象」に振り分けた関数が無い）。そのときほかは空。</summary>
public sealed record VerifyCrResult
{
    public required string Cr { get; init; } public string? Problem { get; init; } public string? Root { get; init; } public VerifyStatsInfo? Stats { get; init; }
    public required bool RunsConfigured { get; init; } public string? At { get; init; }
    public required List<string> Units { get; init; } public required int AffectedUnits { get; init; } public required int AffectedPoints { get; init; } public required int DirectPoints { get; init; }
    public required List<string> Plan { get; init; } public required List<string> ManualOnly { get; init; } public required List<string> RunsButNotObserve { get; init; } public required int Excess { get; init; }
    /// <summary>0.90A: 判断できない変更があるとき、代わりに流す全シナリオ（無ければ空）。</summary>
    public required List<string> Fallback { get; init; }
    public required List<VerifyFindingInfo> Findings { get; init; } public required List<VerifyProposalInfo> Proposals { get; init; } public string? Command { get; init; }
}
public sealed record VerifyAddedInfo { public required string Id { get; init; } public required string Kind { get; init; } public required string Summary { get; init; } }
public sealed record VerifyApplyResult { public required List<VerifyAddedInfo> Added { get; init; } }
