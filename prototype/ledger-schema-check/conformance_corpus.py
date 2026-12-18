"""適合テストのコーパスを作る（spec 03 §3.6.2「Core の検査とスキーマの適合」）。

サンプル台帳の各ファイルに機械的な変異を 1 つずつ加え、JSON Schema（ledger.schema.json）での合否を期待値として
conformance-corpus.json に書く。C# 側（src/TraceLoop.Tests の ConformanceTests）が同じ変異を同じ記述で適用し、
Core の読み取りの合否が一致するかを調べる。変異は「道筋」と操作だけを持つので小さく、サンプルは架空の台帳（実データなし）。

操作: del=その道筋のキーを消す / add=その道筋のマップに未知のキー zzz を足す / int=葉を 31 にする /
      empty=文字列の葉を "" にする / bad=文字列の葉を "zzz-bad" にする / neg=整数の葉を -1 にする

使い方: python conformance_corpus.py   （pip install pyyaml jsonschema）。スキーマかサンプルを変えたら作り直す。
"""
import copy
import json
import pathlib

import validate_ledger as V  # 同じフォルダ（YAML 1.2 コア相当の読み込みとスキーマの登録）

ROOT = pathlib.Path(__file__).resolve().parents[2]
SAMPLE = ROOT / "samples" / "ledger-focuscoach"
OUT = pathlib.Path(__file__).resolve().parent / "conformance-corpus.json"

# (サンプル内の相対パス, スキーマの定義名)。local.example.yml は local.yml として扱う
FILES = [("ledger.yml", "ledgerConfig"), ("seq.yml", "seq"), ("local.example.yml", "localConfig")]
FILES += [(f"{d}/{p.name}", defname) for d, defname in V.DIRS for p in sorted((SAMPLE / d).glob("*.yml"))]


def valid(data, defname) -> bool:
    v = V.jsonschema.Draft202012Validator({"$ref": f"{V.SCHEMA['$id']}#/$defs/{defname}"}, registry=V.REGISTRY, format_checker=V.jsonschema.FormatChecker())
    return not any(True for _ in v.iter_errors(data))


def walk(node, path=()):
    """(道筋, 値) を深さ優先で。マップとリストの中身をすべて通る。"""
    yield path, node
    if isinstance(node, dict):
        for k, v in node.items():
            yield from walk(v, path + (k,))
    elif isinstance(node, list):
        for i, v in enumerate(node):
            yield from walk(v, path + (i,))


def get(data, path):
    for p in path:
        data = data[p]
    return data


def apply(data, path, op):
    d = copy.deepcopy(data)
    if op == "add":
        get(d, path)["zzz"] = "x"
        return d
    parent = get(d, path[:-1]) if path else None
    key = path[-1] if path else None
    if op == "del":
        del parent[key]
    elif op == "int":
        parent[key] = 31
    elif op == "empty":
        parent[key] = ""
    elif op == "bad":
        parent[key] = "zzz-bad"
    elif op == "neg":
        parent[key] = -1
    return d


def main() -> None:
    cases = []
    for rel, defname in FILES:
        data = V.yaml.load((SAMPLE / rel).read_text(encoding="utf-8"), Loader=V.Yaml12CoreLoader)
        assert valid(data, defname), f"サンプルがスキーマに合わない: {rel}"
        ops = []
        for path, v in walk(data):
            if isinstance(v, dict):
                ops.append((path, "add"))
                ops += [(path + (k,), "del") for k in v]
            elif isinstance(v, bool) or v is None:
                continue
            elif isinstance(v, str):
                ops += [(path, "int"), (path, "empty"), (path, "bad")]
            elif isinstance(v, int):
                ops += [(path, "int"), (path, "neg")]
        for path, op in ops:
            cases.append({"file": rel, "def": defname, "path": "/".join(map(str, path)), "op": op, "valid": valid(apply(data, path, op), defname)})
    OUT.write_text(json.dumps({"schema": "conformance/1", "count": len(cases), "cases": cases}, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
    n_valid = sum(c["valid"] for c in cases)
    print(f"{len(cases)} 件（スキーマで有効 {n_valid}・無効 {len(cases) - n_valid}）→ {OUT.relative_to(ROOT)}")


if __name__ == "__main__":
    main()
