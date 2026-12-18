namespace TraceLoop.Bridge;

// システムマップ（spec 05 §5.5）の要求・応答の型。地図 1 枚分を 1 回の要求で返す。値は導出値（台帳に保存しない）。位置は画面で計算する（保存しない。U-05-6）。

public sealed record MapRequest { public string? Root { get; init; } }

/// <summary>外周リングの 1 区画。state: ok（満たす）・partial（一部）・gap（抜け）・unlinked（未連携＝まだ元になる機能が無い）。</summary>
public sealed record MapRing { public required string Key { get; init; } public required string Label { get; init; } public required string State { get; init; } }

public sealed record MapFeature
{
    public required string Id { get; init; } public required string Name { get; init; } public required string Status { get; init; }
    public required int Functions { get; init; } public required int Entries { get; init; }
    public required int Items { get; init; } public required int OpenItems { get; init; }
    public required int Talks { get; init; } public required int OpenTalks { get; init; }
    public required string Health { get; init; }          // 良好・要確認・要対応（最も悪い区画。v0 の規則は MapBuilder）
    public required List<MapRing> Ring { get; init; }
    public string? PrimaryData { get; init; }             // 主に触るデータ（書く 3・読む 2 × 確実 2・推定 1 の重みが最大）
    public required int Layer { get; init; }              // 機能の層（呼ばれない機能 = 0。呼び出し元の層 + 1）
    public List<MapScopeNote> ScopeNotes { get; init; } = [];   // 関数に当たらない含める指定・入口と、その理由（最大 10 件。当たる指定は出さない）。関数 0 件なら必ず 1 件以上
    public int ScopeMore { get; init; }                   // 上に出しきれなかった件数
    public bool ScopeNotAnalysed { get; init; }           // 範囲の全部が C# 以外（解析の対象外）。「抜け」ではない
}
/// <summary>範囲の指定 1 件が関数に当たらない理由。reason: notAnalysed（C# 以外）・missing（ディスクに無い）・noHit（解析に該当が無い）・excluded（含める指定は当たるが、この「除く」指定で全部外れた）。</summary>
public sealed record MapScopeNote { public required string Label { get; init; } public required string Reason { get; init; } }
public sealed record MapData { public required string Id { get; init; } public required string Name { get; init; } public required string Kind { get; init; } public required int Readers { get; init; } public required int Writers { get; init; } }
public sealed record MapEdge { public required string Feature { get; init; } public required string Data { get; init; } public required string Access { get; init; } public required int Weight { get; init; } public required string Certainty { get; init; } }
public sealed record MapItem { public required string Id { get; init; } public required string Cr { get; init; } public required string Summary { get; init; } public required string Status { get; init; } public required string Kind { get; init; } public string? Feature { get; init; } }
public sealed record MapTalk
{
    public required string Id { get; init; } public required string Title { get; init; } public required string Status { get; init; }
    public required List<string> Features { get; init; } public required List<string> Blocks { get; init; } public int? Elapsed { get; init; }
}
/// <summary>Cleaned = Done のうち、確認方法が「整理」（動作は確認していない）のもの。</summary>
public sealed record MapCr { public required string Id { get; init; } public required string Title { get; init; } public required string Status { get; init; } public required int Done { get; init; } public required int Total { get; init; } public int Cleaned { get; init; } }

public sealed record MapResult
{
    public required string System { get; init; } public required bool HasAnalysis { get; init; } public string? Root { get; init; } public string? Level { get; init; }
    public required List<MapFeature> Features { get; init; } public required List<MapData> Data { get; init; } public required List<MapEdge> Edges { get; init; }
    public required List<MapItem> Items { get; init; } public required List<MapTalk> Talks { get; init; } public required List<MapCr> Crs { get; init; }
    public required int DataTotal { get; init; }
}
