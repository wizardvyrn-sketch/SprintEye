"""使い捨て: 本文に書かれた明示の参照（Q の ID・仕様書の未決番号 U-xx-n・機能 ID）で、協議同士・協議と機能がどこまでつながるか。台帳は読むだけ。"""
import pathlib
import re
import sys
import collections

import yaml

L = pathlib.Path(sys.argv[1])
qs = {}
for f in sorted((L / "discussions").glob("Q*.yml")):
    d = yaml.safe_load(f.read_text(encoding="utf-8"))
    qs[d["id"]] = d
feats = {}
for f in sorted((L / "features").glob("F*.yml")):
    d = yaml.safe_load(f.read_text(encoding="utf-8"))
    feats[d["id"]] = d


def text(q):
    parts = [q.get("title", ""), q.get("question", "") or "", q.get("answer", "") or ""]
    for a in q.get("alternatives", []) or []:
        parts += [a.get("summary", ""), a.get("pros", "") or "", a.get("cons", "") or ""]
    dc = q.get("decision") or {}
    parts.append(dc.get("note", "") or "")
    return " ".join(parts)


ucode = {}
for i, q in qs.items():
    for m in re.findall(r"U-\d{2}-\d+", q["title"]):
        ucode[m] = i
print("U 番号を見出しに持つ協議:", len(ucode))
edges = []
for i, q in qs.items():
    t = text(q)
    for m in set(re.findall(r"U-\d{2}-\d+", t)):
        if m in ucode and ucode[m] != i:
            edges.append((i, ucode[m], m))
    for m in set(re.findall(r"Q\d{4}_\d{3}", t)):
        if m in qs and m != i:
            edges.append((i, m, m))
print("協議 → 協議の明示の参照:", len(edges), "本")
RES = {"決定", "回答済み（決定不要）"}
op_to_res = [(a, b) for a, b, _ in edges if qs[a]["status"] not in RES and qs[b]["status"] in RES]
res_to_op = [(a, b) for a, b, _ in edges if qs[a]["status"] in RES and qs[b]["status"] not in RES]
print("  未決が、解決済みを参照:", len(op_to_res), "本（未決", len({a for a, _ in op_to_res}), "件）")
print("  解決済みが、未決を参照:", len(res_to_op), "本（未決", len({b for _, b in res_to_op}), "件）")
for a, b in op_to_res[:6]:
    print("   ", a, qs[a]["title"][:24], "→", b, qs[b]["title"][:24], "(", qs[b]["status"], ")")
fm = collections.Counter()
for i, q in qs.items():
    for m in set(re.findall(r"F\d{4}_\d{3}", text(q))):
        fm[i] += 1
print("本文に機能 ID を書いている協議:", len(fm))
# refs が決まっている協議のうち、決定の採用案の本文が別の未決の見出しの語を含むか（固有の語＝英数字 3 文字以上）
tok = lambda s: set(re.findall(r"[A-Za-z][A-Za-z0-9_\-]{2,}", s))
hit = 0
tot = 0
for o, q in qs.items():
    if q["status"] in RES:
        continue
    tot += 1
    to = tok(q["title"] + (q.get("question") or ""))
    for r, p in qs.items():
        if p["status"] in RES and (to & tok(text(p)) - {"the", "and", "for", "SprintEye", "TraceLoop", "trace", "YAML"}):
            hit += 1
            break
print("固有の英数字の語を共有する解決済みがある未決:", hit, "/", tot)
