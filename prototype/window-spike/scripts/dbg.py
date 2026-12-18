"""画面の調査プローブ(R-11、spec 08 §8.4)。StickyNotes の dbg.py と同じ形: 数百文字の平文で状態を取る(画像より桁違いに軽い)。

開発版だけがデバッグのポートを開く(製品版は開かない。02 章 §2.3.1)。
  窓:       TRACELOOP_DEV=1 dotnet window-spike.dll probe --debug-port 9222 --page probe.html --hold-ms 600000
  ブラウザ: msedge --headless=new --remote-debugging-port=9222 http://localhost:5173/dev.html   (Vite の開発サーバー + 模擬の転送層)

使い方:
  python dbg.py [--port 9222] ui            # 画面の文字・URL・タイトル
  python dbg.py [--port 9222] errors        # window.__traceDebug.errors とコンソールのエラー・警告
  python dbg.py [--port 9222] bridge        # 契約の状態: hello の結果・実行中の要求・直近の要求(種類・結果・コード・所要)
  python dbg.py [--port 9222] eval "EXPR"   # ページで式を評価
  python dbg.py [--port 9222] snap          # ui + errors + bridge を 1 回で

出力は UTF-8。要求の payload・結果の中身は持たない(client.debugState は種類・結果・コード・所要だけ)。要 pip install websockets。
"""
import asyncio
import io
import json
import sys
import urllib.request

sys.stdout = io.TextIOWrapper(sys.stdout.buffer, encoding="utf-8", errors="replace")
PORT = 9222
TRUNC = 600


def targets():
    with urllib.request.urlopen(f"http://127.0.0.1:{PORT}/json", timeout=3) as r:
        return json.load(r)


def ws_url():
    pages = [t for t in targets() if t.get("type") == "page"]
    if not pages:
        raise SystemExit(f"デバッグできるページがない(ポート {PORT}。開発版で --debug-port を付けて起動したか)")
    return pages[0]["webSocketDebuggerUrl"]


async def cdp_eval(expr, await_promise=False):
    import websockets
    async with websockets.connect(ws_url(), max_size=10_000_000) as ws:
        await ws.send(json.dumps({"id": 1, "method": "Runtime.evaluate", "params": {"expression": expr, "awaitPromise": await_promise, "returnByValue": True}}))
        while True:
            d = json.loads(await ws.recv())
            if d.get("id") == 1:
                r = d.get("result", {})
                if "exceptionDetails" in r:
                    return f"JS exception: {r['exceptionDetails'].get('text')} {r['exceptionDetails'].get('exception', {}).get('description', '')[:200]}"
                return r.get("result", {}).get("value")


async def console_errors(seconds=1.5):
    import websockets
    found = []
    async with websockets.connect(ws_url(), max_size=10_000_000) as ws:
        await ws.send(json.dumps({"id": 1, "method": "Runtime.enable", "params": {}}))
        await ws.send(json.dumps({"id": 2, "method": "Log.enable", "params": {}}))
        loop = asyncio.get_event_loop()
        end = loop.time() + seconds
        while loop.time() < end:
            try:
                d = json.loads(await asyncio.wait_for(ws.recv(), timeout=0.4))
            except asyncio.TimeoutError:
                continue
            m = d.get("method")
            if m == "Runtime.consoleAPICalled" and d["params"].get("type") in ("error", "warning", "assert"):
                found.append(f"[console.{d['params']['type']}] " + " ".join(str(a.get("value", a.get("description", ""))) for a in d["params"].get("args", []))[:TRUNC])
            elif m == "Runtime.exceptionThrown":
                x = d["params"].get("exceptionDetails", {})
                found.append(f"[exception] {x.get('text', '')} {str(x.get('exception', {}).get('description', ''))[:TRUNC]}")
            elif m == "Log.entryAdded" and d["params"].get("entry", {}).get("level") in ("error", "warning"):
                e = d["params"]["entry"]
                found.append(f"[{e.get('source')}/{e.get('level')}] {e.get('text', '')[:TRUNC]}")
    return found


def cmd_ui():
    print(asyncio.run(cdp_eval(f"JSON.stringify({{url: location.href, title: document.title, text: document.body.innerText.slice(0, {TRUNC})}})")))


def cmd_errors():
    own = asyncio.run(cdp_eval("JSON.stringify(window.__traceDebug?.errors ?? null)"))
    lst = json.loads(own) if own and own != "null" and not str(own).startswith("JS exception") else []
    lines = [f"[page] {e}" for e in lst] + asyncio.run(console_errors())
    print("\n".join(lines) if lines else "no errors/warnings")


def cmd_bridge():
    v = asyncio.run(cdp_eval("JSON.stringify(window.__traceDebug?.state?.() ?? null)"))
    if not v or v == "null":
        print("window.__traceDebug がない（開発用の画面でない）")
        return
    s = json.loads(v)
    print(f"contract={s['contract']} app={s['app']} mock={s.get('mock')} inflight={len(s['inflight'])}")
    for p in s["inflight"]:
        print(f"  実行中 {p['id']} {p['type']} {p['ageMs']}ms")
    for r in s["recent"][-10:]:
        print(f"  {r['type']:<14} {r['outcome']:<5} {r.get('code') or '-':<18} {r['ms']}ms")


def main():
    global PORT
    a = sys.argv[1:]
    if a[:1] == ["--port"]:
        PORT = int(a[1]); a = a[2:]
    if not a:
        print(__doc__); return
    c = a[0]
    if c == "ui": cmd_ui()
    elif c == "errors": cmd_errors()
    elif c == "bridge": cmd_bridge()
    elif c == "eval": print(asyncio.run(cdp_eval(a[1], await_promise=True)))
    elif c == "snap":
        cmd_ui(); print("--"); cmd_errors(); print("--"); cmd_bridge()
    else:
        print(__doc__)


main()
