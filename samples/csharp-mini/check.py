#!/usr/bin/env python3
"""解析部品の golden テスト(U-08-2、R-10)。架空の小さな C# サンプル(v1 → v2)を解析し、返す形(analysis/1)が
golden と一致すること、スキーマに合うこと、v1 → v2 の「正解」(変更・削除した関数)が期待どおりであることを確かめる。

使い方: python check.py [--update] [--jsonschema]
  --update      golden を作り直す(解析部品の出力を意図して変えたとき。理由を Version.md に書く)
  --jsonschema  jsonschema パッケージでスキーマも検査する(要 pip install jsonschema)
解析は製品の解析部品(src/TraceLoop.Cli の隠しコマンド `trace analyze`)。Roslyn の版が変わっても、記号・ハッシュ・辺・入口は同じはず。
FocusCoach を要さないので、CI の前提にできる(Windows の .NET SDK が要る)。出力に実データは無い(サンプルは架空)。
終了コード 0=合格 1=不一致
"""
import json
import os
import pathlib
import subprocess
import sys
import tempfile

HERE = pathlib.Path(__file__).resolve().parent
ROOT = HERE.parent.parent
CLI = ROOT / "src" / "TraceLoop.Cli"   # 製品の解析部品（隠しコマンド trace analyze）
GOLDEN = HERE / "golden"
VOLATILE_ANALYZER = {"version", "engine"}   # 版で動く項目は比べない


def emit(version: str) -> dict:
    dll = next(CLI.glob("bin/Release/*/trace.dll"), None)
    if dll is None:
        subprocess.run(["dotnet", "build", "-c", "Release", "--nologo", "-v", "q"], cwd=CLI, check=True, capture_output=True)
        dll = next(CLI.glob("bin/Release/*/trace.dll"))
    with tempfile.TemporaryDirectory() as d:
        out = pathlib.Path(d) / "a.json"
        env = {**os.environ, "TRACELOOP_LOG": "off"}   # 解析の確認がログを残さない
        r = subprocess.run(["dotnet", str(dll), "analyze", str(HERE / version), "--root-name", "app", "--out", str(out)], capture_output=True, text=True, errors="replace", env=env)
        if r.returncode != 0 or not out.exists():
            raise SystemExit(f"解析に失敗({version}): {r.stdout[-500:]}{r.stderr[-500:]}")
        return json.loads(out.read_text(encoding="utf-8-sig"))


def normalize(a: dict) -> dict:
    a = json.loads(json.dumps(a))
    a["analyzer"] = {k: v for k, v in a["analyzer"].items() if k not in VOLATILE_ANALYZER}
    a["source"].pop("tree", None)   # ファイル内容(改行コードを含む)のハッシュ。git の改行変換で動くので比べない(記号のハッシュはトークンなので動かない)
    for s in a["symbols"]:
        s.pop("lines", None)   # 表示用(行番号)。整形の変更で動くので比べない
    a["symbols"].sort(key=lambda s: s["symbol"])
    a["calls"].sort(key=lambda c: (c["from"], c["to"], c["via"]))
    # ファイルの列挙順は OS で違う（Windows と Linux で data・entries・プロジェクトの並びが変わる。CI で発覚）ので、並びを固定して比べる
    a["data"].sort(key=lambda d: (d["symbol"], d["target"], d["access"]))
    a["entries"].sort(key=lambda e: (e["symbol"], e["kind"]))
    a["branches"].sort(key=lambda b: json.dumps(b, sort_keys=True, ensure_ascii=False))
    a["input"]["projects"].sort(key=lambda p: p["name"])
    # 「assets が無いので…」の注記は、作業ツリーに obj（project.assets.json）があるかで出入りする（手元の v2 にだけ obj があり、CI の取り出しにはない）。環境の差なので比べない
    for pr in a["input"]["projects"]:
        pr["notes"] = [n for n in pr.get("notes", []) if not n.startswith("assets が無い")]
    return a


def truth(a: dict, b: dict) -> dict:
    ha = {s["symbol"]: s["hash"] for s in a["symbols"]}
    hb = {s["symbol"]: s["hash"] for s in b["symbols"]}
    return {
        "changed": sorted(k for k in ha if k in hb and ha[k] != hb[k]),
        "removed": sorted(k for k in ha if k not in hb),
        "added": sorted(k for k in hb if k not in ha),
    }


def diff(a, b, path="") -> list:
    """golden と今回の出力の違いを、先頭の数件の道筋つきで返す(CI で不一致の原因を読めるように)。"""
    out = []
    if isinstance(a, dict) and isinstance(b, dict):
        for k in sorted(set(a) | set(b)):
            if k not in a:
                out.append(f"{path}/{k}: golden に無い（今回 {str(b[k])[:80]}）")
            elif k not in b:
                out.append(f"{path}/{k}: 今回に無い（golden {str(a[k])[:80]}）")
            else:
                out += diff(a[k], b[k], f"{path}/{k}")
    elif isinstance(a, list) and isinstance(b, list):
        if len(a) != len(b):
            out.append(f"{path}: 件数 golden {len(a)} / 今回 {len(b)}")
        for i, (x, y) in enumerate(zip(a, b)):
            out += diff(x, y, f"{path}[{i}]")
    elif a != b:
        out.append(f"{path}: golden {str(a)[:80]} / 今回 {str(b)[:80]}")
    return out


def main() -> int:
    update = "--update" in sys.argv
    raw = {"v1": emit("v1"), "v2": emit("v2")}
    v1, v2 = normalize(raw["v1"]), normalize(raw["v2"])
    t = truth(v1, v2)
    if "--jsonschema" in sys.argv:
        import jsonschema  # noqa: PLC0415
        schema = json.loads((ROOT / "docs" / "spec" / "schema" / "analysis.schema.json").read_text(encoding="utf-8"))
        for name, a in raw.items():   # 正規化の前(解析部品の出力そのもの)を検査する
            jsonschema.validate(a, schema)
            print(f"スキーマ OK: {name}")
    files = {"analysis-v1.json": v1, "analysis-v2.json": v2, "truth-v1-v2.json": t}
    GOLDEN.mkdir(exist_ok=True)
    bad = 0
    for name, obj in files.items():
        text = json.dumps(obj, ensure_ascii=False, indent=1, sort_keys=True) + "\n"
        p = GOLDEN / name
        if update:
            p.write_text(text, encoding="utf-8", newline="\n")
            print("更新:", p.relative_to(ROOT))
        elif not p.exists() or json.loads(p.read_text(encoding="utf-8")) != obj:
            bad += 1
            print("不一致:", name)
            if p.exists():
                for line in diff(json.loads(p.read_text(encoding="utf-8")), obj)[:12]:
                    print("   ", line)
        else:
            print("一致:", name)
    # 期待する正解(意図して作ったサンプルの変更): シグネチャ変更・本体変更・削除・改名・追加
    expect = {"changed": 3, "removed": 3, "added": 3}
    got = {k: len(v) for k, v in t.items()}
    if got != expect:
        bad += 1
        print("正解の件数が想定と違う:", got, "想定", expect)
    else:
        print("正解の件数 OK:", got)
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
