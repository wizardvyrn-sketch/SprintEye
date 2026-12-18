using System.Reflection;

namespace TraceLoop.Core.Ledger;

/// <summary>YAML に書く日本語の値（状態・種類・観点）。実装は列挙型で持ち、この属性で対応づける（spec 03 §3.6.2、[仮案-10]）。</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class JpAttribute(string name) : Attribute
{
    public string Name { get; } = name;
}

public static class Jp
{
    static class Map<T> where T : struct, Enum
    {
        public static readonly Dictionary<string, T> FromJp = [];
        public static readonly Dictionary<T, string> ToJp = [];
        static Map()
        {
            foreach (var f in typeof(T).GetFields(BindingFlags.Public | BindingFlags.Static))
            {
                var name = f.GetCustomAttribute<JpAttribute>()?.Name ?? f.Name;
                var v = (T)f.GetValue(null)!;
                FromJp[name] = v;
                ToJp[v] = name;
            }
        }
    }

    public static string Name<T>(T value) where T : struct, Enum => Map<T>.ToJp[value];
    public static bool TryParse<T>(string text, out T value) where T : struct, Enum => Map<T>.FromJp.TryGetValue(text, out value);
    public static IReadOnlyList<string> Names<T>() where T : struct, Enum => [.. Map<T>.FromJp.Keys];
}

public enum Certainty { [Jp("確実")] Certain, [Jp("推定")] Inferred, [Jp("確認済み")] Confirmed, [Jp("手動")] Manual, [Jp("却下")] Rejected }
public enum AnchorKind { [Jp("関数")] Function, [Jp("型")] Type, [Jp("ファイル")] File, [Jp("XAML要素")] XamlElement, [Jp("設定キー")] ConfigKey, [Jp("その他")] Other }
public enum HistoryCause { [Jp("手動")] Manual, [Jp("コミット")] Commit, [Jp("テスト結果")] TestResult, [Jp("取り込み")] Import, [Jp("スキャン")] Scan, [Jp("共有反映")] Sync }
public enum RelationType { [Jp("呼び出し")] Call, [Jp("データ共有")] DataShare, [Jp("読む")] Read, [Jp("書く")] Write, [Jp("関連")] Related }
public enum DataKind { [Jp("共有変数")] SharedVariable, [Jp("DBの表")] DbTable, [Jp("設定キー")] ConfigKey, [Jp("ファイル")] File, [Jp("通信")] Network, [Jp("その他")] Other }
public enum RecordStatus { [Jp("有効")] Active, [Jp("廃止")] Retired, [Jp("統合済み")] Merged }
public enum OriginKind { [Jp("逆解析")] Reverse, [Jp("文書")] Document, [Jp("手動")] Manual }
public enum EntryKind { [Jp("XAMLイベント")] XamlEvent, [Jp("イベント購読")] EventSubscription, [Jp("コマンド")] Command, [Jp("API")] Api, [Jp("周期処理")] Periodic, [Jp("通信受信")] Receive, [Jp("main")] Main, [Jp("その他")] Other }
public enum DocState { [Jp("あり")] Present, [Jp("なし")] Absent, [Jp("食い違いの疑い")] Suspect, [Jp("未確認")] Unchecked }
public enum Aspect { [Jp("分岐")] Branch, [Jp("境界")] Boundary, [Jp("異常")] Error, [Jp("状態")] State, [Jp("設定")] Setting, [Jp("外部入出力")] ExternalIo }
public enum MatchedBy { [Jp("属性")] Attribute, [Jp("名前")] Name, [Jp("手動")] Manual }
public enum VerifyMethod { [Jp("実機")] Device, [Jp("レビュー")] Review, [Jp("その他")] Other, [Jp("整理")] Cleanup }
public enum VerifyResult { [Jp("合格")] Pass, [Jp("不合格")] Fail }
public enum ItemKind { [Jp("変更箇所")] Change, [Jp("影響確認")] Impact, [Jp("追加テスト")] AddTest, [Jp("文書更新")] DocUpdate }
public enum ItemStatus { [Jp("未着手")] NotStarted, [Jp("協議待ち")] Waiting, [Jp("実装済み")] Implemented, [Jp("テスト済み")] Tested, [Jp("確認済み")] Verified, [Jp("対象外")] OutOfScope }
public enum EvidenceKind { [Jp("コミット")] Commit, [Jp("テスト結果")] TestResult, [Jp("手動")] Manual }
public enum CrStatus { [Jp("起票")] Filed, [Jp("洗い出し中")] Screening, [Jp("対応中")] InProgress, [Jp("完了")] Done, [Jp("中止")] Cancelled }
public enum StartKind { [Jp("機能")] Feature, [Jp("キーワード")] Keyword, [Jp("関数")] Function }
public enum Vcs { [Jp("git")] Git, [Jp("svn")] Svn, [Jp("none")] None }
public enum InputLevel { [Jp("良好")] Good, [Jp("低下")] Degraded, [Jp("不良")] Poor }
public enum Decision { [Jp("対象")] Target, [Jp("対象外")] Excluded, [Jp("要調査")] Investigate }
public enum QStatus { [Jp("未回答")] Unanswered, [Jp("案提示・決定待ち")] Proposed, [Jp("決定")] Decided, [Jp("回答済み（決定不要）")] Answered, [Jp("保留")] Deferred, [Jp("取り下げ")] Withdrawn }
public enum QSourceKind { [Jp("Excel")] Excel, [Jp("CSV")] Csv, [Jp("メモ")] Memo, [Jp("議事録")] Minutes, [Jp("手動")] Manual }
/// <summary>協議どうしの「関連」の種類（人が確かめた結果）。付随解決・重複はその協議を結論済みにする操作と一緒に、関連・関係なしは記録だけ。</summary>
public enum RelatedKind { [Jp("関連")] Related, [Jp("付随解決")] ResolvedBy, [Jp("重複")] Duplicate, [Jp("関係なし")] NotRelated }
public enum Outcome { [Jp("未決")] Open, [Jp("採用")] Adopted, [Jp("不採用")] Rejected }
public enum RefBasis { [Jp("Excelの関連ID列")] ExcelColumn, [Jp("本文中のID")] BodyId, [Jp("キーワード")] Keyword, [Jp("手動")] Manual }
public enum LedgerMode { [Jp("単独")] Solo, [Jp("共有")] Shared }
public enum Lang { [Jp("csharp")] CSharp, [Jp("java")] Java, [Jp("rust")] Rust, [Jp("python")] Python, [Jp("ladder")] Ladder, [Jp("c")] C, [Jp("cpp")] Cpp }
