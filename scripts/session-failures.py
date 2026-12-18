"""Claude Code のセッションの記録から、実装中の失敗（コンパイルエラー・テストの失敗・編集の失敗）を数える（バグ分析用）。

使い方: python scripts/session-failures.py <セッションの記録のフォルダ（~/.claude/projects/<プロジェクト>）> [出力の JSON]
出力（既定は一時フォルダ）には利用者の発言・コマンドの断片が入る。リポジトリに置かない・コミットしない。
"""
import json, re, sys, pathlib, collections, tempfile

if len(sys.argv) < 2:
    sys.exit(__doc__)
D = pathlib.Path(sys.argv[1]).expanduser()
OUT = pathlib.Path(sys.argv[2]) if len(sys.argv) > 2 else pathlib.Path(tempfile.gettempdir()) / "session-failures.json"

PAT = {
    "compile_cs": re.compile(r"error CS\d+"),
    "compile_ts": re.compile(r"error TS\d+"),
    "test_fail_cs": re.compile(r"失敗!\s+-失敗:\s+([1-9]\d*)"),
    "test_fail_ui": re.compile(r"ℹ fail ([1-9]\d*)"),
    "scenario_fail": re.compile(r"\.scn\"?\)? \[FAIL\]|失敗したステップ"),
    "selftest_fail": re.compile(r'"passed": false|"ok": false'),
    "py_assert": re.compile(r"AssertionError"),
    "heredoc": re.compile(r"unexpected EOF|safety check"),
}
CS_CODE = re.compile(r"error (CS\d+)")
TS_CODE = re.compile(r"error (TS\d+)")

events = []
users = []
models = collections.Counter()
for f in sorted(D.glob("*.jsonl")):
    last_model = None
    last_cmd = None
    for i, line in enumerate(f.open(encoding="utf-8")):
        try:
            o = json.loads(line)
        except Exception:
            continue
        t = o.get("type")
        msg = o.get("message") or {}
        ts = o.get("timestamp", "")
        if t == "assistant":
            last_model = msg.get("model") or last_model
            models[last_model] += 1
            for c in msg.get("content") or []:
                if isinstance(c, dict) and c.get("type") == "tool_use":
                    inp = c.get("input") or {}
                    last_cmd = (c.get("name"), str(inp.get("command") or inp.get("file_path") or "")[:160])
        elif t == "user":
            content = msg.get("content")
            if isinstance(content, str):
                if not o.get("isMeta") and not content.startswith("<") and len(content.strip()) > 0:
                    users.append({"file": f.name[:8], "ts": ts, "text": content[:600]})
                continue
            for c in content or []:
                if not isinstance(c, dict):
                    continue
                if c.get("type") == "text":
                    tx = c.get("text", "")
                    if not o.get("isMeta") and not tx.startswith("<") and "This session is being continued" not in tx and len(tx.strip()) > 0:
                        users.append({"file": f.name[:8], "ts": ts, "text": tx[:600]})
                elif c.get("type") == "tool_result":
                    body = c.get("content")
                    if isinstance(body, list):
                        body = "\n".join(x.get("text", "") for x in body if isinstance(x, dict))
                    body = body or ""
                    kinds = [k for k, rx in PAT.items() if rx.search(body)]
                    if not kinds:
                        continue
                    codes = sorted(set(CS_CODE.findall(body)) | set(TS_CODE.findall(body)))
                    # snippet: first matching lines
                    lines = [l.strip() for l in body.split("\n") if any(rx.search(l) for rx in PAT.values()) or "Assert" in l or "→" in l or "エラー メッセージ" in l]
                    events.append({"file": f.name[:8], "ts": ts, "model": last_model, "kinds": kinds, "codes": codes, "cmd": last_cmd, "snip": [re.sub(r"[A-Za-z]:\\Users\\[^\\]+\\", "~\\\\", l)[:260] for l in lines[:6]]})
json.dump({"events": events, "users": users, "models": models}, OUT.open("w", encoding="utf-8"), ensure_ascii=False, indent=1)
print("out", OUT)
print("events", len(events), "users", len(users), dict(models))
c = collections.Counter(k for e in events for k in e["kinds"])
print(c)
print(collections.Counter(code for e in events for code in e["codes"]).most_common(25))
