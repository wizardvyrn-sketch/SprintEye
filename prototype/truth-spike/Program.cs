// 検証プロト（使い捨て）: 「正解の機能拡張」の確認。
//   コミットの前後のソースを比べ、実際に変更した関数（正解）を、台帳の anchor と同じ考え方
//   （記号名 + 空白・コメントを除いたトークンのハッシュ、spec 03 §3.6.3 [仮案-07・08]）で求める。
//   起点（キーワード）から呼び出し関係をたどった「洗い出しの候補」が、正解をどれだけ含むか（網羅率）を、
//   距離の上限と共有関数の除外の組み合わせごとに測る。
// 使い方: dotnet run -c Release -- --parent <dir> --commit <dir> --starts kw1,kw2 [--json out.json]
//   <dir> は src/ を含むフォルダ（git archive で取り出したもの）。

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

Console.OutputEncoding = new System.Text.UTF8Encoding(false);   // ログ・回帰検査が UTF-8 で読む
var auto = false; string? parent = null, commit = null, startsArg = null, jsonOut = null, featuresOut = null, refsDir = null; var useXaml = false; var useComments = false;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--parent") parent = args[++i];
    else if (args[i] == "--commit") commit = args[++i];
    else if (args[i] == "--starts") startsArg = args[++i];
    else if (args[i] == "--json") jsonOut = args[++i];
    else if (args[i] == "--features") featuresOut = args[++i];
    else if (args[i] == "--refs") refsDir = args[++i];   // 追加の参照(WPF の参照アセンブリのフォルダなど)
    else if (args[i] == "--xaml") useXaml = true;
    else if (args[i] == "--starts-file") startsArg = File.ReadAllText(args[++i]).Trim();   // 起点の指定をファイルから（日本語の依頼文をコマンドラインに載せない）
    else if (args[i] == "--comments") useComments = true;                                 // R-13: 関数の本文にコメント（日本語の説明）も含めてキーワードを探す
    else if (args[i] == "--auto") auto = true;            // 参照・暗黙 using・NuGet・生成コードを csproj から再現する（input-spike の InputBuilder。--refs は使わない）        // XAML の Name とイベントのハンドラをデータの信号に足す
}
if (parent is null || commit is null || startsArg is null) { Console.Error.WriteLine("usage: --parent <dir> --commit <dir> --starts kw1,kw2 [--json out.json]"); return 2; }

Cfg.UseComments = useComments;
var P = Analyze(parent, refsDir, useXaml, auto);
var C = Analyze(commit, refsDir, useXaml, auto);

// ---- 正解: 変更・削除した関数（前の版にあったもの）と、追加した関数 ----
var modified = P.Methods.Keys.Where(k => C.Methods.TryGetValue(k, out var c) && c.Hash != P.Methods[k].Hash).OrderBy(k => k).ToList();
var removed = P.Methods.Keys.Where(k => !C.Methods.ContainsKey(k)).OrderBy(k => k).ToList();
var added = C.Methods.Keys.Where(k => !P.Methods.ContainsKey(k)).OrderBy(k => k).ToList();
var truth = modified.Concat(removed).ToHashSet();

Console.WriteLine($"前: {P.Methods.Count} 関数 / 後: {C.Methods.Count} 関数");
Console.WriteLine($"正解（前の版にあった関数の変更・削除）: 変更 {modified.Count} + 削除 {removed.Count} = {truth.Count}   追加 {added.Count}（前に無いので洗い出しの対象外）");
var truthFiles = truth.Select(k => Path.GetFileName(P.Methods[k].File)).Distinct().OrderBy(x => x).ToList();
Console.WriteLine($"正解のファイル {truthFiles.Count}: {string.Join(", ", truthFiles)}");

// ---- 起点（キーワードに合う関数。大文字小文字は区別しない）----
string[] kws;
if (startsArg.StartsWith("auto:"))
{
    // R-13: 依頼文（コミットメッセージ・利用者の依頼）から起点のキーワードを自動で取る。規則は固定（題材ごとに調整しない）:
    //   語 = 英数字の識別子（3 文字以上）、漢字・カタカナの連なり（2 文字以上）。ひらがなは助詞なので語にしない
    //   関数名（型名.関数名）または本文に合う関数が 1〜MaxHits 件の語だけ採る（多すぎる語は絞れないので捨てる）。語の数の上限 MaxWords（合う件数の少ない順）
    var text = startsArg[5..];
    var cand = Regex.Matches(text, @"[A-Za-z][A-Za-z0-9]{2,}|[\p{IsCJKUnifiedIdeographs}\p{IsKatakana}ー]{2,}").Select(m => m.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    var stop = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "feat", "fix", "docs", "build", "test", "chore", "refactor", "the", "and", "for", "with", "from", "into", "that", "this", "not", "are", "local", "cloud", "app", "core", "cli", "doc", "dev", "poc", "ci" };
    int MaxHits = int.TryParse(Environment.GetEnvironmentVariable("AUTO_MAXHITS"), out var mh) ? mh : 25, MaxWords = int.TryParse(Environment.GetEnvironmentVariable("AUTO_MAXWORDS"), out var mw) ? mw : 12;   // 感度の確認用の環境変数（既定は固定の規則）
    int Hits(string w) => P.Methods.Count(kv => Cfg.ShortName(kv.Key).Contains(w, StringComparison.OrdinalIgnoreCase) || kv.Value.Body.Contains(w.ToLowerInvariant()));
    var scored = cand.Where(w => !stop.Contains(w)).Select(w => (w, n: Hits(w))).Where(x => x.n >= 1 && x.n <= MaxHits).OrderBy(x => x.n).ThenBy(x => x.w, StringComparer.Ordinal).Take(MaxWords).ToList();
    Console.WriteLine($"自動の起点: 依頼文から語 {cand.Count} 個 → 採用 {scored.Count} 個（合う関数 1〜{MaxHits} 件の語。少ない順に最大 {MaxWords}）: {string.Join(" / ", scored.Select(x => $"{x.w}({x.n})"))}");
    kws = scored.Select(x => x.w).ToArray();
    if (kws.Length == 0) { Console.WriteLine("自動の起点: 採用できる語がない"); Console.WriteLine("AUTO_STARTS=0"); }
}
else kws = startsArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
var starts = P.Methods.Keys.Where(k => kws.Any(w => (startsArg.StartsWith("auto:") ? Cfg.ShortName(k) : k).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
Console.WriteLine($"起点（{string.Join(" / ", kws)}）: {starts.Count} 関数" + (starts.Count > 0 ? "  例: " + string.Join(", ", starts.Take(4).Select(Short)) : ""));

// ---- 候補: 起点から呼び出し関係をたどる（呼び出し元・呼び出し先の両方向 / 呼び出し先だけ）----
var callers = new Dictionary<string, HashSet<string>>();
foreach (var (from, es) in P.Edges) foreach (var e in es) (callers.TryGetValue(e.To, out var s) ? s : callers[e.To] = new()).Add(from);
int InDeg(string k) => callers.TryGetValue(k, out var s) ? s.Count : 0;

HashSet<string> Reach(IEnumerable<string> from, int depth, int hub, bool bothWays)
{
    var seen = new HashSet<string>(from);
    var frontier = new List<string>(seen);
    for (int d = 0; d < depth; d++)
    {
        var next = new List<string>();
        foreach (var m in frontier)
        {
            var ns = new List<string>();
            if (P.Edges.TryGetValue(m, out var es)) ns.AddRange(es.Select(e => e.To));
            if (bothWays && callers.TryGetValue(m, out var cs)) ns.AddRange(cs);
            foreach (var n in ns)
            {
                if (!P.Methods.ContainsKey(n) || seen.Contains(n)) continue;
                if (hub > 0 && InDeg(n) >= hub) continue;          // 共有関数は除外（候補に入れず、そこからはたどらない）
                seen.Add(n); next.Add(n);
            }
        }
        frontier = next;
    }
    return seen;
}

var rows = new List<object>();
Console.WriteLine();
Console.WriteLine("方向      共有関数除外   距離   候補数(全体比)    正解のうち候補に入った数   網羅率   ファイル網羅率");
foreach (var both in new[] { true, false })
    foreach (var hub in new[] { 0, 12, 8 })
        foreach (var depth in new[] { 1, 2, 3, 4 })
        {
            var cand = Reach(starts, depth, hub, both);
            var hit = truth.Count(cand.Contains);
            var candFiles = cand.Select(k => P.Methods[k].File).ToHashSet();
            var fileHit = truth.Select(k => P.Methods[k].File).Distinct().Count(candFiles.Contains);
            var tf = truth.Select(k => P.Methods[k].File).Distinct().Count();
            Console.WriteLine($"{(both ? "両方向" : "呼出先のみ"),-8}  {(hub == 0 ? "なし" : "被呼出≥" + hub),-10}   {depth,3}   {cand.Count,4} ({100.0 * cand.Count / P.Methods.Count,4:0}%)       {hit,3} / {truth.Count,-3}                  {100.0 * hit / Math.Max(1, truth.Count),5:0}%    {100.0 * fileHit / Math.Max(1, tf),5:0}%");
            rows.Add(new { both, hub, depth, cand = cand.Count, hit, truth = truth.Count, coverage = (double)hit / Math.Max(1, truth.Count) });
        }


// ---- 起点の広げ方: 関数名だけでなく、関数の本文（識別子・文字列）にもキーワードを探す（grep 的な起点）----
var starts2 = P.Methods.Keys.Where(k => starts.Contains(k) || kws.Any(w => P.Methods[k].Body.Contains(w.ToLowerInvariant()))).ToList();
Console.WriteLine();
Console.WriteLine($"起点を本文のキーワードまで広げた場合: 起点 {starts.Count} → {starts2.Count} 関数（全体の {100.0 * starts2.Count / P.Methods.Count:0}%）");
Console.WriteLine("距離   候補数(全体比)    正解のうち候補に入った数   網羅率   適合率(正解/候補)");
foreach (var depth in new[] { 0, 1, 2 })
{
    var cand = Reach(starts2, depth, 0, true);
    var hit = truth.Count(cand.Contains);
    Console.WriteLine($"{depth,3}   {cand.Count,4} ({100.0 * cand.Count / P.Methods.Count,4:0}%)       {hit,3} / {truth.Count,-3}                  {100.0 * hit / Math.Max(1, truth.Count),5:0}%    {100.0 * hit / Math.Max(1, cand.Count),5:0}%");
}

// ---- 順位づけ: 起点に近い順（同じ距離なら被呼び出しが少ない順）に並べ、上位 N 件に正解がどれだけ入るか ----
// 「候補は何件までなら振り分けられるか」（U-07-3）の目安。両方向・共有関数の除外なし・距離 4 まで。
var dist = new Dictionary<string, int>(); { var fr = new List<string>(); foreach (var s0 in starts) { dist[s0] = 0; fr.Add(s0); }
    for (int d = 1; d <= 4; d++) { var nx = new List<string>();
        foreach (var mth in fr) { var ns = new List<string>(); if (P.Edges.TryGetValue(mth, out var es0)) ns.AddRange(es0.Select(e => e.To)); if (callers.TryGetValue(mth, out var cs0)) ns.AddRange(cs0);
            foreach (var n in ns) if (P.Methods.ContainsKey(n) && !dist.ContainsKey(n)) { dist[n] = d; nx.Add(n); } }
        fr = nx; } }
var ranked = dist.Keys.OrderBy(k => dist[k]).ThenBy(InDeg).ThenBy(k => k).ToList();
Console.WriteLine();
Console.Write("順位づけ（近い順・被呼出の少ない順）で、上位 N 件に入った正解:  ");
foreach (var n in new[] { 20, 30, 40, 60, 80, 100 }) Console.Write($"N={n}: {ranked.Take(n).Count(truth.Contains)}/{truth.Count}   ");
Console.WriteLine();
Console.Write("  起点を除いた順位づけ:                                          ");
var rankedNoStart = ranked.Where(k => dist[k] > 0).ToList();
foreach (var n in new[] { 20, 30, 40, 60, 80, 100 }) Console.Write($"N={n}: {rankedNoStart.Take(n).Count(truth.Contains)}/{truth.Count}   ");
Console.WriteLine();
Console.WriteLine($"  起点自体が正解に入っている数: {starts.Count(truth.Contains)} / 起点 {starts.Count}");


// ---- 信号を足した順位づけ（どの信号が効くかを分けて測る）----
// 信号: kw = 関数名・本文のキーワード、graph = 起点からの距離（両方向）、near = 同じ型・同じファイル、
//       data = 起点の関数と共有するデータ（フィールド・プロパティ）と型（共有する関数が少ないほど強い）、hub = 被呼び出しが多い関数は減点
var nameHit = starts.ToHashSet();
var kwHit = starts2.ToHashSet();
var dist2 = new Dictionary<string, int>(); { var fr = new List<string>(); foreach (var s0 in starts2) { dist2[s0] = 0; fr.Add(s0); }
    for (int d = 1; d <= 3; d++) { var nx = new List<string>();
        foreach (var mth in fr) { var ns = new List<string>(); if (P.Edges.TryGetValue(mth, out var es0)) ns.AddRange(es0.Select(e => e.To)); if (callers.TryGetValue(mth, out var cs0)) ns.AddRange(cs0);
            foreach (var n in ns) if (P.Methods.ContainsKey(n) && !dist2.ContainsKey(n)) { dist2[n] = d; nx.Add(n); } }
        fr = nx; } }
var dfData = new Dictionary<string, int>(); var dfType = new Dictionary<string, int>();
foreach (var mm in P.Methods.Values) { foreach (var x in mm.Data) dfData[x] = dfData.GetValueOrDefault(x) + 1; foreach (var x in mm.Types) dfType[x] = dfType.GetValueOrDefault(x) + 1; }
var s0Types = starts2.Select(k => P.Methods[k].Type).ToHashSet(); var s0Files = starts2.Select(k => P.Methods[k].File).ToHashSet();
var s0Data = starts2.SelectMany(k => P.Methods[k].Data).ToHashSet(); var s0TypeRefs = starts2.SelectMany(k => P.Methods[k].Types).ToHashSet();

double Score(string k, bool kw, bool graph, bool near, bool data, bool hub)
{
    var m0 = P.Methods[k]; double sc = 0;
    if (kw) sc += nameHit.Contains(k) ? 10 : kwHit.Contains(k) ? 6 : 0;
    if (graph && dist2.TryGetValue(k, out var dd)) sc += dd == 0 ? 0 : 4.0 / dd;
    if (near) { if (s0Types.Contains(m0.Type)) sc += 2; if (s0Files.Contains(m0.File)) sc += 1; }
    if (data)
    {
        sc += Math.Min(6, m0.Data.Where(s0Data.Contains).Sum(x => 2.0 / Math.Sqrt(dfData[x])));
        sc += Math.Min(3, m0.Types.Where(s0TypeRefs.Contains).Sum(x => 1.0 / Math.Sqrt(dfType[x])));
    }
    if (hub && InDeg(k) >= 12) sc -= 3;
    return sc;
}
var variants = new (string Name, bool kw, bool graph, bool near, bool data, bool hub)[]
{
    ("kw のみ", true, false, false, false, false), ("graph のみ", false, true, false, false, false), ("kw + graph", true, true, false, false, false),
    ("+ near（同じ型・ファイル）", true, true, true, false, false), ("+ data（共有するデータ・型）", true, true, false, true, false),
    ("全部（+ hub 減点）", true, true, true, true, true),
};
Console.WriteLine();
Console.WriteLine($"信号を足した順位づけ（全体 {P.Methods.Count} 関数。上位 N 件に入った正解 / {truth.Count}）:");
Console.WriteLine($"  {"信号",-26} N=20    N=40    N=60    N=100   全体の20%({(int)(P.Methods.Count * 0.2)}件)    （同点は固定の並びで崩す）");
var scoreRows = new List<object>(); List<string>? lastRank = null;
foreach (var v in variants)
{
    // 同点は名前と無関係な固定の並び（ハッシュ）で崩す。名前順だと、正解が多い App.* が有利になってしまう
    var rk = P.Methods.Keys.OrderByDescending(k => Score(k, v.kw, v.graph, v.near, v.data, v.hub)).ThenBy(k => Hash(CSharpSyntaxTree.ParseText(k).GetRoot())).ToList();
    var pos = P.Methods.Keys.Count(k => Score(k, v.kw, v.graph, v.near, v.data, v.hub) > 0);
    int At(int n) => rk.Take(n).Count(truth.Contains);
    var n20 = (int)(P.Methods.Count * 0.2);
    Console.WriteLine($"  {v.Name,-26} {At(20),3}     {At(40),3}     {At(60),3}     {At(100),3}     {At(n20),3}  ({100.0 * At(n20) / Math.Max(1, truth.Count):0}%)   スコアが正の関数 {pos} 件");
    scoreRows.Add(new { v.Name, n20 = At(20), n40 = At(40), n60 = At(60), n100 = At(100), pct20 = At(n20), truth = truth.Count });
    lastRank = rk;
}
// 最後（全部）の上位 20% で、ファイル単位の網羅率と、入らなかった正解
{
    var top = lastRank!.Take((int)(P.Methods.Count * 0.2)).ToHashSet();
    var tf = truth.Select(k => P.Methods[k].File).Distinct().ToList();
    var cf = top.Select(k => P.Methods[k].File).ToHashSet();
    Console.WriteLine($"  全部・上位 20%: ファイル網羅 {tf.Count(cf.Contains)}/{tf.Count}（{100.0 * tf.Count(cf.Contains) / tf.Count:0}%）、入らなかった正解:");
    foreach (var k in truth.Where(k => !top.Contains(k))) Console.WriteLine($"     {Short(k)}  ({Path.GetFileName(P.Methods[k].File)}{(cf.Contains(P.Methods[k].File) ? "、ファイルは候補内" : "")})");
}

// 参考の 1 本（両方向・共有関数の除外なし・距離 3）で、入らなかった正解を示す
var ref3 = Reach(starts, 3, 0, true);
var missed = truth.Where(k => !ref3.Contains(k)).ToList();
Console.WriteLine();
Console.WriteLine($"両方向・除外なし・距離 3 で候補に入らなかった正解 {missed.Count} 件:");
foreach (var k in missed.Take(25)) Console.WriteLine($"  {Short(k)}  ({Path.GetFileName(P.Methods[k].File)})");
if (missed.Count > 25) Console.WriteLine($"  … 他 {missed.Count - 25} 件");

// 関数ごとの信号を書き出す（重みの調整・共変更・ファイル単位の集計は外の分析で行う）。関数名を含むのでリポジトリに入れない
// ---- R-14: 正解（変更・削除した関数）の分類。トークンの差（前後の多重集合の対称差 D）から機械的に決める ----
//   removed = 削除 / literal = D が文言・数値だけ / ripple = 小さな差（|D| ≤ 12）で、シグネチャを変えた関数（同名の削除と追加）の名前、または改名の新旧の名前を含み、制御構文を含まない（呼び出しの追従）
//   minor = 上のどれでもなく本体の類似度（Dice）が 0.9 以上 / core = それ以外（要望の核になりうる変更）
static string SimpleName(string key) { var h = key.Split('(')[0]; return h[(h.LastIndexOf('.') + 1)..].ToLowerInvariant(); }
var rmNames = removed.Select(SimpleName).ToHashSet(); var adNames = added.Select(SimpleName).ToHashSet();
var sigNames = rmNames.Intersect(adNames).ToHashSet();   // 同じ名前で削除と追加 = シグネチャの変更。呼び出しの追従が要る
var ctrl = new HashSet<string> { "if", "else", "for", "foreach", "while", "do", "switch", "case", "return", "throw", "try", "catch", "finally", "yield", "break", "continue", "goto", "?", "&&", "||" };
static bool IsLiteral(string t) => t.Length > 0 && (t[0] == '"' || t[0] == '\'' || char.IsDigit(t[0]) || t.StartsWith("$\"") || t.StartsWith("@\""));
static bool IsPunct(string t) => t.Length > 0 && !char.IsLetterOrDigit(t[0]) && t[0] != '_' && t[0] != '"' && t[0] != '\'' && t[0] != '$' && t[0] != '@';
var diffOf = new Dictionary<string, List<string>>();
string Classify(string k)
{
    if (!C.Methods.TryGetValue(k, out var c)) return "removed";
    var a = P.Methods[k].Toks.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
    var b = c.Toks.GroupBy(x => x).ToDictionary(g => g.Key, g => g.Count());
    var diff = new List<string>(); int common = 0;
    diffOf[k] = diff;
    foreach (var key2 in a.Keys.Union(b.Keys)) { a.TryGetValue(key2, out var na); b.TryGetValue(key2, out var nb); common += Math.Min(na, nb); for (int i = 0; i < Math.Abs(na - nb); i++) diff.Add(key2); }
    if (diff.Count > 0 && diff.All(t => IsLiteral(t) || IsPunct(t))) return diff.Any(IsLiteral) ? "literal" : "minor";
    // 呼び出しの追従: シグネチャを変えた関数（同名の削除と追加）の呼び出し、または改名（削除された名前が消え、追加された名前が現れる）。
    // 新しく追加された関数を呼ぶだけの変更は、機能の配線（要望そのもの）なので ripple にしない
    var renamed = diff.Any(t => rmNames.Contains(t) && !adNames.Contains(t)) && diff.Any(t => adNames.Contains(t) && !rmNames.Contains(t));
    if (diff.Count <= 12 && (diff.Any(sigNames.Contains) || renamed) && !diff.Any(ctrl.Contains)) return "ripple";
    var dice = 2.0 * common / Math.Max(1, P.Methods[k].Toks.Length + c.Toks.Length);
    return dice >= 0.9 ? "minor" : "core";
}
var classOf = truth.ToDictionary(k => k, Classify);
Console.WriteLine("正解の分類: " + string.Join(", ", classOf.Values.GroupBy(v => v).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}")));
var idxOf = P.Methods.Keys.Select((k, i) => (k, i)).ToDictionary(x => x.k, x => x.i);
if (featuresOut is not null)
    File.WriteAllText(featuresOut, JsonSerializer.Serialize(new
    {
        startFiles = s0Files.Select(f => Path.GetRelativePath(parent, f).Replace(Path.DirectorySeparatorChar, '/')).ToList(),
        methods = P.Methods.Select(kv => new
        {
            key = kv.Key, file = Path.GetRelativePath(parent, kv.Value.File).Replace(Path.DirectorySeparatorChar, '/'),
            truth = truth.Contains(kv.Key), entry = kv.Value.Entry, br = kv.Value.Branches, ifs = kv.Value.Ifs, toks = kv.Value.Toks.Length, cls = classOf.GetValueOrDefault(kv.Key), dtok = diffOf.TryGetValue(kv.Key, out var dd) ? dd.Take(24).ToList() : null, name = nameHit.Contains(kv.Key), body = kwHit.Contains(kv.Key),
            dist = dist2.TryGetValue(kv.Key, out var d3) ? d3 : -1,
            sameType = s0Types.Contains(kv.Value.Type), sameFile = s0Files.Contains(kv.Value.File),
            data = kv.Value.Data.Where(s0Data.Contains).Sum(x => 2.0 / Math.Sqrt(dfData[x])),
            types = kv.Value.Types.Where(s0TypeRefs.Contains).Sum(x => 1.0 / Math.Sqrt(dfType[x])),
            hub = InDeg(kv.Key) >= 12, wire = kv.Value.Wire,
            // R-12: 任意の起点の集合で信号を計算し直すための素材(型・ファイル・データ・型の集合)
            type = kv.Value.Type, dataSet = kv.Value.Data.ToList(), typeSet = kv.Value.Types.ToList(),
            // R-18: 起点の提案の素材（名前・本文の識別子と文字列・コメント）。関数名・文言を含むのでリポジトリに入れない
            @short = Cfg.ShortName(kv.Key), ident = kv.Value.Toks.Where(t => t.Length > 1 && (char.IsLetter(t[0]) || t[0] == '_' || t[0] == '"' || t[0] == '$' || t[0] == '@')).Distinct().ToList(), cmt = kv.Value.Cmt,
        }).ToList(),
        edges = P.Edges.SelectMany(kv => kv.Value.Select(e => new[] { idxOf.GetValueOrDefault(kv.Key, -1), idxOf.GetValueOrDefault(e.To, -1) })).Where(a => a[0] >= 0 && a[1] >= 0).ToList(),
    }, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));

if (jsonOut is not null)
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(new { methodsBefore = P.Methods.Count, methodsAfter = C.Methods.Count, modified, removed, added, starts, rows, missed },
        new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
return 0;

static string Short(string key) => Regex.Replace(key, @"FocusCoach\.", "");

static Model Analyze(string dir, string? refsDir, bool useXaml, bool auto)
{
    static bool IsBuildDir(string p) => p.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Any(s => s is "bin" or "obj" or ".git" or "node_modules");
    var files = Directory.EnumerateFiles(dir, "*.cs", SearchOption.AllDirectories).Where(f => !IsBuildDir(f)).ToList();
    var trees = files.Select(f => CSharpSyntaxTree.ParseText(File.ReadAllText(f), path: f)).ToList();
    var csprojs = Directory.EnumerateFiles(dir, "*.csproj", SearchOption.AllDirectories).Where(f => !IsBuildDir(f)).ToList();
    if (csprojs.Any(f => Regex.IsMatch(File.ReadAllText(f), @"<ImplicitUsings>\s*enable\s*</ImplicitUsings>", RegexOptions.IgnoreCase)))
        trees.Add(CSharpSyntaxTree.ParseText(string.Join("\n", new[] { "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks" }.Select(n => $"global using global::{n};")), path: "<implicit-usings>"));
    var tpa = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
    var refs = tpa.Where(p => refsDir is null || !Path.GetFileName(p).StartsWith("System.Private")).Concat(refsDir is null ? Array.Empty<string>() : Directory.GetFiles(refsDir, "*.dll"));
    var comp = CSharpCompilation.Create("t", trees, refs.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    // 自動の再現: プロジェクトごとに Compilation を作り、(構文木, その Compilation) の組で処理する
    var units = trees.Select(t => (tree: t, comp)).ToList();
    if (auto)
    {
        var built = InputSpike.InputBuilder.BuildAll(dir, new InputSpike.Config("auto", InputSpike.RefMode.Packs, InputSpike.PkgMode.Cache, Environment.GetEnvironmentVariable("AUTO_GEN") == "none" ? InputSpike.GenMode.None : InputSpike.GenMode.Xaml, true));
        units = built.SelectMany(b => b.UserTrees.Select(t => (tree: t, comp: b.Compilation))).ToList();
        trees = units.Select(u => u.tree).ToList();
    }

    // XAML: x:Name は生成コードのフィールドなのでソースだけの解析では解決できない。名前と、要素に付いたハンドラを読む
    var xamlNames = new HashSet<string>(); var handlerNames = new Dictionary<string, HashSet<string>>();
    if (useXaml)
        foreach (var f in Directory.EnumerateFiles(dir, "*.xaml", SearchOption.AllDirectories).Where(f => !IsBuildDir(f)))
            foreach (Match el in Regex.Matches(File.ReadAllText(f), @"<[A-Za-z][^<>]*>"))
            {
                var nm = Regex.Match(el.Value, @"\b(?:x:)?Name=""(\w+)""").Groups[1].Value;
                if (nm != "") xamlNames.Add(nm);
                foreach (Match a in Regex.Matches(el.Value, @"\b\w+=""([A-Za-z_]\w*_\w+|On[A-Z]\w*)"""))
                    (handlerNames.TryGetValue(a.Groups[1].Value, out var hs) ? hs : handlerNames[a.Groups[1].Value] = new()).Add(nm != "" ? nm : "(window)");
            }

    var m = new Dictionary<string, Method>();
    foreach (var (tree, ucomp) in units)
    {
        var model = ucomp.GetSemanticModel(tree);
        foreach (var node in tree.GetRoot().DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
            if (model.GetDeclaredSymbol(node) is IMethodSymbol sym)
                {
                var own = sym.ContainingType?.OriginalDefinition.ToDisplayString() ?? "";
                var data = new HashSet<string>(); var types = new HashSet<string>();
                foreach (var id in node.DescendantNodes().OfType<IdentifierNameSyntax>())
                    switch (model.GetSymbolInfo(id).Symbol)
                    {
                        case IFieldSymbol f when f.DeclaringSyntaxReferences.Length > 0 && !f.IsConst: data.Add(f.OriginalDefinition.ToDisplayString()); break;
                        case IPropertySymbol pr when pr.DeclaringSyntaxReferences.Length > 0: data.Add(pr.OriginalDefinition.ToDisplayString()); break;
                        case INamedTypeSymbol t when t.DeclaringSyntaxReferences.Length > 0: var tn = t.OriginalDefinition.ToDisplayString(); if (tn != own) types.Add(tn); break;
                    }
                foreach (var id in node.DescendantNodes().OfType<IdentifierNameSyntax>())
                    if (xamlNames.Contains(id.Identifier.Text)) data.Add("xaml:" + id.Identifier.Text);
                if (handlerNames.TryGetValue(sym.Name, out var els)) foreach (var e in els) if (e != "(window)") data.Add("xaml:" + e);
                // 配線の規則（題材の名前に依存させない）: フレームワークの基底の上書き（OnStartup など）、main、イベント購読が 3 つ以上
                var subs = node.DescendantNodes().OfType<AssignmentExpressionSyntax>().Count(a => a.IsKind(SyntaxKind.AddAssignmentExpression) && model.GetSymbolInfo(a.Left).Symbol is IEventSymbol);
                var wire = (sym.IsOverride && sym.OverriddenMethod is { DeclaringSyntaxReferences.Length: 0 } or null && (sym.Name.StartsWith("On") || sym.Name == "ExecuteAsync")) || sym.Name == "Main" || subs >= 3;
                m[sym.ToDisplayString()] = new Method(tree.FilePath, Hash(node), (string.Join(' ', node.DescendantTokens().Select(t => t.Text)) + (Cfg.UseComments ? " " + string.Join(' ', node.DescendantTrivia().Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia) || t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)).Select(t => t.ToString())) : "")).ToLowerInvariant(), own, data, types, wire, node.DescendantTokens().Select(t => t.Text.ToLowerInvariant()).ToArray(),
                    handlerNames.ContainsKey(sym.Name) || wire,   // R-15: 入口（XAML のイベントハンドラ、配線の規則に合うもの）
                    node.DescendantNodes().Count(n => n is IfStatementSyntax or SwitchSectionSyntax or SwitchExpressionArmSyntax or WhileStatementSyntax or ForStatementSyntax or ForEachStatementSyntax or DoStatementSyntax or CatchClauseSyntax or ConditionalExpressionSyntax || (n is BinaryExpressionSyntax be && be.IsKind(SyntaxKind.CoalesceExpression))),
                    node.DescendantNodes().Count(n => n is IfStatementSyntax),
                    // R-18: 起点の提案の素材。コメント（日本語の説明）は Body とは別に持つ（--comments なしでも書き出す）
                    string.Join(' ', node.DescendantTrivia().Where(t => t.IsKind(SyntaxKind.SingleLineCommentTrivia) || t.IsKind(SyntaxKind.MultiLineCommentTrivia) || t.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || t.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia)).Select(t => t.ToString())));
            }
    }
    var edges = new Dictionary<string, List<Edge>>();
    foreach (var (tree, ucomp) in units)
    {
        var model = ucomp.GetSemanticModel(tree);
        foreach (var decl in tree.GetRoot().DescendantNodes().Where(n => n is MethodDeclarationSyntax or ConstructorDeclarationSyntax))
        {
            if (model.GetDeclaredSymbol(decl) is not IMethodSymbol owner) continue;
            var from = owner.ToDisplayString();
            void Add(string to) { if (to != from) (edges.TryGetValue(from, out var l) ? l : edges[from] = new()).Add(new Edge(to)); }
            void Resolve(SyntaxNode call)
            {
                var info = model.GetSymbolInfo(call);
                var syms = info.Symbol is not null ? new[] { info.Symbol } : info.CandidateSymbols.ToArray();
                foreach (var s in syms.OfType<IMethodSymbol>())
                {
                    var k = s.OriginalDefinition.ToDisplayString();
                    if (m.ContainsKey(k)) Add(k);
                }
            }
            foreach (var inv in decl.DescendantNodes().OfType<InvocationExpressionSyntax>()) Resolve(inv);
            foreach (var oc in decl.DescendantNodes().OfType<BaseObjectCreationExpressionSyntax>()) Resolve(oc);
            // イベント購読のハンドラ（x.Event += Handler）も、購読した側からの辺にする
            foreach (var asg in decl.DescendantNodes().OfType<AssignmentExpressionSyntax>().Where(a => a.IsKind(SyntaxKind.AddAssignmentExpression)))
            {
                var rhs = model.GetSymbolInfo(asg.Right);
                var t = rhs.Symbol as IMethodSymbol ?? rhs.CandidateSymbols.OfType<IMethodSymbol>().FirstOrDefault();
                if (t is not null && m.ContainsKey(t.OriginalDefinition.ToDisplayString())) Add(t.OriginalDefinition.ToDisplayString());
            }
        }
    }
    return new Model(m, edges);
}

// 空白・コメントを除いたトークン列のハッシュ（spec 03 §3.6.3 の v1 の考え方。SHA-256 の先頭 12 桁）
static string Hash(SyntaxNode n) =>
    Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\u0001", n.DescendantTokens().Select(t => t.Text))))).ToLowerInvariant()[..12];

record Method(string File, string Hash, string Body, string Type, HashSet<string> Data, HashSet<string> Types, bool Wire, string[] Toks, bool Entry, int Branches, int Ifs, string Cmt);
record Edge(string To);
record Model(Dictionary<string, Method> Methods, Dictionary<string, List<Edge>> Edges);

static class Cfg
{
    public static bool UseComments;
    public static string ShortName(string key) { var k = key.Split('(')[0].Split('.'); return string.Join('.', k.TakeLast(2)); }
}
