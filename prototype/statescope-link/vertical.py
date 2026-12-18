#!/usr/bin/env python3
"""TraceLoop × StateScope の縦の 1 本（試作、使い捨て）: 名前の結び付き → 確認点 → シナリオ → 変更ごとの過不足。

入力:
  --index   statescope export <defs> --index の出力（statescope-index/1）
  --ledger  対象のソースを `trace scan --reverse` した TraceLoop の台帳（cache/trace.db の記号・行・呼び出し）
  --source  対象のソースの root（文字列の名前を探す。読むだけ）
  --runs    （任意）StateScope の runs/。各実行の verdicts.json と coverage.json を読む（値は読まない）
  --changes 変更の一覧（JSON: [{key, title, units:[...]} | {key, title, lines:["file:line", ...]}]）。
            --bugs を付けると、サンプルの仕込みのバグ（Bugs.On("…") の行）を変更として使い、eval.ps1 の $Expect と比べる
出力: prototype-results/vertical.json / vertical.md

段:
  1. 部品（unit）: TraceLoop の記号（行の範囲つき）＋ 最上位の文の分割（app.MapXxx ごと）＋ HTML の中の JS の関数・ハンドラ
  2. 辺: 同じプロセスの呼び出し（TraceLoop の索引＋最上位・JS は文字の上で）、プロセスをまたぐ辺（HTTP の経路の文字列、
     SignalR のメッセージ名）
  3. 結び付き: 確認点の要素 → 部品（名前の文字列の行・その行で代入する欄・その欄を使う部品・同じ行で呼ぶ部品）。
     出来事 → プローブの名前の文字列／ログの文の型。データ源 → サーバーの GET の経路
  4. シナリオ → 実行する部品（操作する要素の処理と起動した端末の入口から辺をたどる）・見る確認点（静的）
  5. 変更 → 影響する部品・確認点 → 過不足（確認点なし／シナリオなし／通っていない・古い／過剰）と流すシナリオ
"""
import argparse
import collections
import glob
import json
import os
import re
import sqlite3
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
RES = os.path.join(HERE, "prototype-results")

CS_STR = re.compile(r'\$?@?"((?:[^"\\]|\\.)*)"')
JS_STR = re.compile(r'"((?:[^"\\]|\\.)*)"|`((?:[^`\\]|\\.)*)`|\'((?:[^\'\\]|\\.)*)\'')
CALL = re.compile(r'\b([A-Z_a-z][A-Za-z0-9_]*)\s*\(')


# ---------------------------------------------------------------- 1. 部品

class Unit:
    def __init__(self, uid, file, start, end, kind, terminal_dir):
        self.id, self.file, self.start, self.end, self.kind, self.dir = uid, file, start, end, kind, terminal_dir
        self.name = uid.split("|")[-1]

    def __repr__(self):
        return self.id


def short(symbol):
    s = symbol.split("(")[0]
    s = s[2:] if s[1:2] == ":" else s
    parts = s.split(".")
    return ".".join(parts[-2:])


def load_units(db, source):
    units, lines = [], {}
    files = sorted({f for (f,) in db.execute("select distinct file from an_symbols")})
    for f in files:
        with open(os.path.join(source, f), encoding="utf-8", errors="replace") as fp:
            lines[f] = fp.read().split("\n")
    top = collections.defaultdict(list)
    for sym, f, a, b, kind in db.execute("select symbol, file, line_from, line_to, kind from an_symbols"):
        if not a or not b or b < a or "<Main>$" in sym:
            if "<Main>$" in sym:
                top[f].append(sym)
            continue
        if kind not in ("関数",):
            continue
        units.append(Unit(f"{f}|{short(sym)}", f, a, b, "cs", f.split("/")[0]))
    # 最上位の文: 型の宣言の前まで。app.MapXxx( の行ごとに分ける（それ以外は startup）
    for f in top:
        text = lines[f]
        end = next((i for i, l in enumerate(text, 1) if re.match(r"^(public |internal |sealed |static |abstract |partial )*(class|record|struct|interface|enum) ", l)), len(text))
        cuts = [(i, l) for i, l in enumerate(text[:end], 1) if re.match(r"^app\.Map\w*\(", l)]
        prev = 1
        bounds = []
        for i, l in cuts:
            bounds.append((prev, i - 1, None))
            prev = i
        bounds.append((prev, end - 1, None))
        for a, b, _ in bounds:
            head = text[a - 1]
            m = re.match(r'^app\.(Map\w*)(?:<\w+>)?\("([^"]*)"', head)
            name = f"Main:{m.group(1)} {m.group(2)}" if m else ("Main:startup" if a == 1 else f"Main:{a}")
            units.append(Unit(f"{f}|{name}", f, a, b, "cs-top", f.split("/")[0]))
    # HTML の JS
    for f in sorted(glob.glob(os.path.join(source, "**", "*.html"), recursive=True)):
        rel = os.path.relpath(f, source).replace("\\", "/")
        if "/bin/" in rel or "/obj/" in rel:
            continue
        text = open(f, encoding="utf-8").read().split("\n")
        lines[rel] = text
        for i, l in enumerate(text, 1):
            m = re.match(r'\s*(?:async\s+)?function\s+(\w+)\s*\(', l) or re.match(r'\s*\$\("(\w+)"\)\.addEventListener\("(\w+)"', l)
            if not m:
                continue
            name = m.group(1) if "function" in l.split("(")[0] else f"on:{m.group(1)}.{m.group(2)}"
            depth, j = 0, i
            for j in range(i, len(text) + 1):
                depth += text[j - 1].count("{") - text[j - 1].count("}")
                if depth <= 0 and j > i or (depth <= 0 and "{" in l and text[j - 1].rstrip().endswith(");")):
                    break
            units.append(Unit(f"{rel}|{name}", rel, i, j, "js", rel.split("/")[0]))
        units.append(Unit(f"{rel}|script", rel, 1, len(text), "js-top", rel.split("/")[0]))
    return units, lines


def unit_at(units, f, line):
    best = None
    for u in units:
        if u.file == f and u.start <= line <= u.end:
            if best is None or (u.end - u.start) < (best.end - best.start):
                best = u
    if best is None and f.endswith(".cs"):
        # 欄の初期化子（メソッドの外の行）はコンストラクタの中で動く: そのファイルで次に来るコンストラクタ
        ctors = sorted((u for u in units if u.file == f and u.name.endswith(".#ctor")), key=lambda u: u.start)
        best = next((u for u in ctors if u.start > line), ctors[-1] if ctors else None)
    return best


# ---------------------------------------------------------------- 2. 辺

def norm_route(s):
    s = s.split("?")[0]
    s = re.sub(r"\{[^}]*\}", "{}", s)
    s = re.sub(r"\$\{[^}]*\}", "{}", s)
    return s


WIRING = re.compile(r'(=>|\+=)')
WIRING_HINT = re.compile(r'(\.On(<|\()|addEventListener|\+=|Btn\(|"\w+"\s*,\s*(async\s*)?\()')


LIFECYCLE = re.compile(r'\b(Load|Loaded|Shown|ContentRendered|Activated|Startup)\s*\+=')


def is_wiring(line, element_names):
    """イベントの処理を登録する行（lambda の中の呼び出しは、その時には動かない）。起動の出来事（Load など）は登録でなく実行。"""
    if not WIRING.search(line) or LIFECYCLE.search(line):
        return False
    if WIRING_HINT.search(line):
        return True
    return any(f'"{n}"' in line for n in element_names)


def body(u, lines, units):
    """部品の行。JS の最上位は、関数・ハンドラの外の行だけ。"""
    text = lines[u.file][u.start - 1:u.end]
    if u.kind != "js-top":
        return list(enumerate(text, u.start))
    inner = [(v.start, v.end) for v in units if v.file == u.file and v.kind == "js"]
    return [(i, l) for i, l in enumerate(text, u.start) if not any(a <= i <= b for a, b in inner)]


def build_edges(db, units, lines, element_names=()):
    by_file = collections.defaultdict(list)
    for u in units:
        by_file[u.file].append(u)
    # 登録の行でだけ呼ぶ名前（lambda の配線）と、ふつうの行で呼ぶ名前
    wired, called = collections.defaultdict(set), collections.defaultdict(set)
    for u in units:
        for _, l in body(u, lines, units):
            names = {m.group(1) for m in CALL.finditer(l)}
            (wired if is_wiring(l, element_names) else called)[u] |= names
    edges = collections.defaultdict(set)
    why = {}
    sym_unit = {}
    for u in units:
        if u.kind == "cs":
            sym_unit.setdefault(u.name, []).append(u)
    # 2a. TraceLoop の呼び出し（記号 → 記号）
    for src, dst in db.execute("select src, dst from an_calls"):
        for us in sym_unit.get(short(src), []):
            for ud in sym_unit.get(short(dst), []):
                n = ud.name.split(".")[-1]
                if us is not ud and not (n in wired[us] and n not in called[us]):
                    edges[us].add(ud)
    # 2b. 文字の上の呼び出し（最上位の文・JS、それと lambda の中: 同じファイル→他ファイルの型のメソッドの名前）
    meth = collections.defaultdict(list)
    for u in units:
        meth[u.name.split(".")[-1].split(":")[-1]].append(u)
    for u in units:
        if u.kind in ("cs-top", "js", "js-top", "cs"):
            for _, l in body(u, lines, units):
                if is_wiring(l, element_names):
                    continue
                for m in CALL.finditer(l):
                    for v in meth.get(m.group(1), []):
                        if v is u or (u.kind.startswith("js") != v.kind.startswith("js")):
                            continue
                        if u.kind.startswith("js") and v.file != u.file:
                            continue
                        if u.kind in ("cs", "cs-top") and v.dir != u.dir:
                            continue
                        edges[u].add(v)
    # 2c. HTTP: クライアントの経路の文字列 → サーバーの MapXxx の経路
    endpoints = []
    for u in units:
        m = re.match(r"Main:Map(Get|Post|Put|Delete)\s+(\S+)", u.name)
        if m:
            endpoints.append((m.group(1).upper(), norm_route(m.group(2)), u))
    for u in units:
        if u.kind == "cs-top":
            continue
        for _, l in body(u, lines, units):
            for m in re.finditer(r'(?:"|`|\$")(/api/[^"`]*)', l):
                route = norm_route(m.group(1))
                if u.kind.startswith("js"):
                    method = "POST" if re.search(r'method:\s*"POST"', l) else "GET"
                else:
                    method = "POST" if "Post" in l else ("GET" if "Get" in l else None)
                for em, er, eu in endpoints:
                    if er == route and (method is None or method == em):
                        edges[u].add(eu)
                        why[(u, eu)] = f"HTTP {em} {er}"
    # 2d. SignalR: SendAsync("x") → On<...>("x") の行の部品と、その行で呼ぶ部品
    sends, ons = collections.defaultdict(list), collections.defaultdict(list)
    for u in units:
        for _, l in body(u, lines, units):
            for m in re.finditer(r'SendAsync\("(\w+)"', l):
                sends[m.group(1)].append(u)
            for m in re.finditer(r'\.On(?:<[^>]*(?:<[^>]*>)?[^>]*>)?\("(\w+)"', l):
                ons[m.group(1)].append((u, l))
    for msg, us in sends.items():
        for u in us:
            for v, l in ons.get(msg, []):
                targets = {v} | {w for c in CALL.finditer(l) for w in meth.get(c.group(1), []) if w.dir == v.dir}
                for t in targets:
                    if t is not u:
                        edges[u].add(t)
                        why[(u, t)] = f"SignalR '{msg}'"
    return edges, why


def closure(starts, edges):
    seen = set(starts)
    stack = list(starts)
    while stack:
        u = stack.pop()
        for v in edges.get(u, ()):
            if v not in seen:
                seen.add(v)
                stack.append(v)
    return seen


def reverse(edges):
    r = collections.defaultdict(set)
    for u, vs in edges.items():
        for v in vs:
            r[v].add(u)
    return r


# ---------------------------------------------------------------- 3. 結び付き

def terminal_dirs(index, source):
    """端末 → ソースのフォルダ（起動の実行ファイルの名前 = csproj の AssemblyName、web は wwwroot の HTML、ログ・データ源は起動の端末）。"""
    asm = {}
    for proj in glob.glob(os.path.join(source, "*", "*.csproj")):
        txt = open(proj, encoding="utf-8").read()
        m = re.search(r"<AssemblyName>([^<]+)</AssemblyName>", txt)
        name = m.group(1) if m else os.path.splitext(os.path.basename(proj))[0]
        asm[name] = os.path.basename(os.path.dirname(proj))
    out = {}
    server_dir = None
    for t in index["terminals"]:
        f = (t.get("launch") or {}).get("file")
        if f:
            d = asm.get(re.sub(r"\.exe$", "", f))
            out[t["name"]] = d
            if t["adapter"] == "log":
                server_dir = d
    for t in index["terminals"]:
        if t["name"] in out and out[t["name"]]:
            continue
        if t["adapter"] == "web":
            out[t["name"]] = server_dir           # 試作: Web の画面はサーバーの wwwroot（製品では設定で書く）
        elif t["adapter"] in ("http", "log"):
            out[t["name"]] = server_dir
        if t.get("like"):
            out[t["name"]] = out.get(t["like"])
    return out


def link_elements(index, units, lines, tdirs, edges):
    """(端末, 要素) → {部品: 根拠}。"""
    links = collections.defaultdict(dict)
    for t in index["terminals"]:
        name = t["name"]
        d = tdirs.get(t["like"] or name) if t.get("like") else tdirs.get(name)
        if not d:
            continue
        files = [f for f in lines if f.startswith(d + "/")]
        for el in t["elements"]:
            key = el.get("id") or el["key"]
            css = el.get("css")
            for f in files:
                for i, l in enumerate(lines[f], 1):
                    hit = (f'"{key}"' in l) or (f.endswith(".html") and (f'data-testid="{key}"' in l or f'id="{key}"' in l))
                    if css and not hit:
                        hit = css in l
                    if not hit:
                        continue
                    u = unit_at(units, f, i)
                    if u is None:
                        continue
                    links[(name, el["key"])][u] = "名前の文字列（確実）"
                    # その行で呼ぶ部品（ハンドラ。lambda の中を含む）
                    for c in CALL.finditer(l):
                        for v in units:
                            if v.file == f and v.name.split(".")[-1] == c.group(1) and v is not u:
                                links[(name, el["key"])].setdefault(v, "同じ行で呼ぶ処理（推定）")
                    # 代入する欄: _field = Btn("…","key") / new() { Name = "key" } / SetAutomationId(_field, "key")
                    fm = re.search(r"\b(_\w+)\s*=", l) or re.search(r"SetAutomationId\((_?\w+)\s*,", l)
                    if fm and f.endswith(".cs"):
                        field = fm.group(1)
                        for v in units:
                            if v.file != f or v is u:
                                continue
                            body = lines[f][v.start - 1:v.end]
                            if any(re.search(rf"\b{re.escape(field)}\b", b) for b in body):
                                links[(name, el["key"])].setdefault(v, f"欄 {field} を使う（確実）")
                    # JS: addEventListener の部品は要素の処理
                    if f.endswith(".html"):
                        for v in units:
                            if v.file == f and v.name.startswith(f"on:{key}."):
                                links[(name, el["key"])].setdefault(v, "イベントの処理（確実）")
    return links


def link_events(index, units, lines, tdirs):
    out = collections.defaultdict(dict)
    for t in index["terminals"]:
        d = tdirs.get(t["name"])
        files = [f for f in lines if d and f.startswith(d + "/")]
        for ev in t["events"]:
            if ev.get("probe"):
                pat = f'"{ev["probe"]}"'
                for f in files:
                    for i, l in enumerate(lines[f], 1):
                        if pat in l and (u := unit_at(units, f, i)):
                            out[(t["name"], ev["name"])][u] = "プローブの名前（確実）"
            if ev.get("log") and ev["log"].get("pattern"):
                p = ev["log"]["pattern"].lstrip("^")
                lit = re.match(r"([^\\\[\(\.\*\+\?\{\$\|]+)", p)
                if not lit:
                    continue
                lit = lit.group(1)
                for f in files:
                    for i, l in enumerate(lines[f], 1):
                        for m in CS_STR.finditer(l):
                            if m.group(1).startswith(lit) and re.search(r"\bLog\w*\(", l) and (u := unit_at(units, f, i)):
                                out[(t["name"], ev["name"])][u] = f"ログの文 '{lit.strip()}'（推定）"
    return out


def link_data(index, units):
    out = collections.defaultdict(dict)
    for t in index["terminals"]:
        if t["adapter"] != "http" or not t.get("http"):
            continue
        route = norm_route(t["http"]["urlPath"])
        for u in units:
            m = re.match(r"Main:MapGet\s+(\S+)", u.name)
            if m and norm_route(m.group(1)) == route:
                for key in t.get("data") or []:
                    out[(t["name"], key.split(".")[0])][u] = f"データ源 GET {route}（確実）"
    return out


# ---------------------------------------------------------------- 4. 確認点とシナリオ

def build_points(index, el_links, ev_links, data_links):
    pts = {}

    def units_of(term, elements):
        s = {}
        for e in elements:
            s.update(el_links.get((term, e), {}))
            s.update(data_links.get((term, e), {}))
        return s

    for t in index["terminals"]:
        n = t["name"]
        for s in t["states"]:
            pts[f"state:{n}.{s['name']}"] = {"kind": "状態", "terminal": n, "units": units_of(n, s["elements"])}
            for a in s.get("actions") or []:
                for op in a["ops"]:
                    pts.setdefault(f"op:{n}:{op['element']}.{op['kind']}", {"kind": "操作", "terminal": n, "units": units_of(n, [op["element"]])})
        for f in t["forbidden"]:
            pts[f"forbid:{n}:{f.get('name') or f.get('dialog') or f.get('process')}"] = {"kind": "禁止", "terminal": n, "units": {}, "always": True}
        for ev in t["events"]:
            pts[f"event:{n}.{ev['name']}"] = {"kind": "出来事", "terminal": n, "units": dict(ev_links.get((n, ev["name"]), {}))}
        for h in t["dialogs"]:
            pts[f"dialog:{n}.{h['name']}"] = {"kind": "ダイアログの扱い", "terminal": n, "units": units_of(n, [o["element"] for o in h.get("ops") or []]), "always": True}
    for c in index["constraints"]:
        u = {}
        for r in c["refs"]:
            if "." in r:
                term, el = r.split(".", 1)
                u.update(units_of(term, [el]))
        for side in (c["when"], c["then"]):
            if side.get("event"):
                u.update(ev_links.get((side["terminal"], side["event"]), {}))
        pts[f"constraint:{c['name']}"] = {"kind": "制約", "terminal": c["when"]["terminal"], "units": u, "c": c}
    for a in index["agreements"]:
        u = {}
        for r in a["refs"]:
            if "." in r:
                term, el = r.split(".", 1)
                u.update(units_of(term, [el]))
        pts[f"agreement:{a['name']}"] = {"kind": "一致", "terminal": "", "units": u, "a": a}
    # 操作の確認点はシナリオの手順からも
    for sc in index["scenarios"]:
        for st in sc["steps"]:
            for op in st.get("ops") or []:
                pts.setdefault(f"op:{st['on']}:{op['element']}.{op['kind']}", {"kind": "操作", "terminal": st["on"], "units": units_of(st["on"], [op["element"]])})
    return pts


def entry_units(index, units, tdirs, db):
    """端末を起動すると動く部品（入口: main・コンストラクタ・最上位の文・JS の最上位）。"""
    entries = collections.defaultdict(set)
    ent_syms = {short(s) for (s,) in db.execute("select symbol from an_entries")}
    for t in index["terminals"]:
        d = tdirs.get(t["name"])
        for u in units:
            if not d or u.dir != d:
                continue
            if t["adapter"] == "web" and not u.file.endswith(".html"):
                continue
            if t["adapter"] != "web" and u.file.endswith(".html"):
                continue
            if t["adapter"] in ("log", "http"):
                if u.name == "Main:startup":
                    entries[t["name"]].add(u)
                continue
            if u.name in ent_syms or u.name.endswith(".#ctor") or u.name == "Main:startup" or u.name == "script" or u.name.endswith("refresh"):
                entries[t["name"]].add(u)
    return entries


def scenario_view(index, pts, el_links, entries, edges):
    out = {}
    term_of = {t["name"]: t for t in index["terminals"]}
    for sc in index["scenarios"]:
        launched = set(sc.get("launch") or [])
        starts = set()
        for tn in launched:
            starts |= entries.get(tn, set())
        operated = set()
        reached = set()
        for st in sc["steps"]:
            for op in st.get("ops") or []:
                operated.add((st["on"], op["element"], op["kind"]))
                for u in el_links.get((st["on"], op["element"]), {}):
                    starts.add(u)
            if st.get("reach"):
                reached.add((st["reach"]["terminal"], st["reach"]["state"]))
        if sc.get("explore"):
            for tn in sc["explore"]["terminals"]:
                for s in term_of[tn]["states"]:
                    for a in s.get("actions") or []:
                        for op in a["ops"]:
                            operated.add((tn, op["element"], op["kind"]))
                            starts |= set(el_links.get((tn, op["element"]), {}))
        runs = closure(starts, edges)
        observed = set()
        for k, p in pts.items():
            if p["kind"] == "状態" and (p["terminal"], k.split(".", 1)[1]) in reached:
                observed.add(k)
            elif p["kind"] == "操作":
                _, rest = k.split(":", 1)
                term, eo = rest.split(":", 1)
                el, kind = eo.rsplit(".", 1)
                if (term, el, kind) in operated:
                    observed.add(k)
            elif p.get("always") and p["terminal"] in launched:
                observed.add(k)
            elif p["kind"] == "出来事" and p["terminal"] in launched and set(p["units"]) & runs:
                observed.add(k)
            elif p["kind"] == "制約":
                c = p["c"]
                if c["then"]["terminal"] not in launched or c["when"]["terminal"] not in launched:
                    continue
                w = c["when"]
                if w.get("enters") and (w["terminal"], w["enters"]) in reached:
                    observed.add(k)
                elif w.get("event") and set(pts.get(f"event:{w['terminal']}.{w['event']}", {}).get("units", {})) & runs:
                    observed.add(k)
                elif (w.get("changes") or w.get("adds") or w.get("removes")) and set(p["units"]) & runs:
                    observed.add(k)
            elif p["kind"] == "一致" and set(p["units"]) & runs:
                if all(r.split(".")[0] in launched for r in p["a"]["refs"]):
                    observed.add(k)
        out[sc["id"]] = {"launched": sorted(launched), "runs": runs, "observed": observed, "explore": bool(sc.get("explore"))}
    return out


# ---------------------------------------------------------------- 5. 変更と過不足

def load_runs(runs_dir):
    """実行の要約: シナリオ → 最新の実行（判定・始まった時刻・通った確認点）。値は読まない。
    verdicts.json（scenarios[].id / verdict / start / constraintTriggers）と coverage.json（状態は実行全体の数なので、
    実行に 1 シナリオのときだけシナリオに割り当てる。StateScope 1.55A からは coverage.json の scenarios を使う）。"""
    out = {}
    if not runs_dir or not os.path.isdir(runs_dir):
        return out
    for d in sorted(os.listdir(runs_dir)):
        vf, cf = os.path.join(runs_dir, d, "verdicts.json"), os.path.join(runs_dir, d, "coverage.json")
        if not os.path.exists(vf):
            continue
        v = json.load(open(vf, encoding="utf-8"))
        cov = json.load(open(cf, encoding="utf-8")) if os.path.exists(cf) else None
        scen = v.get("scenarios") or []
        for s in scen:
            sid = s.get("id")
            visited = {f"constraint:{c}" for c, n in (s.get("constraintTriggers") or {}).items() if n > 0}
            states_known = False
            per = (cov or {}).get("scenarios", {}).get(sid)
            if per is not None:   # StateScope 1.55A: シナリオ別の網羅（状態・制約のきっかけ・出来事）
                visited |= {f"state:{k}" for k, n in per.get("states", {}).items() if n > 0}
                visited |= {f"constraint:{k}" for k, n in per.get("constraints", {}).items() if n > 0}
                visited |= {f"event:{k}" for k, n in per.get("events", {}).items() if n > 0}
                states_known = True
            elif cov and len(scen) == 1:
                visited |= {f"state:{t}.{st}" for t, tc in cov["terminals"].items() for st, n in tc["states"].items() if n > 0}
                states_known = True
            out[sid] = {"run": d, "verdict": s.get("verdict"), "start": s.get("start", ""), "visited": visited,
                        "states_known": states_known}
    return out


def closure_until(starts, edges, stop):
    seen = set(starts)
    stack = [u for u in starts if u not in stop]
    while stack:
        u = stack.pop()
        for v in edges.get(u, ()):
            if v not in seen:
                seen.add(v)
                if v not in stop:
                    stack.append(v)
    return seen


def assess_change(ch, units_by_id, edges, redges, pts, view, runs, entries_all=frozenset()):
    C = {units_by_id[u] for u in ch["units"] if u in units_by_id}
    if ch.get("fuzzy"):     # 履歴から: "ファイル|関数名" を、そのファイルの「型.関数名」に当てる（ctor は型の名前）
        for ref in ch["units"]:
            f, fn = ref.split("|", 1)
            for u in units_by_id.values():
                if u.file == f and (u.name.split(".")[-1] == fn or (u.name.endswith(".#ctor") and u.name.split(".")[0] == fn)):
                    C.add(u)
    callers = closure_until(C, redges, entries_all) - (entries_all - C)   # 入口（起動の配線）までは上らない
    forward = closure(C, edges)
    A = C | callers | forward
    affected = {k for k, p in pts.items() if set(p["units"]) & A}
    # 制約は、きっかけ・相手の出来事が影響を受けるなら
    for k, p in pts.items():
        if p["kind"] == "制約":
            c = p["c"]
            for side in (c["when"], c["then"]):
                if side.get("event") and f"event:{side['terminal']}.{side['event']}" in affected:
                    affected.add(k)
    # 直接の確認点（変えた部品そのものに結び付く）
    direct = {k for k, p in pts.items() if set(p["units"]) & C}
    findings = []
    if not affected:
        findings.append({"kind": "確認点なし", "detail": "変えた部品・その呼び出し元・通知先のどれにも確認点が結び付かない"})
    elif not direct:
        findings.append({"kind": "確認点なし（直接）", "detail": "変えた部品に直接結び付く確認点は無い（呼び出し元・通知先の確認点で間接に見る）"})
    executes = {s for s, v in view.items() if C & v["runs"]}
    if C and not executes:
        findings.append({"kind": "実行するシナリオなし", "detail": "変えた部品を実行するシナリオが無い（定義に端末が無い・操作がその処理に届かない）"})
    plan = sorted(s for s in executes if view[s]["observed"] & affected)
    runs_only = sorted(executes - set(plan))
    covered = set().union(*[view[s]["observed"] & affected for s in plan]) if plan else set()
    for k in sorted(affected - covered):
        if pts[k]["kind"] in ("状態", "制約", "出来事", "一致"):
            findings.append({"kind": "シナリオなし", "point": k, "detail": "影響する確認点を、変更を実行するどのシナリオも見ない"})
    for s in plan:
        r = runs.get(s)
        if r is None:
            findings.append({"kind": "実行の記録なし", "scenario": s})
            continue
        if ch.get("at") and r["start"][:len(ch["at"])] < ch["at"]:
            findings.append({"kind": "古い", "scenario": s, "detail": f"最後の実行 {r['run']}（{r['start'][:10]}）が変更（{ch['at']}）より前"})
        if r["verdict"] != "pass":
            findings.append({"kind": "通っていない", "scenario": s, "detail": f"最後の実行 {r['run']} の判定 {r['verdict']}"})
        kinds = ("state:", "constraint:") if r["states_known"] else ("constraint:",)
        miss = sorted(k for k in view[s]["observed"] & affected if k.startswith(kinds) and k not in r["visited"])
        if miss:
            findings.append({"kind": "通っていない（確認点）", "scenario": s, "detail": ", ".join(miss[:6])})
    excess = sorted(set(view) - set(plan))
    # 最小の組（貪欲）
    need, cover = set(covered), []
    while need:
        best = max(plan, key=lambda s: len(view[s]["observed"] & need))
        gain = view[best]["observed"] & need
        if not gain:
            break
        cover.append(best)
        need -= gain
    return {"key": ch["key"], "title": ch.get("title", ""), "units": sorted(u.id for u in C),
            "affected_units": len(A), "affected_points": sorted(affected), "direct_points": sorted(direct),
            "plan": plan, "min_cover": cover, "runs_but_does_not_observe": runs_only, "excess": excess, "findings": findings}


def bug_changes(source, units, lines):
    changes = []
    for f in lines:
        for i, l in enumerate(lines[f], 1):
            for m in re.finditer(r'Bugs\.On\("([\w-]+)"\)', l):
                u = unit_at(units, f, i)
                if not u:
                    continue
                c = next((c for c in changes if c["key"] == m.group(1)), None)
                if c is None:
                    changes.append({"key": m.group(1), "title": f"仕込みのバグ {m.group(1)}", "units": [u.id], "lines": [f"{f}:{i}"]})
                elif u.id not in c["units"]:
                    c["units"].append(u.id)
    return changes


def eval_expect(source):
    path = os.path.join(source, "eval.ps1")
    text = open(path, encoding="utf-8").read()
    block = re.search(r"\$Expect = @\{(.*?)\n\}", text, re.S).group(1)
    exp = {}
    for m in re.finditer(r'"([\w-]+)"\s*=\s*@\(([^)]*)\)', block):
        exp[m.group(1)] = re.findall(r'"([\w-]+)"', m.group(2))
    return exp


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--index", default=os.path.join(RES, "sample-index.json"))
    ap.add_argument("--ledger", default=os.path.join(RES, "ledger-sample"))
    ap.add_argument("--source", required=True)
    ap.add_argument("--runs")
    ap.add_argument("--changes")
    ap.add_argument("--bugs", action="store_true")
    ap.add_argument("--out", default=os.path.join(RES, "vertical"))
    a = ap.parse_args()
    index = json.load(open(a.index, encoding="utf-8"))
    db = sqlite3.connect(os.path.join(a.ledger, "cache", "trace.db"))
    units, lines = load_units(db, a.source)
    by_id = {u.id: u for u in units}
    element_names = {e.get("id") or e["key"] for t in index["terminals"] for e in t["elements"]}
    edges, why = build_edges(db, units, lines, element_names)
    redges = reverse(edges)
    tdirs = terminal_dirs(index, a.source)
    el_links = link_elements(index, units, lines, tdirs, edges)
    ev_links = link_events(index, units, lines, tdirs)
    data_links = link_data(index, units)
    pts = build_points(index, el_links, ev_links, data_links)
    entries = entry_units(index, units, tdirs, db)
    view = scenario_view(index, pts, el_links, entries, edges)
    runs = load_runs(a.runs)

    changes = []
    if a.bugs:
        changes += bug_changes(a.source, units, lines)
    if a.changes:
        changes += json.load(open(a.changes, encoding="utf-8"))
    entries_all = frozenset().union(*entries.values()) if entries else frozenset()
    results = [assess_change(c, by_id, edges, redges, pts, view, runs, entries_all) for c in changes]

    # 結び付きの統計
    elements = [(t["name"], e["key"]) for t in index["terminals"] for e in t["elements"] if not t.get("like")]
    linked = [k for k in elements if el_links.get(k)]
    sure = [k for k in elements if any("確実" in w for w in el_links.get(k, {}).values())]
    events = [(t["name"], e["name"]) for t in index["terminals"] for e in t["events"]]
    ev_linked = [k for k in events if ev_links.get(k)]
    pts_linked = [k for k, p in pts.items() if p["units"] or p.get("always")]
    stats = {
        "units": len(units), "edges": sum(len(v) for v in edges.values()),
        "cross_process_edges": sorted({w for w in why.values()}),
        "elements": len(elements), "elements_linked": len(linked), "elements_linked_sure": len(sure),
        "elements_unlinked": sorted(f"{t}.{e}" for t, e in elements if (t, e) not in linked),
        "events": len(events), "events_linked": len(ev_linked),
        "points": len(pts), "points_linked": len(pts_linked),
        "points_by_kind": dict(collections.Counter(p["kind"] for p in pts.values())),
        "terminal_dirs": tdirs,
    }
    exp = eval_expect(a.source) if a.bugs else {}
    score = []
    for r in results:
        if r["key"] in exp:
            e = set(exp[r["key"]])
            p = set(r["plan"])
            score.append({"bug": r["key"], "expected": sorted(e), "plan": r["plan"], "min_cover": r["min_cover"],
                          "recall": len(e & p) / len(e), "missed": sorted(e - p), "plan_size": len(p)})
    out = {"stats": stats, "scenarios": {s: {"launched": v["launched"], "runs_units": len(v["runs"]), "observed": len(v["observed"])} for s, v in view.items()},
           "changes": results, "score": score}
    json.dump(out, open(a.out + ".json", "w", encoding="utf-8"), ensure_ascii=False, indent=1)
    write_md(out, a.out + ".md", len(index["scenarios"]))
    if score:
        rec = sum(s["recall"] for s in score) / len(score)
        size = sum(s["plan_size"] for s in score) / len(score)
        print(f"bugs {len(score)}: mean recall {rec:.2f}, mean plan size {size:.1f}/{len(index['scenarios'])}, "
              f"all caught {sum(1 for s in score if s['recall'] == 1)}/{len(score)}")
    print(f"elements linked {len(linked)}/{len(elements)} (sure {len(sure)}), events {len(ev_linked)}/{len(events)}, points linked {len(pts_linked)}/{len(pts)}")


def write_md(out, path, nscen):
    s = out["stats"]
    L = ["# 縦の 1 本: StateScope のサンプル（試作の出力・機械の下書き）", "",
         f"- 部品 {s['units']}・辺 {s['edges']}（プロセスをまたぐ: {', '.join(s['cross_process_edges'])}）",
         f"- 要素 {s['elements']} のうち結び付いた {s['elements_linked']}（確実 {s['elements_linked_sure']}）。結び付かない: {', '.join(s['elements_unlinked']) or 'なし'}",
         f"- 出来事 {s['events']} のうち結び付いた {s['events_linked']}、確認点 {s['points']} のうち部品に結び付いた {s['points_linked']}（{s['points_by_kind']}）", ""]
    if out["score"]:
        L += ["## 仕込みのバグを「変更」に見立てた選別（eval.ps1 の $Expect と比べる）", "",
              "| バグ | 見つけるはずのシナリオ | 選んだシナリオ（流す） | 最小の組 | 取りこぼし |", "|---|---|---|---|---|"]
        for x in out["score"]:
            L.append(f"| {x['bug']} | {', '.join(x['expected'])} | {len(x['plan'])}/{nscen}: {', '.join(x['plan'])} | {', '.join(x['min_cover'])} | {', '.join(x['missed']) or '—'} |")
        L.append("")
    L += ["## 変更ごとの過不足", ""]
    for r in out["changes"]:
        L.append(f"### {r['key']} — {r['title']}")
        L.append(f"- 変えた部品: {', '.join(u.split('|')[-1] for u in r['units'])}／影響する部品 {r['affected_units']}・確認点 {len(r['affected_points'])}（直接 {len(r['direct_points'])}）")
        L.append(f"- 流す: {', '.join(r['plan']) or 'なし'}／実行はするが見ない: {', '.join(r['runs_but_does_not_observe']) or 'なし'}／過剰（流さなくてよい）: {len(r['excess'])}")
        kinds = collections.Counter(f["kind"] for f in r["findings"])
        L.append(f"- 指摘: {dict(kinds) or 'なし'}")
        for f in [f for f in r["findings"] if f["kind"] != "実行の記録なし"][:6]:
            L.append(f"  - {f['kind']}: {f.get('point') or f.get('scenario') or ''} {f.get('detail', '')}")
        L.append("")
    open(path, "w", encoding="utf-8").write("\n".join(L) + "\n")


if __name__ == "__main__":
    sys.exit(main())
