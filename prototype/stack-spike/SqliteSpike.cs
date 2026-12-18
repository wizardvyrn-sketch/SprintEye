using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace StackSpike;

/// <summary>SQLite（Microsoft.Data.Sqlite）: WAL、件数が多いときの速さ、FTS5 と日本語検索。</summary>
public static class SqliteSpike
{
    public static int Run()
    {
        var path = Path.Combine(Path.GetTempPath(), "stack-spike.db");
        foreach (var f in Directory.GetFiles(Path.GetTempPath(), "stack-spike.db*")) File.Delete(f);
        using var c = new SqliteConnection($"Data Source={path}");
        c.Open();
        Console.WriteLine("version " + Scalar(c, "select sqlite_version()"));
        Console.WriteLine("journal_mode " + Scalar(c, "pragma journal_mode=wal"));
        Console.WriteLine("FTS5 " + Scalar(c, "select sqlite_compileoption_used('ENABLE_FTS5')"));

        Exec(c, "create table calls(caller integer, callee integer, certainty integer)");
        Exec(c, "create index ix_caller on calls(caller)");
        var sw = Stopwatch.StartNew();
        using (var tx = c.BeginTransaction())
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = "insert into calls values($a,$b,$c)";
            var pa = cmd.Parameters.Add("$a", SqliteType.Integer); var pb = cmd.Parameters.Add("$b", SqliteType.Integer); var pc = cmd.Parameters.Add("$c", SqliteType.Integer);
            var rnd = new Random(1);
            for (var i = 0; i < 200_000; i++) { pa.Value = rnd.Next(20_000); pb.Value = rnd.Next(20_000); pc.Value = rnd.Next(3); cmd.ExecuteNonQuery(); }
            tx.Commit();
        }
        Console.WriteLine($"insert 200,000 rows: {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        // 到達範囲（距離 3 まで）の再帰クエリ
        var n = Scalar(c, @"with recursive r(id, d) as (select 1, 0 union select callee, d+1 from calls join r on caller = r.id where d < 3) select count(distinct id) from r");
        Console.WriteLine($"recursive reach (depth 3): {n} nodes, {sw.ElapsedMilliseconds} ms");

        Exec(c, "create virtual table qa using fts5(body, tokenize='trigram')");
        Exec(c, "insert into qa values ('再開カードに中断の理由を表示する'), ('一時停止のとき理由の入力を必須にするか'), ('言語切り替えで文言が追従するか')");
        foreach (var q in new[] { "再開カード", "中断", "理由の入力" })
            Console.WriteLine($"FTS5 trigram MATCH '{q}' ({q.Length} 文字): {Scalar(c, $"select count(*) from qa where qa match '\"{q}\"'")} 件 / LIKE: {Scalar(c, $"select count(*) from qa where body like '%{q}%'")} 件");
        return 0;
    }

    static string Scalar(SqliteConnection c, string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; return Convert.ToString(cmd.ExecuteScalar()) ?? ""; }
    static void Exec(SqliteConnection c, string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
}
