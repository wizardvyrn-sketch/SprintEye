"""使い捨ての見積もり: 台帳の協議（Q）から、解決済みの情報で何が見つけられるかを、機械的な手がかりだけで数える。台帳は読むだけ。"""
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
crs = {}
for f in sorted((L / "changes").glob("C*.yml")):
    d = yaml.safe_load(f.read_text(encoding="utf-8"))
    crs[d["id"]] = d

RESOLVED = {"決定", "回答済み（決定不要）"}
OPEN = {"未回答", "案提示・決定待ち"}
by = collections.Counter(q["status"] for q in qs.values())
print("協議", len(qs), dict(by))


def text(q):
    parts = [q.get("title", ""), q.get("question", "") or "", q.get("answer", "") or ""]
    for a in q.get("alternatives", []) or []:
        parts += [a.get("summary", ""), a.get("pros", "") or "", a.get("cons", "") or ""]
    return " ".join(parts)


def grams(s):
    s = re.sub(r"[\s、。，．・（）()「」『』:：;；/／\-_ー]+", "", s)
    return {s[i:i + 2] for i in range(len(s) - 1)}


def jac(a, b):
    return len(a & b) / len(a | b) if a and b else 0.0


G = {i: grams(text(q)) for i, q in qs.items()}
refs = {i: {r["to"] for r in (q.get("refs") or [])} for i, q in qs.items()}
ids_in_text = {i: set(re.findall(r"Q\d{4}_\d{3}|U-\d{2}-\d+|F\d{4}_\d{3}", text(q))) for i, q in qs.items()}

# --- 1) 構造だけで分かること ---
open_ids = [i for i, q in qs.items() if q["status"] in OPEN]
res_ids = [i for i, q in qs.items() if q["status"] in RESOLVED]
print("\n[構造] 未決", len(open_ids), "/ 解決済み", len(res_ids))
shared = {o: [r for r in res_ids if refs[o] & refs[r]] for o in open_ids}
print("  同じ機能（refs）を持つ解決済みがある未決:", sum(1 for v in shared.values() if v), "件（平均", round(sum(len(v) for v in shared.values()) / max(1, len(open_ids)), 1), "件）")
par = [(i, q["parent"]) for i, q in qs.items() if q.get("parent")]
print("  親子:", len(par), "組。親が解決済みで子が未決:", sum(1 for c, p in par if p in qs and qs[p]["status"] in RESOLVED and qs[c]["status"] in OPEN))
blocked = collections.defaultdict(list)
for c in crs.values():
    for it in c.get("items", []) or []:
        for w in it.get("waiting_for", []) or []:
            blocked[w].append(it["id"])
print("  止めているアイテムがある未決:", sum(1 for o in open_ids if o in blocked), "件")
print("  本文に他の ID（Q・U・F）を書いている協議:", sum(1 for v in ids_in_text.values() if v), "件")

# --- 2) 語の重なりで、未決に近い解決済みを探す（上位） ---
print("\n[語の重なり（2 文字組の Jaccard）] 未決ごとの最も近い解決済み（上位 8）")
rows = []
for o in open_ids:
    best = sorted(((jac(G[o], G[r]), r) for r in res_ids), reverse=True)[:1]
    if best:
        rows.append((best[0][0], o, best[0][1]))
for s, o, r in sorted(rows, reverse=True)[:8]:
    print(f"  {s:.2f}  {o} {qs[o]['title'][:28]}  ←  {r} {qs[r]['title'][:28]}（{qs[r]['status']}）")
dist = [s for s, _, _ in rows]
if dist:
    print("  分布: 最大", round(max(dist), 2), "/ 中央", round(sorted(dist)[len(dist) // 2], 2), "/ 0.15 以上", sum(1 for x in dist if x >= 0.15), "件")

# --- 3) 構造の不整合（今の検査に無いもの） ---
print("\n[新しく検査できそうな不整合]")
n1 = [(c, p) for c, p in par if p in qs and qs[p]["status"] in {"取り下げ"} and qs[c]["status"] in OPEN]
print("  親が取り下げなのに子が未決:", len(n1))
n2 = [i for i, q in qs.items() if q["status"] == "決定" and sum(1 for a in q.get("alternatives", []) or [] if a.get("outcome") == "採用") != 1]
print("  決定なのに『採用』の案が 1 つでない:", len(n2), n2[:5])
n3 = []
for c in crs.values():
    qset = set(c.get("questions", []) or [])
    for it in c.get("items", []) or []:
        for w in it.get("waiting_for", []) or []:
            if w not in qset:
                n3.append((it["id"], w))
print("  待ちの協議が変更要求の questions に無い:", len(n3))
n4 = [i for i, q in qs.items() if q["status"] in OPEN and not (q.get("refs") or []) and not q.get("parent")]
print("  機能にも親にも結び付いていない未決:", len(n4))
n5 = [c["id"] for c in crs.values() if c.get("status") in {"完了"} and any(qs.get(x, {}).get("status") in OPEN for x in c.get("questions", []) or [])]
print("  完了した変更要求に未決の協議が残る:", len(n5))
