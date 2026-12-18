"""台帳フォルダの YAML を docs/spec/schema/ledger.schema.json で検査する使い捨てスクリプト（spec 03 §3.6 の確認用）。

使い方:
    pip install pyyaml jsonschema
    python validate_ledger.py ../../samples/ledger-focuscoach

YAML は spec 03 §3.6.2 の「YAML 1.2 コア相当」で読む（no/yes/on/off は文字列、日付も文字列。
真偽値は true/false だけ）。PyYAML は 1.1 なので、リゾルバを差し替えて近づけている。
本番の実装（C#）ではライブラリを選ぶときにこの挙動を満たすか確かめる（U-07-1）。
"""
import json
import pathlib
import re
import sys

import jsonschema
import yaml
from referencing import Registry, Resource

SCHEMA_PATH = pathlib.Path(__file__).resolve().parents[2] / "docs" / "spec" / "schema" / "ledger.schema.json"
SCHEMA = json.loads(SCHEMA_PATH.read_text(encoding="utf-8"))
REGISTRY = Registry().with_resource(SCHEMA["$id"], Resource.from_contents(SCHEMA))


class Yaml12CoreLoader(yaml.SafeLoader):
    """真偽値は true/false のみ、日付（timestamp）は文字列のまま読む。"""


_drop = {"tag:yaml.org,2002:bool", "tag:yaml.org,2002:timestamp"}
Yaml12CoreLoader.yaml_implicit_resolvers = {
    first: [(tag, rx) for (tag, rx) in resolvers if tag not in _drop]
    for first, resolvers in yaml.SafeLoader.yaml_implicit_resolvers.items()
}
Yaml12CoreLoader.add_implicit_resolver("tag:yaml.org,2002:bool", re.compile(r"^(?:true|false)$"), list("tf"))

FILES = [("ledger.yml", "ledgerConfig"), ("seq.yml", "seq"), ("local.yml", "localConfig"), ("local.example.yml", "localConfig")]
DIRS = [("features", "feature"), ("tests", "testItem"), ("changes", "changeRequest"), ("discussions", "discussion")]


def check(path: pathlib.Path, defname: str) -> list[str]:
    data = yaml.load(path.read_text(encoding="utf-8"), Loader=Yaml12CoreLoader)
    validator = jsonschema.Draft202012Validator(
        {"$ref": f"{SCHEMA['$id']}#/$defs/{defname}"}, registry=REGISTRY, format_checker=jsonschema.FormatChecker()
    )
    return [f"{path.parent.name}/{path.name}: {'/'.join(map(str, e.absolute_path)) or '(root)'}: {e.message}"
            for e in validator.iter_errors(data)]


def main(root: pathlib.Path) -> int:
    errors: list[str] = []
    count = 0
    for name, defname in FILES:
        if (root / name).exists():
            count += 1
            errors += check(root / name, defname)
    for sub, defname in DIRS:
        for path in sorted((root / sub).glob("*.yml")):
            count += 1
            errors += check(path, defname)
    print(f"checked {count} files")
    for line in errors:
        print("ERROR", line)
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main(pathlib.Path(sys.argv[1])))
