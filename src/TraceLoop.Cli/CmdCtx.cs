using TraceLoop.Core.Ledger;
using TraceLoop.Core.Logging;

namespace TraceLoop.Cli;

/// <summary>1 回のコマンド実行の文脈（環境・場所・時計・ログ・出力）。画面・テスト・シナリオが同じコマンド経路を通れるよう、まとめて渡す。</summary>
sealed class CmdCtx(Func<string, string?> env, string cwd, TimeProvider? clock, TraceLog log, Action<string>? stepHook, TextWriter output, TextWriter error)
{
    public Func<string, string?> Env { get; } = env;
    public string Cwd { get; } = cwd;
    public TimeProvider Clock { get; } = clock ?? AmbientClock.Default;
    public TraceLog Log { get; } = log;
    public Action<string>? StepHook { get; } = stepHook;
    public TextWriter Out { get; } = output;
    public TextWriter Err { get; } = error;

    /// <summary>更新者を環境変数で上書きできる（シナリオの <c>as</c>）。未設定なら local.yml の user.name。</summary>
    public const string UserEnv = "TRACELOOP_USER";
    /// <summary>ロックの待ち時間（ミリ秒）。シナリオで「使用中」を素早く確かめるため。</summary>
    public const string LockTimeoutEnv = "TRACELOOP_LOCK_TIMEOUT_MS";
    public const string LogDirEnv = "TRACELOOP_LOG_DIR";
    /// <summary>"off" でログを書かない（テスト用）。</summary>
    public const string LogSwitchEnv = "TRACELOOP_LOG";
    /// <summary>"off" で、書き込みのあとの索引の更新をしない（シナリオの <c>inject stale_sqlite</c>）。</summary>
    public const string IndexSwitchEnv = "TRACELOOP_INDEX";

    public LedgerSession Session(string dir)
    {
        var s = new LedgerSession(dir, Clock, userName: () => Env(UserEnv), log: Log);
        if (int.TryParse(Env(LockTimeoutEnv), out var ms)) s.Store.LockTimeoutMs = ms;
        s.Store.StepHook = StepHook;
        s.UpdateIndex = Env(IndexSwitchEnv) != "off";
        return s;
    }
}
