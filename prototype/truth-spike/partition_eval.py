#!/usr/bin/env python3
"""機能候補のまとめ方の物差し（R-15、U-04-3、使い捨て）。

機能候補（関数のまとまり）の良さを、**人が付けた正解なしで**測る。考え方: 良い機能の分け方なら、**1 つの機能拡張で変わる関数
（実際のコミットの正解）が、少数の機能候補に収まる**。親の版の関数を候補に分け、そのコミットで変わった関数が入った候補を数える。
  top3 の取り込み = 変更された関数のうち、変更が最も多く入った上位 3 候補に入った割合（高いほど収まる）
  top3 の大きさ   = その 3 候補が全関数に占める割合（小さいほど絞れている）
  lift            = 取り込み ÷ 大きさ（1 ならランダム。大きいほど、小さい候補に変更が集まる）
分け方（関数をちょうど 1 つの候補に入れる）:
  type    型ごと（基準）          file   ファイルごと（基準）
  nearest 入口から最も近いもの（呼び出しの向き。届かないものは型ごと）
  hub3    nearest + 共有関数（被呼び出し 12 以上）を「共通」に外し、距離 3 まで
  merge   hub3 + 共有するデータが近い（Jaccard 0.3 以上）入口の候補を結合
  label   呼び出し + 共有データのグラフのラベル伝播（コミュニティ）
使い方: python partition_eval.py <features のフォルダ>[,<フォルダ>...] <sha,sha,...>
出力に関数名は含めない。
"""
import collections
import json
import pathlib
import statistics
import sys

HUB = 12


def load(dirs, shas):
    out = {}
    for sha in shas:
        for d in dirs:
            p = pathlib.Path(d) / f"{sha}.json"
            if p.exists():
                out[sha] = json.loads(p.read_text(encoding="utf-8"))
                break
    return out


def indeg(n, edges):
    c = collections.Counter()
    for a, b in edges:
        c[b] += 1
    return c


def by_key(ms, key):
    g = collections.defaultdict(list)
    for i, m in enumerate(ms):
        g[m[key]].append(i)
    return list(g.values())


def nearest(ms, edges, hub=False, depth=None):
    n = len(ms)
    deg = indeg(n, edges)
    out = collections.defaultdict(list)
    for a, b in edges:
        out[a].append(b)
    entries = [i for i, m in enumerate(ms) if m["entry"]]
    label = {i: i for i in entries}
    frontier = list(entries)
    d = 0
    while frontier and (depth is None or d < depth):
        d += 1
        nxt = []
        for i in frontier:
            for j in sorted(out[i]):
                if j in label or (hub and deg[j] >= HUB):
                    continue
                label[j] = label[i]
                nxt.append(j)
        frontier = nxt
    groups = collections.defaultdict(list)
    rest = []
    for i in range(n):
        if i in label:
            groups[("e", label[i])].append(i)
        elif hub and deg[i] >= HUB:
            groups[("common",)].append(i)
        else:
            rest.append(i)
    for i in rest:   # 届かないものは型ごと
        groups[("t", ms[i]["type"])].append(i)
    return list(groups.values()), groups


def merge_by_data(ms, groups_dict, thr=0.3):
    keys = [k for k in groups_dict if k[0] == "e"]
    data = {k: {x for i in groups_dict[k] for x in ms[i]["dataSet"]} for k in keys}
    parent = {k: k for k in keys}

    def find(k):
        while parent[k] != k:
            parent[k] = parent[parent[k]]
            k = parent[k]
        return k
    for a in range(len(keys)):
        for b in range(a + 1, len(keys)):
            A, B = data[keys[a]], data[keys[b]]
            if A and B and len(A & B) / len(A | B) >= thr:
                parent[find(keys[a])] = find(keys[b])
    merged = collections.defaultdict(list)
    for k, v in groups_dict.items():
        merged[find(k) if k[0] == "e" else k].extend(v)
    return list(merged.values())


def label_prop(ms, edges, iters=10):
    n = len(ms)
    nb = [set() for _ in range(n)]
    for a, b in edges:
        nb[a].add(b); nb[b].add(a)
    users = collections.defaultdict(list)
    for i, m in enumerate(ms):
        for x in m["dataSet"]:
            users[x].append(i)
    for x, us in users.items():
        if 2 <= len(us) <= 8:   # 共有する関数が少ないデータだけ辺にする（巨大な共有は区別にならない）
            for a in us:
                for b in us:
                    if a != b:
                        nb[a].add(b)
    lab = list(range(n))
    for _ in range(iters):
        changed = False
        for i in range(n):
            if not nb[i]:
                continue
            cnt = collections.Counter(lab[j] for j in nb[i])
            best = max(cnt.items(), key=lambda kv: (kv[1], -kv[0]))[0]
            if cnt[lab[i]] < cnt[best]:
                lab[i] = best; changed = True
        if not changed:
            break
    g = collections.defaultdict(list)
    for i in range(n):
        g[lab[i]].append(i)
    return list(g.values())


def hybrid(ms, edges, big=25, minsz=3):
    """型ごと。ただし大きい型（big 関数以上。画面のコードビハインドなど）は、入口から最も近いもの（hub3）で細かく分ける。"""
    _, gd = nearest(ms, edges, hub=True, depth=3)
    lab = {}
    for k, v in gd.items():
        for i in v:
            lab[i] = k
    out = []
    for g in by_key(ms, "type"):
        if len(g) < big:
            out.append(g)
        else:
            sub = collections.defaultdict(list)
            for i in g:
                sub[lab.get(i, ("rest",))].append(i)
            # 小さすぎる候補（minsz 未満）は、その型の残りにまとめ直す（1〜2 関数の候補は機能として読めない）
            small = [k for k, v in sub.items() if len(v) < minsz]
            for k in small:
                sub[("rest",)].extend(sub.pop(k)) if k != ("rest",) else None
            out.extend(v for v in sub.values() if v)
    return out


def cap_at(ms, groups, frac):
    """分けた候補のうち、変更の密度の高いものから、全関数の frac まで選んだときに取り込める変更の割合（候補の分け方がどれだけ変更を集められるかの上限）。"""
    n = len(ms)
    truth = {i for i, m in enumerate(ms) if m["truth"]}
    scored = []
    for g in groups:
        t = sum(1 for i in g if i in truth)
        if t:
            scored.append((t / len(g), t, len(g)))
    scored.sort(reverse=True)
    got = size = 0
    for d, t, sz in scored:
        if size + sz > frac * n:
            continue
        got += t; size += sz
    return got / len(truth)


def metrics(ms, groups):
    n = len(ms)
    sizes = sorted((len(g) for g in groups), reverse=True)
    truth = {i for i, m in enumerate(ms) if m["truth"]}
    gid = {i: k for k, g in enumerate(groups) for i in g}
    cnt = collections.Counter(gid[i] for i in truth)
    top = [k for k, _ in cnt.most_common(3)]
    cap = sum(cnt[k] for k in top) / len(truth)
    size = sum(len(groups[k]) for k in top) / n
    return {"groups": len(groups), "max_share": sizes[0] / n, "median": statistics.median(sizes), "singletons": sum(1 for s in sizes if s == 1),
            "touched": len(cnt), "cap3": cap, "size3": size, "lift": cap / size, "cap10": cap_at(ms, groups, 0.10), "cap20": cap_at(ms, groups, 0.20)}


def main():
    dirs, shas = sys.argv[1].split(","), sys.argv[2].split(",")
    cases = load(dirs, shas)
    rules = ["type", "file", "nearest", "hub3", "merge", "label", "hybrid"]
    res = {r: [] for r in rules}
    ents = []
    for sha, j in cases.items():
        ms, edges = j["methods"], j["edges"]
        ents.append((sum(1 for m in ms if m["entry"]), len(ms)))
        res["type"].append(metrics(ms, by_key(ms, "type")))
        res["file"].append(metrics(ms, by_key(ms, "file")))
        res["nearest"].append(metrics(ms, nearest(ms, edges)[0]))
        g3, gd = nearest(ms, edges, hub=True, depth=3)
        res["hub3"].append(metrics(ms, g3))
        res["merge"].append(metrics(ms, merge_by_data(ms, gd)))
        res["label"].append(metrics(ms, label_prop(ms, edges)))
        res["hybrid"].append(metrics(ms, hybrid(ms, edges)))
    print(f"{len(cases)} 件の親の版（関数 {min(n for _, n in ents)}〜{max(n for _, n in ents)}、入口 {min(e for e, _ in ents)}〜{max(e for e, _ in ents)}）")
    print(f"{'分け方':8} {'候補の数':>8} {'最大の割合':>10} {'中央値':>6} {'1 件だけ':>8} | {'変更が入った候補':>14} | {'上位3の取り込み':>13} {'上位3の大きさ':>12} {'lift':>6} | 全体の10%で {'20%':>5}で")
    for r in rules:
        a = res[r]
        mean = lambda k: sum(x[k] for x in a) / len(a)
        print(f"{r:8} {mean('groups'):8.0f} {100 * mean('max_share'):9.0f}% {statistics.mean(x['median'] for x in a):6.1f} {mean('singletons'):8.0f} | {mean('touched'):14.1f} | {100 * mean('cap3'):12.0f}% {100 * mean('size3'):11.0f}% {mean('lift'):6.2f} | {100 * mean('cap10'):9.0f}% {100 * mean('cap20'):5.0f}%")
    print("\n件ごとの lift: " + "  ".join(f"{r} " + "/".join(f"{x['lift']:.1f}" for x in res[r]) for r in ("file", "hub3", "hybrid")))


if __name__ == "__main__":
    main()
