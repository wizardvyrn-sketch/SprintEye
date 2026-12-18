"""Claude Code のセッションの記録から、コンテキストの大きさ・キャッシュ・ツール出力の量・費用の内訳を集計する（トークン検討用）。

使い方: python -I scripts/session-context-cost.py <セッションの記録（~/.claude/projects/<プロジェクト>/<id>.jsonl）>
数だけを集計し、会話の中身は出力しない。価格は比で仮定（キャッシュ読み取り 0.1・1 時間書き込み 2・5 分書き込み 1.25・出力 5。入力 1 が基準）。
結果の読み方は docs/review/token-efficiency-study-2026-11-22.md。
"""
import json, sys, pathlib, statistics, collections, datetime

if len(sys.argv) < 2:
    sys.exit(__doc__)
P = pathlib.Path(sys.argv[1]).expanduser()
OUT_PRICE = 5.0
READ = 0.1
W5, W1 = 1.25, 2.0


def parse_ts(s):
    try:
        return datetime.datetime.fromisoformat(s.replace("Z", "+00:00"))
    except Exception:
        return None


calls = {}          # message id -> 最後に出た行の usage
order = []
tool_name = {}      # tool_use id -> name
tool_chars = collections.defaultdict(list)
compact_pre = []
compact_idx = []    # 圧縮の境界が出た時点の呼び出し数
commit_idx = []     # git commit を実行した時点の呼び出し数
side = 0

for line in P.open(encoding="utf-8"):
    try:
        o = json.loads(line)
    except Exception:
        continue
    t = o.get("type")
    if t == "system" and o.get("subtype") == "compact_boundary":
        md = o.get("compactMetadata") or {}
        compact_pre.append(md.get("preTokens"))
        compact_idx.append(len(order))
        continue
    msg = o.get("message") or {}
    if t == "assistant":
        if o.get("isSidechain"):
            side += 1
            continue
        mid = msg.get("id") or o.get("uuid")
        u = msg.get("usage") or {}
        cc = u.get("cache_creation") or {}
        rec = {
            "fresh": u.get("input_tokens", 0) or 0,
            "create": u.get("cache_creation_input_tokens", 0) or 0,
            "c5": cc.get("ephemeral_5m_input_tokens", 0) or 0,
            "c1": cc.get("ephemeral_1h_input_tokens", 0) or 0,
            "read": u.get("cache_read_input_tokens", 0) or 0,
            "out": u.get("output_tokens", 0) or 0,
            "ts": parse_ts(o.get("timestamp", "")),
            "model": msg.get("model"),
        }
        if mid not in calls:
            order.append(mid)
        calls[mid] = rec
        for c in msg.get("content") or []:
            if isinstance(c, dict) and c.get("type") == "tool_use":
                tool_name[c.get("id")] = c.get("name")
                inp = c.get("input") or {}
                cmd = str(inp.get("command") or "")
                if c.get("name") in ("Bash", "PowerShell") and "git commit" in cmd:
                    commit_idx.append(len(order))
    elif t == "user" and not o.get("isSidechain"):
        content = msg.get("content")
        if isinstance(content, list):
            for c in content:
                if isinstance(c, dict) and c.get("type") == "tool_result":
                    body = c.get("content")
                    if isinstance(body, list):
                        n = sum(len(x.get("text", "")) for x in body if isinstance(x, dict))
                    else:
                        n = len(body or "")
                    tool_chars[tool_name.get(c.get("tool_use_id"), "?")].append(n)

seq = [calls[m] for m in order]
n = len(seq)
if n == 0:
    sys.exit("main-chain API calls: 0（記録に応答がない）")
ctx = [r["fresh"] + r["create"] + r["read"] for r in seq]
print("main-chain API calls:", n, " sidechain lines (ignored):", side)
print("models:", dict(collections.Counter(r["model"] for r in seq)))
tot = lambda k: sum(r[k] for r in seq)
print("sum fresh/create/read/out (M tokens): %.1f / %.1f / %.1f / %.2f" % (tot("fresh") / 1e6, tot("create") / 1e6, tot("read") / 1e6, tot("out") / 1e6))
print("cache create 5m / 1h (M): %.1f / %.1f" % (tot("c5") / 1e6, tot("c1") / 1e6))
den = tot("fresh") + tot("create") + tot("read")
print("cache hit share of input-side tokens: %.1f%%" % (100 * tot("read") / max(1, den)))


def wmult(r):
    if not r["create"]:
        return W5
    rest = max(0, r["create"] - r["c5"] - r["c1"])
    return (r["c5"] * W5 + r["c1"] * W1 + rest * W5) / r["create"]


cost = lambda r: r["fresh"] + r["create"] * wmult(r) + r["read"] * READ + r["out"] * OUT_PRICE
parts = {
    "fresh input": tot("fresh"),
    "cache write": sum(r["create"] * wmult(r) for r in seq),
    "cache read": tot("read") * READ,
    "output": tot("out") * OUT_PRICE,
}
total = sum(parts.values())
print("observed cost (base-input-token equivalents, M): %.1f" % (total / 1e6))
for k, v in parts.items():
    print("  %-12s %5.1f M  %4.1f%%" % (k, v / 1e6, 100 * v / total))

s = sorted(ctx)
q = lambda p: s[int(p * (n - 1))]
print("context size per call: median %d, p90 %d, p99 %d, max %d" % (q(.5), q(.9), q(.99), s[-1]))
for th in (50000, 100000, 150000, 200000, 400000, 600000):
    c = sum(1 for x in ctx if x > th)
    print("  calls with context > %6d: %5d (%4.1f%%)" % (th, c, 100 * c / n))
print("cost share by context size:")
for lo, hi in ((0, 100000), (100000, 200000), (200000, 400000), (400000, 700000), (700000, 10 ** 9)):
    sel = [r for r, x in zip(seq, ctx) if lo <= x < hi]
    print("  %7d-%9d: calls %5d, cost share %5.1f%%" % (lo, hi, len(sel), 100 * sum(cost(r) for r in sel) / total))
print("compactions:", len(compact_pre), " preTokens:", compact_pre)
print("git commits seen:", len(commit_idx))

g = [ctx[i] - ctx[i - 1] for i in range(1, n)]
gp = [x for x in g if 0 < x < 80000]
if gp:
    print("growth per call (positive, <80K): mean %d median %d | jumps >=80K: %d" % (statistics.mean(gp), statistics.median(gp), sum(1 for x in g if x >= 80000)))

rewrites = []
for i in range(1, n):
    if seq[i]["create"] > max(g[i - 1], 0) + 8000 and seq[i]["create"] > 0.5 * ctx[i] and ctx[i] > 30000:
        gap = None
        if seq[i]["ts"] and seq[i - 1]["ts"]:
            gap = (seq[i]["ts"] - seq[i - 1]["ts"]).total_seconds()
        rewrites.append((i, seq[i]["create"], gap))
print("cache rewrites (create > half of context): %d, tokens %.1f M" % (len(rewrites), sum(r[1] for r in rewrites) / 1e6))
gaps = [r[2] for r in rewrites if r[2] is not None]
if gaps:
    print("  idle gap before rewrite: median %.0fs, >300s: %d, >3600s: %d" % (statistics.median(gaps), sum(1 for x in gaps if x > 300), sum(1 for x in gaps if x > 3600)))

print("tool results (chars): name, count, total K, mean, max")
alltot = max(1, sum(sum(v) for v in tool_chars.values()))
for k, v in sorted(tool_chars.items(), key=lambda kv: -sum(kv[1]))[:12]:
    print("  %-26s n=%5d total=%8dK  mean=%6d  max=%7d  (%4.1f%%)" % (k, len(v), sum(v) // 1000, sum(v) // len(v), max(v), 100 * sum(v) / alltot))
big = [x for v in tool_chars.values() for x in v if x > 20000]
print("tool results > 20K chars: %d (%.1f%% of all result chars)" % (len(big), 100 * sum(big) / alltot))

# 反事実の試算: 同じ式を、実際の列と、区切りを入れた列の両方に当てる
base_first = ctx[0]
print("first-call context (system + CLAUDE.md etc.): %d ; first calls after compactions: %s" % (base_first, [ctx[i] for i in compact_idx if i < n][:8]))


def growth(i):
    gi = (ctx[i] - ctx[i - 1]) if i > 0 else ctx[0]
    if gi < 0 or gi >= 80000:      # 圧縮・再開で生じた段差は新規分とみなさない
        gi = max(0, min(gi, 8000))
    return gi


def model_cost(resets, B, summary=0):
    """resets: その呼び出しから新しい文脈で始める番号の集合。B: 新しい文脈の初期サイズ。"""
    cur = B + summary
    cost_sum = 0.0
    for i in range(n):
        if i in resets or i == 0:
            cur = B + summary
            cost_sum += cur * W1
        else:
            cost_sum += cur * READ + growth(i) * W1
            cur += growth(i)
        cost_sum += seq[i]["out"] * OUT_PRICE
    return cost_sum


never = model_cost(set(), base_first)
observed_resets = model_cost(set(compact_idx), base_first)
print("model cost, never reset: %.1f M ; with observed compactions: %.1f M ; observed: %.1f M" % (never / 1e6, observed_resets / 1e6, total / 1e6))
res_commit = set(commit_idx)
for R in (0, 30000, 60000):
    c = model_cost(res_commit, base_first + R)
    print("reset at every git commit (%d), reload overhead %5d: %.1f M  (%.0f%% of observed-compaction model)" % (len(res_commit), R, c / 1e6, 100 * c / observed_resets))
for T in (80000, 120000, 160000):
    resets = set()
    cur = ctx[0]
    for i in range(1, n):
        cur += growth(i)
        if cur > T:
            resets.add(i)
            cur = base_first + 15000
    c = model_cost(resets, base_first, summary=15000)
    print("compact when context > %6d (%3d times, summary 15K): %.1f M  (%.0f%% of observed-compaction model)" % (T, len(resets), c / 1e6, 100 * c / observed_resets))
