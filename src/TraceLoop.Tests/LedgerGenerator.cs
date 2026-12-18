using TraceLoop.Core.Ledger;
using TraceLoop.Core.Yaml;

namespace TraceLoop.Tests;

/// <summary>
/// 規模の測定用に、実際の台帳に近い形（機能・検査事項・変更要求とその開発アイテム・協議事項と案、つながり）の合成の台帳を作る。
/// 内容は架空で、型付きのモデルから書くので検査（check）に通る。件数の割合は、FocusCoach の想定（検査事項が多く、機能の約 5 倍）に合わせた。
/// </summary>
static class LedgerGenerator
{
    const string At = "2026-11-05T16:00:00+09:00";

    /// <summary>約 <paramref name="files"/> 個の YAML ファイルの台帳を作る。返すのは実際に作ったファイルの数。</summary>
    public static int Generate(string dir, int files)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "ledger.yml"), "schema: 1\nsystem: \"Scale\"\nmode: \"単独\"\nroots:\n  - name: \"app\"\n    scm: \"git\"\n    lang: [\"csharp\"]\n");
        // 割合: F 10%・T 45%・C 15%・Q 30%（C は開発アイテム 4 件、Q は案 3 件を内包）
        int nF = Math.Max(1, files / 10), nT = files * 45 / 100, nC = files * 15 / 100, nQ = Math.Max(1, files - nF - nT - nC);
        var stamp = new Stamp("gen", At);
        int written = 1;
        void Put(string rel, YNode node)
        {
            var path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, YamlCodec.Write(node));
            written++;
        }
        string F(int i) => $"F2611_{i:D5}";
        string T(int i) => $"T2611_{i:D5}";
        string C(int i) => $"C2611_{i:D5}";
        string Q(int i) => $"Q2611_{i:D5}";
        for (int i = 1; i <= nF; i++)
            Put($"features/{F(i)}.yml", LedgerCodec.Write(new Feature { Id = F(i), Name = $"機能 {i} の再開カード表示", Summary = "合成データの機能の説明。入口から届く範囲のまとまり", Status = RecordStatus.Active, Created = stamp,
                Relations = i > 1 ? [new Relation { Type = RelationType.Related, To = F(i - 1), Certainty = Certainty.Manual }] : [] }));
        for (int i = 1; i <= nT; i++)
            Put($"tests/{T(i)}.yml", LedgerCodec.Write(new TestItem { Id = T(i), Feature = F((i - 1) % nF + 1), Aspect = Aspect.Branch, Statement = $"検査事項 {i}: 条件が真のときに期待の表示になる", Status = RecordStatus.Active, Created = stamp }));
        for (int i = 1; i <= nQ; i++)
        {
            var alts = Enumerable.Range(0, 3).Select(k => new Alternative { Id = $"{Q(i)}-{(char)('A' + k)}", Summary = $"案 {k}: 合成の案の説明", Pros = "利点の文章", Cons = "欠点の文章" }).ToList();
            Put($"discussions/{Q(i)}.yml", LedgerCodec.Write(new Discussion { Id = Q(i), Title = $"協議 {i}: 一時停止のときの入力を必須にするか", Question = "合成の質問の本文。選択肢のどれにするか", Status = QStatus.Proposed, Created = stamp, Alternatives = alts }));
        }
        for (int i = 1; i <= nC; i++)
        {
            var items = Enumerable.Range(1, 4).Select(k => new DevItem
            {
                Id = $"{C(i)}-{k:D2}", Kind = ItemKind.Change, Summary = $"開発アイテム {i}-{k}: 表示の変更", Function = F((i + k) % nF + 1), Test = k == 2 ? T((i % nT) + 1) : null,
                Status = k == 3 ? ItemStatus.Waiting : ItemStatus.NotStarted, WaitingFor = k == 3 ? [Q((i % nQ) + 1)] : [], Created = stamp,
            }).ToList();
            Put($"changes/{C(i)}.yml", LedgerCodec.Write(new ChangeRequest { Id = C(i), Title = $"変更要求 {i}: 表示の見直し", Status = CrStatus.InProgress, Created = stamp,
                Starts = [new StartSpec(StartKind.Feature, F(i % nF + 1), null, null)], Questions = [Q(i % nQ + 1)], Items = items }));
        }
        var counters = new Dictionary<string, IReadOnlyDictionary<string, long>>
        {
            ["F"] = new Dictionary<string, long> { ["2611"] = nF }, ["T"] = new Dictionary<string, long> { ["2611"] = nT },
            ["C"] = new Dictionary<string, long> { ["2611"] = nC }, ["Q"] = new Dictionary<string, long> { ["2611"] = nQ },
        };
        File.WriteAllText(Path.Combine(dir, "seq.yml"), YamlCodec.Write(LedgerCodec.Write(new Seq(counters, new Dictionary<string, string>()))));
        return written + 1;
    }
}
