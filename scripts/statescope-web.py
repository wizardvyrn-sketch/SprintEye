#!/usr/bin/env python3
"""StateScope の定義（statescope/）を、ブラウザーで流す（開発用。0.89A、0.91A で定義の書き換えをやめた）。

  python3 scripts/statescope-web.py --statescope <StateScope のソース> [--scenario a,b] [--out <記録のフォルダ>] [--skip-build]

画面・モデル・シナリオは Windows の窓と同じもの。環境だけを statescope/system.web.yaml に替える（StateScope 1.69A の --system）。
画面のサーバー（tools/TraceLoop.WebHost）とエージェントを起動し、終わったら自分が起動したものだけ止める。
ブラウザーは STATESCOPE_CHROMIUM、無ければ Playwright の既定の場所、無ければ PC にある Chrome / Chromium を探す（使ったものを表示する）。
終了コード: StateScope の結果（0 = 合格）、2 = 用意できなかった。
"""
import argparse
import glob
import os
import shutil
import subprocess
import sys
import time
import urllib.request

HERE = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
DEFS = os.path.join(HERE, "statescope")
PORT, AGENT_PORT = 5098, 7731   # statescope/system.web.yaml と同じ番号


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--statescope", required=True)
    ap.add_argument("--scenario")
    ap.add_argument("--out", default=os.path.join(DEFS, "runs"))
    ap.add_argument("--skip-build", action="store_true", help="前にビルドしたものをそのまま使う（古い画面で合格しないよう、変えた後は付けない）")
    return run(ap.parse_args())


def browser():
    """エージェントに渡す STATESCOPE_CHROMIUM。None = Playwright の既定に任せる。"""
    if os.environ.get("STATESCOPE_CHROMIUM"):
        return os.environ["STATESCOPE_CHROMIUM"]
    base = os.environ.get("PLAYWRIGHT_BROWSERS_PATH")
    if sys.platform != "linux" or (not base and glob.glob(os.path.expanduser("~/.cache/ms-playwright/chromium*"))):
        return None
    found = [p for p in (shutil.which(n) for n in ("google-chrome", "chromium", "chromium-browser")) if p]
    found += sorted(glob.glob(os.path.join(base or "/opt/pw-browsers", "chromium-*", "chrome-linux*", "chrome")))
    return found[0] if found else None


def build(ui, projects):
    if not os.path.isdir(os.path.join(ui, "node_modules")):
        subprocess.run(["npm", "ci"], cwd=ui, check=True)
    subprocess.run(["npm", "run", "build", "--silent"], cwd=ui, check=True, stdout=subprocess.DEVNULL)
    for args in projects:
        subprocess.run(["dotnet", "build", *args, "-v", "q", "--nologo"], check=True, stdout=subprocess.DEVNULL)


def run(a):
    ui, host = os.path.join(HERE, "src", "TraceLoop.App", "ui"), os.path.join(HERE, "tools", "TraceLoop.WebHost")
    ss = os.path.join(os.path.abspath(a.statescope), "src")
    if not os.path.isdir(ss):
        print("StateScope のソースがありません: " + ss, file=sys.stderr)
        return 2
    if not a.skip_build:
        build(ui, [[host], [os.path.join(HERE, "src", "TraceLoop.Cli"), "-c", "Release"], [os.path.join(ss, "StateScope.Host")], [os.path.join(ss, "StateScope.Agent"), "-f", "net10.0"]])
    exe = ["dotnet", os.path.join(ss, "StateScope.Host", "bin", "Debug", "net10.0", "statescope.dll")]
    token = os.path.join(DEFS, "secrets", "agent.token")
    if not os.path.exists(token):
        os.makedirs(os.path.dirname(token), exist_ok=True)
        subprocess.run([*exe, "token", "new", token], check=True, stdout=subprocess.DEVNULL)
    # 定義が読めない（StateScope が 1.69A より古い、など）ときは、何も起動せずに終わる
    if subprocess.run([*exe, "validate", DEFS, "--system", "system.web.yaml"]).returncode != 0:
        return 2
    os.makedirs(os.path.join(DEFS, "runs"), exist_ok=True)
    url = f"http://localhost:{PORT}/index.html"
    chrome = browser()
    print("ブラウザー: " + (chrome or "Playwright の既定"), flush=True)
    env = {**os.environ, **({"STATESCOPE_CHROMIUM": chrome} if chrome else {})}
    procs = []
    try:
        procs.append(subprocess.Popen(["dotnet", os.path.join(host, "bin", "Debug", "net10.0", "TraceLoop.WebHost.dll"), "--port", str(PORT), "--ledger-dir", os.path.join(DEFS, "runs", "demo-ledger")], stdout=subprocess.DEVNULL))
        procs.append(subprocess.Popen(["dotnet", os.path.join(ss, "StateScope.Agent", "bin", "Debug", "net10.0", "StateScope.Agent.dll"), "--token-file", token, "--port", str(AGENT_PORT),
                                       "--probe-pipe", f"traceloop-web-{AGENT_PORT}", "--no-tray"], stdout=subprocess.DEVNULL, env=env))
        end = time.time() + 40
        while True:   # 見本づくりを一度済ませてから受け付けるので、数秒かかる
            if any(p.poll() is not None for p in procs):
                print(f"サーバーかエージェントが起動できません（ポート {PORT} / {AGENT_PORT} が使用中？）", file=sys.stderr)
                return 2
            try:
                urllib.request.build_opener(urllib.request.ProxyHandler({})).open(url, timeout=2).close()
                break
            except OSError:
                if time.time() > end:
                    print("画面のサーバーが応答しません: " + url, file=sys.stderr)
                    return 2
                time.sleep(0.3)
        return subprocess.run([*exe, "run", DEFS, "--system", "system.web.yaml", "--out", os.path.abspath(a.out), *(["--scenario", a.scenario] if a.scenario else [])]).returncode
    finally:
        for p in procs:
            p.terminate()


if __name__ == "__main__":
    sys.exit(main())
