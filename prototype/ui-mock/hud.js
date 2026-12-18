'use strict';
/* システムマップ（HUD）: 現システムの要素（機能・データ）を「泡」で、連なる開発アイテム・協議・検査事項を「衛星」で描く。
   要素を選ぶと右のパネルに詳細とステータス。app.js より先に読み込む（関数宣言だけ。実行時に app.js の S・D などを参照する）。 */

const HW = 1100, HH = 980, TAU = Math.PI * 2;
const hudInit = () => ({
  sel: null, cr: 'all', t: 0, paused: false, vb: null, pos: null, fpos: null, prev: null, legend: false, model: null,
  logOpen: true, logf: 'all', onlyOpen: false, ax: { x: 'free', y: 'free' }, lane: null, lanes: null, bounds: { x: 0, y: 0, w: 1100, h: 980 }, target: null, pendingTween: false, needFit: true, fromVb: null,
  layers: { data: true, items: true, q: true, t: false, closedq: false, infer: true },
  anim: !(window.matchMedia && matchMedia('(prefers-reduced-motion: reduce)').matches),
});
const HS = () => S.hud || (S.hud = hudInit());
const hHash = s => { let h = 7; for (const c of String(s)) h = (h * 31 + c.charCodeAt(0)) % 9973; return h / 9973; };
const hFS = f => { const en = String(f.entry).split(' + ')[0]; return CALLS[en] ? reach(en, 0, 0, new Set()).members.length : 8; };
const hNames = ['実装', '検査事項', 'テスト結果', '人の確認', '協議'];
const hClean = t => String(t).replace(/^[✔✖⚠○⚖—\s]+/, '');

// ---------- 泡（機能・データ）の配置 ----------
function hudHosts() {
  const hs = [];
  D.FEATURES.forEach(f => hs.push({ id: f.id, type: 'F', r: 27 + Math.min(19, hFS(f) * .85), f }));
  DATA_NODES.forEach(d => hs.push({ id: d.id, type: 'D', r: 17 + Math.min(12, EDGES.filter(e => e[1] === d.id).length * 2.4), d }));
  return hs;
}
const hOcc = h => h.type === 'F' ? h.r + 62 : h.r + 22;
function hudLayout(hosts) {
  const st = HS(), fresh = !st.fpos, pos = st.fpos || (st.fpos = {});
  const missing = hosts.filter(h => !pos[h.id]); if (!missing.length) return;
  let k = 0;
  missing.forEach(h => { const a = k++ * 2.4 + .5, rx = h.type === 'F' ? 340 : 150, ry = h.type === 'F' ? 280 : 120; pos[h.id] = { x: HW / 2 + rx * Math.cos(a), y: HH / 2 + 70 + ry * Math.sin(a) }; });
  const free = new Set(fresh ? hosts.map(h => h.id) : missing.map(h => h.id));
  const links = EDGES.filter(e => pos[e[0]] && pos[e[1]]).map(e => ({ a: e[0], b: e[1], L: e[1].startsWith('F') ? 250 : 230 }));
  const N = 900;
  for (let it = 0; it < N; it++) {
    const al = 1 - it / N, f = {}; hosts.forEach(h => f[h.id] = { x: 0, y: 0 });
    for (let i = 0; i < hosts.length; i++) for (let j = i + 1; j < hosts.length; j++) {
      const A = hosts[i], B = hosts[j], pa = pos[A.id], pb = pos[B.id];
      let dx = pb.x - pa.x, dy = pb.y - pa.y; const d = Math.hypot(dx, dy) || .01; dx /= d; dy /= d;
      const min = hOcc(A) + hOcc(B); let push = 60000 / (d * d); if (d < min) push += (min - d) * .35;
      f[A.id].x -= dx * push; f[A.id].y -= dy * push; f[B.id].x += dx * push; f[B.id].y += dy * push;
    }
    links.forEach(l => {
      const pa = pos[l.a], pb = pos[l.b]; const dx = pb.x - pa.x, dy = pb.y - pa.y, d = Math.hypot(dx, dy) || .01, s = (d - l.L) * .012;
      f[l.a].x += dx / d * s; f[l.a].y += dy / d * s; f[l.b].x -= dx / d * s; f[l.b].y -= dy / d * s;
    });
    hosts.forEach(h => {
      if (!free.has(h.id)) return; const p = pos[h.id], o = hOcc(h);
      f[h.id].x += (HW / 2 - p.x) * .004; f[h.id].y += (HH / 2 + 70 - p.y) * .004;
      p.x += Math.max(-14, Math.min(14, f[h.id].x)) * al; p.y += Math.max(-14, Math.min(14, f[h.id].y)) * al;
      p.x = Math.max(o + 30, Math.min(HW - o - 30, p.x)); p.y = Math.max(o + 215, Math.min(HH - o - 62, p.y));
    });
  }
}


// ---------- 配置の軸（データ軸／機能軸）----------
// 力学配置（fpos）は「自由」のときの位置。軸を選ぶと、列（横軸）と行（縦軸）に整理した位置を別に計算して重ねる。
const H_KIND_ORDER = ['共有変数', 'ファイル', 'DBの表', '設定キー'];
const H_AX_X = { free: '自由（関係で配置）', data: 'データ（主に触るもの）', kind: 'データの種類' };
const H_AX_Y = { free: '自由（関係で配置）', layer: '機能の層（呼び出し関係）', health: '健全度', change: '変更の関わり' };
const H_PRESETS = [['free', '自由', 'free', 'free'], ['data', 'データ軸', 'data', 'free'], ['layer', '機能軸', 'free', 'layer'], ['grid', '格子', 'data', 'layer']];
const H_AX_HINT = { x: { free: '', data: '横：機能が主に触るデータごとの列（データは列の下端＝土台）', kind: '横：主に触るデータの種類ごとの列' }, y: { free: '', layer: '縦：呼び出し関係の層（上＝入口側、下＝共通側）', health: '縦：健全度（上ほど要対応）', change: '縦：変更の関わり（上＝未了のアイテムあり）' } };
function hudPrimaryData(fid) {                       // 主に触るデータ: 書く＞読む、確実＞推定 の重みが最大のもの
  let best = null, score = -1;
  EDGES.forEach(([a, b, t, c]) => { if (a !== fid || !b.startsWith('D')) return; const w = (t === '書く' ? 3 : 2) * (c === '推定' ? 1 : 2); if (w > score) { score = w; best = b; } });
  return best;
}
function hudLayerMap() {                             // 機能の層: 呼ばれない機能 = 0、呼び出し元の層 + 1 の最大値
  const callers = {}; EDGES.forEach(([a, b, t]) => { if (t === '呼び出し' && b.startsWith('F')) (callers[b] = callers[b] || []).push(a); });
  const memo = {}, dep = (f, seen) => { if (memo[f] !== undefined) return memo[f]; if (seen.has(f)) return 0; const s2 = new Set(seen).add(f), c = callers[f] || []; return (memo[f] = c.length ? 1 + Math.max(...c.map(x => dep(x, s2))) : 0); };
  D.FEATURES.forEach(f => dep(f.id, new Set())); return memo;
}
function hudColKey(h) {
  const m = HS().ax.x; if (m === 'free') return null;
  const p = h.type === 'D' ? h.id : hudPrimaryData(h.id); if (m === 'data') return p || 'none';
  return p ? DATA_NODES.find(n => n.id === p).kind : 'none';
}
function hudRowKey(h, L) {
  const m = HS().ax.y; if (m === 'free') return null; if (h.type === 'D') return 'D';
  if (m === 'layer') return L[h.id] ?? 0; if (m === 'health') return hudHealth(h.f).health;
  const its = ITEMS().filter(x => x.item.f === h.id); return its.length ? (its.some(x => !['確認済み', '対象外'].includes(x.item.status)) ? 'open' : 'done') : 'none';
}
function hudAxisDefs(hosts, L) {
  const ax = HS().ax; let cols = null, rows = null;
  if (ax.x !== 'free') {
    const used = new Set(hosts.map(hudColKey));
    const order = ax.x === 'data' ? [...DATA_NODES].sort((a, b) => H_KIND_ORDER.indexOf(a.kind) - H_KIND_ORDER.indexOf(b.kind) || a.id.localeCompare(b.id)).map(d => d.id) : H_KIND_ORDER;
    cols = [...order, 'none'].filter(k => used.has(k)).map(k => { const d = DATA_NODES.find(n => n.id === k); return { key: k, label: k === 'none' ? 'データなし' : ax.x === 'data' ? d.name : k, sub: k === 'none' ? '' : ax.x === 'data' ? d.kind : '' }; });
  }
  if (ax.y !== 'free') {
    const used = new Set(hosts.map(h => hudRowKey(h, L))), maxL = Math.max(0, ...Object.values(L));
    const order = ax.y === 'layer' ? Array.from({ length: maxL + 1 }, (_, i) => i) : ax.y === 'health' ? ['bad', 'warn', 'ok'] : ['open', 'done', 'none'];
    const lab = { bad: '要対応', warn: '要確認', ok: '良好', open: '未了のアイテムあり', done: 'アイテムはすべて完了', none: '変更の対象外', D: 'データ（土台）' };
    rows = [...order, 'D'].filter(k => used.has(k)).map(k => ({ key: k, label: ax.y === 'layer' && k !== 'D' ? `L${k} ${k === 0 ? '入口側' : k === maxL ? '共通側' : '中間'}` : lab[k], sub: ax.y === 'layer' && k !== 'D' ? (k === 0 ? '呼ぶ側' : k === maxL ? '呼ばれる側' : '') : '' }));
  }
  return { cols, rows };
}
function hudBoundsOf(pos, hosts) {
  let x0 = 1e9, y0 = 1e9, x1 = -1e9, y1 = -1e9;
  hosts.forEach(h => { const p = pos[h.id], o = h.type === 'F' ? h.r + 62 : h.r + 24; x0 = Math.min(x0, p.x - o); x1 = Math.max(x1, p.x + o); y0 = Math.min(y0, p.y - o); y1 = Math.max(y1, p.y + o + (h.type === 'F' ? 48 : 30)); });
  return { x: x0 - 30, y: y0 - 30, w: x1 - x0 + 60, h: y1 - y0 + 60 };
}
const hudInsets = () => { const nar = $('#app')?.classList.contains('narrow'); return { top: nar ? 250 : 205, bot: nar ? 70 : 28, left: nar ? 96 : 244, right: 16 }; };
function hudFitVB(b, cw, ch) {                       // 手前に浮かぶパネル（左のナビ・配置、上の操作バー）を避けて、内容を全体表示に収める
  const I = hudInsets(), aw = Math.max(200, cw - I.left - I.right), ah = Math.max(200, ch - I.top - I.bot), k = Math.min(aw / b.w, ah / b.h, 1.3);
  return { x: b.x - (I.left + (aw - b.w * k) / 2) / k, y: b.y - (I.top + (ah - b.h * k) / 2) / k, w: cw / k, h: ch / k };
}
function hudArrange(hosts) {
  const st = HS(), ax = st.ax, fp = st.fpos, pos = {};
  if (ax.x === 'free' && ax.y === 'free') { hosts.forEach(h => pos[h.id] = { ...fp[h.id] }); return { pos, lanes: null, bounds: hudBoundsOf(pos, hosts) }; }
  const occ = h => (h.type === 'F' ? h.r + 40 : h.r + 20), wd = h => (h.type === 'D' ? Math.max(2 * occ(h) + 22, 132) : 2 * occ(h) + 22), ht = h => 2 * occ(h) + (h.type === 'F' ? 52 : 36);
  const L = hudLayerMap(), { cols, rows } = hudAxisDefs(hosts, L);
  const ci = h => (cols ? cols.findIndex(c => c.key === hudColKey(h)) : 0), ri = h => (rows ? rows.findIndex(r => r.key === hudRowKey(h, L)) : 0);
  const byX = (a, b) => fp[a.id].x - fp[b.id].x, byY = (a, b) => (a.type === 'D') - (b.type === 'D') || fp[a.id].y - fp[b.id].y;
  const lanes = { cols: null, rows: null }; let W = 0, Hh = 0;
  if (cols && rows) {                                // 格子: 列 × 行のセルに並べる
    const cells = new Map(); hosts.forEach(h => { const k = ci(h) + '|' + ri(h); if (!cells.has(k)) cells.set(k, []); cells.get(k).push(h); });
    cells.forEach(l => l.sort(byX));
    const cell = (c, r) => cells.get(c + '|' + r) || [];
    const colW = cols.map((_, c) => Math.max(150, ...rows.map((_, r) => cell(c, r).reduce((s, h) => s + wd(h), 0))));
    const rowH = rows.map((_, r) => Math.max(96, ...cols.map((_, c) => Math.max(0, ...cell(c, r).map(ht)))));
    const colX = [], rowY = []; let x = 0, y = 0; colW.forEach((w, c) => { colX[c] = x; x += w + 24; }); rowH.forEach((h, r) => { rowY[r] = y; y += h + 14; });
    W = x - 24; Hh = y - 14;
    cells.forEach((l, k) => { const [c, r] = k.split('|').map(Number), tot = l.reduce((s, h) => s + wd(h), 0), mo = Math.max(...l.map(occ)); let sx = colX[c] + (colW[c] - tot) / 2; l.forEach(h => { pos[h.id] = { x: sx + wd(h) / 2, y: rowY[r] + mo + 6 }; sx += wd(h); }); });
    lanes.cols = cols.map((c, i) => ({ ...c, x0: colX[i] - 12, x1: colX[i] + colW[i] + 12 })); lanes.rows = rows.map((r, i) => ({ ...r, y0: rowY[i] - 7, y1: rowY[i] + rowH[i] + 7 }));
  } else if (cols) {                                 // 横軸だけ: 列ごとに縦に積む（高くなったら列を折り返す）
    const lists = cols.map(() => []); hosts.forEach(h => lists[ci(h)].push(h)); lists.forEach(l => l.sort(byY));
    const HMAX = 540, subs = lists.map(l => { const out = []; let cur = [], hh = 0; l.forEach(h => { if (cur.length && hh + ht(h) > HMAX) { out.push(cur); cur = []; hh = 0; } cur.push(h); hh += ht(h) + 8; }); if (cur.length) out.push(cur); return out; });
    const subW = subs.map(ss => ss.map(sub => Math.max(150, ...sub.map(wd)))), colW = subW.map(ws => ws.reduce((p, q) => p + q, 0) + 10 * (ws.length - 1));
    let x = 0; const colX = colW.map(w => { const v = x; x += w + 24; return v; }); W = x - 24;
    subs.forEach((ss, c) => { let sx = colX[c]; ss.forEach((sub, k) => { let y = 0; sub.forEach(h => { pos[h.id] = { x: sx + subW[c][k] / 2, y: y + occ(h) + 4 }; y += ht(h) + 8; }); Hh = Math.max(Hh, y); sx += subW[c][k] + 10; }); });
    hosts.forEach(h => { if (h.type === 'D') pos[h.id].y = Hh - ht(h) + occ(h) + 4; });   // データ＝土台は下端にそろえる
    lanes.cols = cols.map((c, i) => ({ ...c, x0: colX[i] - 12, x1: colX[i] + colW[i] + 12 }));
  } else {                                           // 縦軸だけ: 行ごとに横に並べる（広くなったら行を折り返す）
    const lists = rows.map(() => []); hosts.forEach(h => lists[ri(h)].push(h)); lists.forEach(l => l.sort(byX));
    const WMAX = 1040, lines = lists.map(l => { const out = []; let cur = [], w = 0; l.forEach(h => { if (cur.length && w + wd(h) > WMAX) { out.push(cur); cur = []; w = 0; } cur.push(h); w += wd(h); }); if (cur.length) out.push(cur); return out; });
    const lineW = lines.map(ls => ls.map(ln => ln.reduce((p, h) => p + wd(h), 0))); W = Math.max(520, ...lineW.flat());
    const rowH = lines.map(ls => ls.reduce((p, ln) => p + Math.max(...ln.map(ht)) + 6, 0) + 10); let y = 0; const rowY = rowH.map(h => { const v = y; y += h + 14; return v; }); Hh = y - 14;
    lines.forEach((ls, r) => { let ly = rowY[r]; ls.forEach((ln, k) => { const mo = Math.max(...ln.map(occ)); let sx = (W - lineW[r][k]) / 2; ln.forEach(h => { pos[h.id] = { x: sx + wd(h) / 2, y: ly + mo + 6 }; sx += wd(h); }); ly += Math.max(...ln.map(ht)) + 6; }); });
    lanes.rows = rows.map((r, i) => ({ ...r, y0: rowY[i] - 7, y1: rowY[i] + rowH[i] + 7 }));
  }
  lanes.cols?.forEach((c, i) => c.members = hosts.filter(h => ci(h) === i).map(h => h.id));
  lanes.rows?.forEach((r, i) => r.members = hosts.filter(h => ri(h) === i).map(h => h.id));
  return { pos, lanes, bounds: { x: -(rows ? 215 : 50), y: -(cols ? 120 : 50), w: W + (rows ? 215 : 50) + 50, h: Hh + (cols ? 120 : 50) + 60 } };
}
function hudLaneStat(l, rich) {
  const ids = l.members || [], fs = ids.map(F).filter(Boolean), hs = fs.map(f => hudHealth(f).health);
  const bad = hs.filter(x => x === 'bad').length, warn = hs.filter(x => x === 'warn').length, dn = ids.length - fs.length, out = [];
  if (fs.length) out.push(`機能${fs.length}`); if (dn) out.push(`データ${dn}`);
  if (bad) out.push(rich ? `<span style="color:var(--h-bad)">要対応${bad}</span>` : `要対応${bad}`); if (warn) out.push(rich ? `<span style="color:var(--h-warn)">要確認${warn}</span>` : `要確認${warn}`);
  return out.join('・') || '—';
}
function hudLaneLines(l) {                              // 見出し・行ラベルの補助行
  const ids = l.members || [], fs = ids.map(F).filter(Boolean), hs = fs.map(f => hudHealth(f).health), bad = hs.filter(x => x === 'bad').length, warn = hs.filter(x => x === 'warn').length, dn = ids.length - fs.length;
  const a = [fs.length ? `機能${fs.length}` : '', dn ? `データ${dn}` : ''].filter(Boolean).join('・'), b = [bad ? `要対応${bad}` : '', warn ? `要確認${warn}` : ''].filter(Boolean).join('・');
  return [l.sub, a, b].filter(Boolean);
}
const hCut = (t, n) => (t.length > n ? t.slice(0, n) + '…' : t);
const hLines = (x, lines) => lines.map((t, i) => `<tspan x="${x}" dy="${i ? '1.3em' : 0}">${e(t)}</tspan>`).join('');
function hudLaneSet() {
  const st = HS(), Ls = st.lanes, m = st.model; if (!Ls || !st.lane || !m) return null;
  const l = ((st.lane.axis === 'x' ? Ls.cols : Ls.rows) || []).find(x => String(x.key) === st.lane.key); if (!l) return null;
  const set = new Set(l.members); m.sats.forEach(s => { if (set.has(s.host)) set.add(s.id); }); return set;
}
function hudLanesSvg() {
  const st = HS(), Ls = st.lanes, b = st.bounds; if (!Ls) return '';
  const on = (axis, k) => (st.lane && st.lane.axis === axis && st.lane.key === String(k) ? ' on' : '');
  let s = '<g class="lanes">';
  (Ls.cols || []).forEach((c, i) => {
    const cx = (c.x0 + c.x1) / 2;
    s += `<g class="lane-c${on('x', c.key)}" data-act="hudlane" data-axis="x" data-key="${c.key}" role="button" tabindex="0" aria-label="${e(c.label)}"><rect class="lane${i % 2 ? ' alt' : ''}" x="${c.x0}" y="${b.y + 24}" width="${c.x1 - c.x0}" height="${b.h - 34}"/><text class="lane-t" x="${cx}" y="${b.y + 50}" text-anchor="middle">${e(hCut(c.label, 12))}</text><text class="lane-s" x="${cx}" y="${b.y + 68}" text-anchor="middle">${hLines(cx, hudLaneLines(c))}</text></g>`;
  });
  (Ls.rows || []).forEach(r => {
    const cy = (r.y0 + r.y1) / 2, x0 = b.x + 14, x1 = b.x + b.w - 12;
    s += `<g class="lane-r${on('y', r.key)}" data-act="hudlane" data-axis="y" data-key="${r.key}" role="button" tabindex="0" aria-label="${e(r.label)}"><rect class="lane-rb" x="${x0}" y="${r.y0}" width="${x1 - x0}" height="${r.y1 - r.y0}"/><line class="lane-sep" x1="${x0}" y1="${r.y0}" x2="${x1}" y2="${r.y0}"/><text class="lane-t" x="${x0 + 12}" y="${cy - 14}">${e(hCut(r.label, 11))}</text><text class="lane-s" x="${x0 + 12}" y="${cy + 4}">${hLines(x0 + 12, hudLaneLines(r))}</text></g>`;
  });
  return s + '</g>';
}

// ---------- 衛星（開発アイテム・協議・検査事項）と線 ----------
function hudModel() {
  const st = HS(), all = hudHosts(); hudLayout(all);
  const hosts = all.filter(h => h.type === 'F' || st.layers.data), A = hudArrange(hosts);
  st.lanes = A.lanes; st.bounds = A.bounds; st.target = A.pos; st.pos = st.pos || {};
  hosts.forEach(h => { if (!st.pendingTween || !st.pos[h.id]) st.pos[h.id] = { ...A.pos[h.id] }; });   // 切り替え中は元の位置から動かす
  const hp = new Map(hosts.map(h => [h.id, h])), sats = [];
  const crs = D.CRS.filter(c => st.cr === 'all' || c.id === st.cr);
  if (st.layers.items) crs.forEach(cr => cr.items.forEach(it => {
    const hid = it.d && hp.has(it.d) ? it.d : hp.has(it.f) ? it.f : null;
    if (hid) sats.push({ id: it.id, type: 'I', host: hid, item: it, crIdx: D.CRS.indexOf(cr) });
  }));
  if (st.layers.q) D.QS.forEach(q => {
    if (st.cr !== 'all' && !CR(st.cr).qs.includes(q.id)) return;
    if (!(isOpenQ(q) || q.status === '保留' || st.layers.closedq)) return;
    const hid = q.refs.find(r => hp.has(r)); if (hid) sats.push({ id: q.id, type: 'Q', host: hid, q });
  });
  if (st.layers.t) D.TESTS.forEach(t => { if (hp.has(t.f)) sats.push({ id: t.id, type: 'T', host: t.f, t }); });
  const groups = {}; sats.forEach(s => (groups[s.host + s.type] = groups[s.host + s.type] || []).push(s));
  Object.values(groups).forEach(g => g.forEach((s, i) => { s.idx = i; s.n = g.length; }));
  const shown = new Set([...hosts.map(h => h.id), ...sats.map(s => s.id)]);
  const m = { hosts, hp, sats, sp: new Map(sats.map(s => [s.id, s])), shown, pos: st.pos };
  return (st.model = m);
}
function satPos(s, t, m) {
  const h = m.hp.get(s.host), p = m.pos[s.host], base = hHash(s.host) * TAU;
  const c = s.type === 'I' ? { R: h.r + 25 + (s.n > 8 && s.idx % 2 ? 15 : 0), sp: .05, off: 0 } : s.type === 'Q' ? { R: h.r + 62, sp: -.03, off: 1.3 } : { R: h.r + 11, sp: .09, off: .6 };
  const a = base + c.off + s.idx * TAU / s.n + t * c.sp;
  return { x: p.x + c.R * Math.cos(a), y: p.y + c.R * Math.sin(a), a, R: c.R };
}

// 関連する要素（強調・ホバー用）
function hudNeighbors(id) {
  const m = HS().model, nb = new Set([id]); if (!m) return nb;
  const host = m.hp.get(id), sat = m.sp.get(id);
  if (host) {
    EDGES.forEach(e => { if (e[0] === id) nb.add(e[1]); if (e[1] === id) nb.add(e[0]); });
    m.sats.forEach(s => { if (s.host === id) { nb.add(s.id); if (s.type === 'I') s.item.waiting.forEach(q => nb.add(q)); } });
  }
  if (sat) {
    nb.add(sat.host);
    if (sat.type === 'I') { sat.item.waiting.forEach(q => nb.add(q)); if (sat.item.decidedBy) nb.add(sat.item.decidedBy.slice(0, 10)); if (sat.item.test) nb.add(sat.item.test); }
    if (sat.type === 'Q') ITEMS().forEach(x => { if (x.item.waiting.includes(id) || (x.item.decidedBy || '').startsWith(id)) nb.add(x.item.id); });
  }
  return nb;
}

// ---------- 描画部品 ----------
const polar = (r, deg) => [r * Math.cos((deg - 90) * Math.PI / 180), r * Math.sin((deg - 90) * Math.PI / 180)];
function arcPath(r, a0, a1) { const [x0, y0] = polar(r, a0), [x1, y1] = polar(r, a1); return `M ${x0.toFixed(1)} ${y0.toFixed(1)} A ${r} ${r} 0 ${a1 - a0 > 180 ? 1 : 0} 1 ${x1.toFixed(1)} ${y1.toFixed(1)}`; }
const hexPts = r => [0, 1, 2, 3, 4, 5].map(i => { const a = (i * 60 - 30) * Math.PI / 180; return `${(r * Math.cos(a)).toFixed(1)},${(r * Math.sin(a)).toFixed(1)}`; }).join(' ');
const hGlyph = { '共有変数': '◈', 'ファイル': '▤', 'DBの表': '▥', '設定キー': '◇' };
const hSt = st => ({ '未着手': 'todo', '協議待ち': 'wait', '実装済み': 'impl', 'テスト済み': 'tested', '確認済み': 'done', '要確認': 'warn', '対象外': 'skip' }[st] || 'todo');
const hIcon = { 'todo': '', 'wait': '⏸', 'impl': '◐', 'tested': '◕', 'done': '✔', 'warn': '!', 'skip': '' };
function hudHealth(f) {
  const cells = matrixCells(featureRow(f)), ks = cells.map(c => c[0]);
  const rev = ITEMS().some(x => x.item.f === f.id && x.item.status === '要確認');
  return { cells, health: ks.includes('ng') || rev ? 'bad' : ks.includes('part') ? 'warn' : 'ok', rev };
}
function hudWhy(f) {
  const { cells, rev } = hudHealth(f);
  const w = cells.map((c, i) => (c[0] === 'ng' || c[0] === 'part') ? `${hNames[i]}: ${hClean(c[1])}` : null).filter(Boolean);
  if (rev) w.push('要確認アイテムあり'); return w;
}
const hudEdgePath = (A, B, hA, hB, curve) => {
  const dx = B.x - A.x, dy = B.y - A.y, d = Math.hypot(dx, dy) || 1, ux = dx / d, uy = dy / d;
  const sx = A.x + ux * (hA.r + 6), sy = A.y + uy * (hA.r + 6), ex = B.x - ux * (hB.r + 8), ey = B.y - uy * (hB.r + 8);
  const mx = (sx + ex) / 2 - uy * d * curve, my = (sy + ey) / 2 + ux * d * curve;
  return { d: `M ${sx.toFixed(1)} ${sy.toFixed(1)} Q ${mx.toFixed(1)} ${my.toFixed(1)} ${ex.toFixed(1)} ${ey.toFixed(1)}`, mx: (sx + 2 * mx + ex) / 4, my: (sy + 2 * my + ey) / 4 };
};

function hudSvg(m) {
  const st = HS(), sel = st.sel, nb = sel ? hudNeighbors(sel) : hudLaneSet();
  const openSet = st.onlyOpen ? new Set([...m.hosts.filter(h => hudOpenOf(h.id).n > 0).map(h => h.id), ...m.sats.filter(s => s.type === 'I' ? !hDone(s.item.status) : s.type === 'Q' ? isOpenQ(s.q) : !!(s.t.result && s.t.result !== '合格' && !s.t.verif)).map(s => s.id)]) : null;
  const crSet = st.cr !== 'all' ? new Set(m.hosts.filter(h => hudCRsFor(h.id).some(c => c.id === st.cr)).map(h => h.id)) : null;
  const dim = id => ((nb && !nb.has(id)) || (openSet && !openSet.has(id)) ? ' dim' : ''), dcr = id => (crSet && !crSet.has(id) ? ' dimcr' : ''), cls = id => (sel === id ? ' sel' : '');
  const prevS = st.prev || {};
  const fl = (id, key) => (st.prev && prevS[id] !== undefined && prevS[id] !== key ? ' flash' : '');
  const vb = st.vb || (st.vb = st.pendingTween && st.fromVb ? { ...st.fromVb } : hudFitVB(st.bounds, 880, 860));
  let edges = '', labels = '', hosts = '', sats = '', lines = '';
  // 機能・データの線（データの流れを動く破線で）
  EDGES.forEach(([a, b, t, c], i) => {
    if (!m.shown.has(a) || !m.shown.has(b)) return; if (!st.layers.infer && c === '推定') return;
    const bF = b.startsWith('F'), src = (t === '読む') ? b : a, dst = (t === '読む') ? a : b;
    const p = hudEdgePath(st.pos[src], st.pos[dst], m.hp.get(src), m.hp.get(dst), .12 + (i % 3) * .035);
    const on = sel && (a === sel || b === sel), off = (nb && !on) || (openSet && !(openSet.has(a) && openSet.has(b))) || (crSet && !(crSet.has(a) && crSet.has(b)));
    const kk = .12 + (i % 3) * .035;
    edges += `<path class="de ${c === '推定' ? 'infer' : c === '確認済み' ? 'confirmed' : ''}${on ? ' hi' : ''}${off ? ' dim' : ''}" d="${p.d}" data-a="${a}" data-b="${b}" data-s="${src}" data-d="${dst}" data-k="${kk}"/>`;
    if (on) labels += `<text class="elab" x="${p.mx.toFixed(1)}" y="${(p.my - 5).toFixed(1)}" text-anchor="middle">${t}${c === '推定' ? '？' : ''}</text>`;
  });
  // 泡（機能・データ）
  m.hosts.forEach(h => {
    const p = st.pos[h.id];
    if (h.type === 'F') {
      const { cells, health } = hudHealth(h.f), lim = st.lanes ? 9 : 13, nm = h.f.name.length > lim ? h.f.name.slice(0, lim) + '…' : h.f.name;
      const arcs = cells.map((c, i) => `<path class="arc ${c[0]}" d="${arcPath(h.r + 7, i * 72 + 5, i * 72 + 67)}"/>`).join('');
      const un = ITEMS().filter(x => x.item.f === h.id && !['確認済み', '対象外'].includes(x.item.status)).length, oq = D.QS.filter(q => isOpenQ(q) && q.refs.includes(h.id)).length, nt = D.TESTS.filter(t => t.f === h.id).length;
      hosts += `<g class="hn hf c-${health}${cls(h.id)}${dim(h.id)}${dcr(h.id)}${fl(h.id, health)}" data-act="hudsel" data-id="${h.id}" tabindex="0" role="button" aria-label="${e(h.f.name)}" id="h-${h.id}" transform="translate(${p.x.toFixed(1)} ${p.y.toFixed(1)})">
        <circle class="aura" r="${h.r + 14}"/><circle class="body" r="${h.r}"/>${arcs}${sel === h.id ? `<circle class="selring" r="${h.r + 15}"/>` : ''}${hudBadge(h)}
        <text class="big" y="2" text-anchor="middle">${h.id.slice(-3)}</text><text class="mini" y="${h.r * .45 + 4}" text-anchor="middle">F${h.id.slice(1, 5)}</text></g>`;
      labels += `<g class="lbl${dim(h.id)}${dcr(h.id)}" data-id="${h.id}" id="l-${h.id}" data-oy="${h.r + 42}" transform="translate(${p.x.toFixed(1)} ${(p.y + h.r + 42).toFixed(1)})"><text class="nm" text-anchor="middle">${e(nm)}</text><text class="aux" y="14" text-anchor="middle">T${nt} ・ 未決${oq} ・ 未了${un}</text></g>`;
    } else {
      hosts += `<g class="hn hd${cls(h.id)}${dim(h.id)}${dcr(h.id)}" data-act="hudsel" data-id="${h.id}" tabindex="0" role="button" aria-label="${e(h.d.name)}" id="h-${h.id}" transform="translate(${p.x.toFixed(1)} ${p.y.toFixed(1)})">
        <polygon class="aura" points="${hexPts(h.r + 9)}"/><polygon class="body" points="${hexPts(h.r)}"/>${sel === h.id ? `<polygon class="selring" points="${hexPts(h.r + 10)}"/>` : ''}${hudBadge(h)}
        <text class="glyph" y="6" text-anchor="middle">${hGlyph[h.d.kind] || '◇'}</text></g>`;
      labels += `<g class="lbl dl${dim(h.id)}${dcr(h.id)}" data-id="${h.id}" id="l-${h.id}" data-oy="${h.r + 21}" transform="translate(${p.x.toFixed(1)} ${(p.y + h.r + 21).toFixed(1)})"><text class="nm sm" text-anchor="middle">${e(st.lanes ? hCut(h.d.name, 10) : h.d.name)}</text><text class="aux" y="13" text-anchor="middle">${e(h.d.kind)}</text></g>`;
    }
  });
  // 衛星と、その線
  m.sats.forEach(s => {
    const q = satPos(s, st.t, m), hp = m.hp.get(s.host), hostP = st.pos[s.host];
    if (s.type === 'I') {
      const c = hSt(s.item.status);
      lines += `<line class="lk s-${c}${dim(s.id)}" id="lk-${s.id}" data-a="${s.host}" data-b="${s.id}" x1="${hostP.x.toFixed(1)}" y1="${hostP.y.toFixed(1)}" x2="${q.x.toFixed(1)}" y2="${q.y.toFixed(1)}"/>`;
      s.item.waiting.forEach(w => { if (m.sp.has(w)) lines += `<line class="lk lq${dim(s.id)}" id="lq-${s.id}-${w}" data-a="${w}" data-b="${s.id}" data-q="${w}"/>`; });
      sats += `<g class="hs si s-${c} cr-${s.crIdx}${cls(s.id)}${dim(s.id)}${fl(s.id, s.item.status)}" data-act="hudsel" data-id="${s.id}" tabindex="0" role="button" aria-label="${e(s.item.summary)}" id="sat-${s.id}" transform="translate(${q.x.toFixed(1)} ${q.y.toFixed(1)})">
        <circle class="crring" r="13.5"/><circle class="dot" r="10"/><text class="ic" y="3.6" text-anchor="middle">${hIcon[c]}</text>${sel === s.id ? '<circle class="selring" r="17"/>' : ''}
        <text class="sfx" y="-15" text-anchor="middle">${s.item.id.slice(-2)}</text></g>`;
    } else if (s.type === 'Q') {
      const c = ST_CLASS[s.q.status];
      sats += `<g class="hs sq q-${c}${cls(s.id)}${dim(s.id)}${fl(s.id, s.q.status)}" data-act="hudsel" data-id="${s.id}" tabindex="0" role="button" aria-label="${e(s.q.title)}" id="sat-${s.id}" transform="translate(${q.x.toFixed(1)} ${q.y.toFixed(1)})">
        <polygon class="aura" points="${hexPts(16)}"/><polygon class="dot" points="${hexPts(11.5)}"/><text class="ic" y="4" text-anchor="middle">⚖</text>${sel === s.id ? `<polygon class="selring" points="${hexPts(18)}"/>` : ''}
        <text class="sfx" y="-17" text-anchor="middle">${s.q.id.slice(-3)}</text></g>`;
    } else {
      const r = s.t.verif ? '合格' : s.t.result, c = !s.t.existing && !s.t.verif ? 'none' : r === '合格' ? 'ok' : r === '不合格' ? 'bad' : 'todo';
      sats += `<g class="hs st t-${c}${cls(s.id)}${dim(s.id)}" data-act="hudsel" data-id="${s.id}" tabindex="0" role="button" aria-label="${e(s.t.stmt)}" id="sat-${s.id}" transform="translate(${q.x.toFixed(1)} ${q.y.toFixed(1)})"><polygon class="dot" points="0,-6 6,0 0,6 -6,0"/></g>`;
    }
  });
  return `<svg id="hud-svg" style="--zs:${hudZs(vb, 880, 860).toFixed(2)}" viewBox="${vb.x.toFixed(1)} ${vb.y.toFixed(1)} ${vb.w.toFixed(1)} ${vb.h.toFixed(1)}" preserveAspectRatio="xMidYMid meet" role="group" aria-label="システムマップ">
    <defs><filter id="hblur" x="-50%" y="-50%" width="200%" height="200%"><feGaussianBlur stdDeviation="7"/></filter>
    <radialGradient id="gbody" cx="50%" cy="42%" r="65%"><stop offset="0" style="stop-color:var(--h-core)"/><stop offset="1" style="stop-color:var(--h-core2)"/></radialGradient></defs>
    <rect id="hud-bg" x="-2000" y="-2000" width="5400" height="4800" fill="transparent"/>
    ${st.lanes ? hudLanesSvg() : [150, 300, 450, 600].map(r => `<circle class="rad" cx="${HW / 2}" cy="${HH / 2 + 70}" r="${r}"/>`).join('') + `<line class="rad" x1="${HW / 2}" y1="-200" x2="${HW / 2}" y2="${HH + 200}"/><line class="rad" x1="-200" y1="${HH / 2 + 70}" x2="${HW + 200}" y2="${HH / 2 + 70}"/>`}
    <g id="g-edges">${edges}</g><g id="g-lines">${lines}</g><g id="g-hosts">${hosts}</g><g id="g-sats">${sats}</g><g id="g-labels">${labels}</g></svg>`;
}

// ---------- 画面 ----------
const hGauge = (pct, label, sub, cls) => `<div class="gauge ${cls}"><svg viewBox="0 0 44 44" aria-hidden="true"><circle class="gt" cx="22" cy="22" r="18"/><circle class="gv" cx="22" cy="22" r="18" stroke-dasharray="${(Math.max(0, Math.min(1, pct)) * 113.1).toFixed(1)} 113.1" transform="rotate(-90 22 22)"/></svg><b>${Math.round(pct * 100)}<small>%</small></b><span>${label}<em>${sub}</em></span></div>`;
function hudMetrics() {
  const st = HS(), crs = D.CRS.filter(c => st.cr === 'all' || c.id === st.cr), items = crs.flatMap(c => c.items);
  const done = items.filter(i => ['確認済み', '対象外'].includes(i.status)).length;
  const tests = D.TESTS, ok = tests.filter(t => t.result === '合格' || t.verif?.result === '合格').length;
  const qs = D.QS, closed = qs.filter(q => !isOpenQ(q) && q.status !== '保留').length;
  return { a: items.length ? done / items.length : 0, an: `${done}/${items.length}`, b: ok / tests.length, bn: `${ok}/${tests.length}`, c: closed / qs.length, cn: `${closed}/${qs.length}`,
    attn: hudAttention().length };
}
function hudAttention() {
  const out = [];
  D.FEATURES.forEach(f => { const { health } = hudHealth(f); if (health !== 'ok') out.push({ id: f.id, label: f.name, sev: health === 'bad' ? 3 : 1, why: hudWhy(f).join('・'), kind: '機能' }); });
  ITEMS().forEach(x => { if (x.item.status === '要確認') out.push({ id: x.item.id, label: x.item.summary, sev: 3, why: 'ハッシュがずれた（要確認）', kind: '開発アイテム' }); else if (x.item.status === '協議待ち') out.push({ id: x.item.id, label: x.item.summary, sev: 2, why: `協議待ち: ${x.item.waiting.join(', ')}`, kind: '開発アイテム' }); });
  D.QS.filter(isOpenQ).forEach(q => out.push({ id: q.id, label: q.title, sev: qAge(q) >= S.qa.stale ? 3 : 2, why: `${q.status}・${qAge(q)} 日経過`, kind: '協議' }));
  return out.sort((a, b) => b.sev - a.sev);
}
function hudEvents() {
  const ev = []; ITEMS().forEach(x => x.item.hist.forEach(h => ev.push({ at: h[0], id: x.item.id, st: h[1], why: h[2] })));
  return ev.sort((a, b) => b.at.localeCompare(a.at)).slice(0, 4);
}

function vHud() {
  const st = HS(), m = hudModel(), met = hudMetrics(), L = st.layers, axOpen = st.axOpen ?? !$('#app').classList.contains('narrow');
  const chip = (k, t) => `<button class="hchip" aria-pressed="${L[k]}" data-act="hudlayer" data-k="${k}">${t}</button>`;
  return `<div class="hud ${st.sel ? 'has-sel' : ''} ${st.anim ? '' : 'no-anim'}">
  <section class="hud-stage" aria-label="システムマップ">
    <div class="hud-radar" aria-hidden="true"></div><i class="brk tl"></i><i class="brk tr"></i><i class="brk bl"></i><i class="brk br"></i>
    ${hudSvg(m)}
    <div class="hud-bar">
      <div class="hud-title"><b>SYSTEM MAP</b><span>FocusCoach ／ 現システムの要素と、連なる変更・協議</span></div>
      <div class="hud-ctl">
        <span class="hseg" role="group" aria-label="変更要求">${['all', ...D.CRS.map(c => c.id)].map(k => `<button aria-pressed="${st.cr === k}" data-act="hudcr" data-k="${k}">${k === 'all' ? 'すべての変更' : k}</button>`).join('')}</span>
        <span class="hchips" role="group" aria-label="レイヤー">${chip('data', 'データ')}${chip('items', '開発アイテム')}${chip('q', '協議')}${chip('t', '検査事項')}${chip('closedq', '決着済みの協議')}${chip('infer', '推定の線')}</span>
        <button class="hchip hopen" aria-pressed="${st.onlyOpen}" data-act="hudonly" title="未完了事項（未了のアイテム・未決の協議・不合格/未実施の検査）のある要素だけを明るくする">未完了だけ</button>
        <span class="hseg" role="group" aria-label="表示"><button data-act="hudzoom" data-k="out" aria-label="縮小">−</button><button data-act="hudzoom" data-k="fit">全体</button><button data-act="hudzoom" data-k="in" aria-label="拡大">＋</button></span>
        <button class="hchip" aria-pressed="${st.anim}" data-act="hudanim" title="衛星の公転とデータの流れ">動き</button>
        <button class="hchip" aria-pressed="${st.legend}" data-act="hudlegend">凡例</button>
      </div></div>
    <div class="hud-tele" aria-label="全体の指標">${hGauge(met.a, '変更の完了度', met.an, 'g1')}${hGauge(met.b, '検査の裏付け', met.bn, 'g2')}${hGauge(met.c, '協議の決着', met.cn, 'g3')}
      <div class="attn ${met.attn ? 'on' : ''}"><b>${met.attn}</b><span>要注意<em>ALERT</em></span></div></div>
    ${st.legend ? hudLegend() : ''}
    <div class="hud-axes${axOpen ? '' : ' closed'}" aria-label="配置の整理">
      <header><span class="al">配置の整理</span><button class="hclose2" data-act="hudaxtoggle" aria-expanded="${axOpen}" aria-label="${axOpen ? '畳む' : '開く'}">${axOpen ? '▾' : '▴'}</button></header>
      <div class="ax-body">
        <span class="hseg" role="group" aria-label="配置のプリセット" title="自由／データ軸／機能軸／格子（データ × 機能の層）">${H_PRESETS.map(([k, l, x, y]) => `<button aria-pressed="${st.ax.x === x && st.ax.y === y}" data-act="hudpreset" data-k="${k}">${l}</button>`).join('')}</span>
        <label>横軸<select data-act="hudax" data-axis="x" aria-label="横軸">${Object.entries(H_AX_X).map(([k, l]) => `<option value="${k}" ${st.ax.x === k ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
        <label>縦軸<select data-act="hudax" data-axis="y" aria-label="縦軸">${Object.entries(H_AX_Y).map(([k, l]) => `<option value="${k}" ${st.ax.y === k ? 'selected' : ''}>${l}</option>`).join('')}</select></label>
        <span class="ahint">${e([H_AX_HINT.x[st.ax.x], H_AX_HINT.y[st.ax.y]].filter(Boolean).join('　')) || '泡の位置は、つながりの強さで自動配置。軸を選ぶと、データ・機能の層ごとに整理する'}</span>
      </div></div>
    <div class="hud-tip" id="hud-tip" hidden></div>
  </section>
  <aside class="hud-panel" aria-label="詳細">${hudPanel()}${hudLog()}</aside></div>`;
}
function hudLegend() {
  return `<div class="hud-legend"><b>凡例</b>
    <div><svg viewBox="0 0 44 30"><g transform="translate(22 15)"><circle class="body" r="9"/>${[0, 1, 2, 3, 4].map(i => `<path class="arc ${['ok', 'part', 'ng', 'none', 'ok'][i]}" d="${arcPath(13, i * 72 + 5, i * 72 + 67)}"/>`).join('')}</g></svg> 機能（泡）。大きさ＝届く関数の数。外周 5 分割＝実装・検査・テスト・確認・協議（緑＝満たす／橙＝一部／赤＝抜け／点線＝未連携）</div>
    <div><i class="lg bdg">3</i> 泡の右上のバッジ＝未完了事項の件数（未了のアイテム＋未決の協議＋不合格/未実施の検査。赤＝要確認あり）。「未完了だけ」で該当する要素だけを明るくする</div>
    <div><i class="lg hex"></i> データ（六角）。線の流れ＝データの向き。紫の破線＝推定</div>
    <div><i class="lg dot"></i> 開発アイテム（小さな丸。色＝状態、縁＝変更要求）</div>
    <div><i class="lg q">⚖</i> 協議事項（赤＝未回答、橙＝案提示・決定待ち）　<i class="lg dia"></i> 検査事項</div></div>`;
}

// ---------- 右パネル ----------
const hSec = t => `<h3 class="hh">${t}</h3>`;
const hRow = (id, right) => `<a class="hrow" data-act="hudsel" data-id="${id}"><span class="id">${id}</span><span class="hrt">${right}</span></a>`;
function hudPanel() {
  const sel = HS().sel;
  const head = (type, id, title, status) => `<i class="brk tl"></i><i class="brk tr"></i><div class="ph"><div class="pt"><span class="ptype">${type}</span><span class="id">${id}</span>${status || ''}</div><h2>${e(title)}</h2><button class="hclose" data-act="hudsel" data-id="" aria-label="選択を解除">✕</button></div>`;
  const f = F(sel), d = DATA_NODES.find(n => n.id === sel), x = itemById(sel), q = Q(sel), t = T(sel);
  if (f) return head('FEATURE ／ 機能', f.id, f.name, hHealthPill(f)) + `<div class="pb">${hpF(f)}</div>`;
  if (x) return head('ITEM ／ 開発アイテム', x.item.id, x.item.summary, pill(x.item.status)) + `<div class="pb">${hpItem(x)}</div>`;
  if (q) return head('DISCUSSION ／ 協議', q.id, q.title, pill(q.status)) + `<div class="pb">${hpQ(q)}</div>`;
  if (t) return head('TEST ITEM ／ 検査事項', t.id, t.stmt, t.result ? pill(t.result) : t.verif ? pill('確認済み') : '') + `<div class="pb">${drawerHTML(sel).replace(/<div class="row" style="justify-content:space-between"><h2>.*?<\/h2><button[^>]*closedrawer[^>]*>.*?<\/button><\/div><p>.*?<\/p>/, '')}${hpCRs(sel)}</div>`;
  if (d) return head('DATA ／ データ', d.id, d.name, `<span class="badge kind">${e(d.kind)}</span>`) + `<div class="pb">${hpD(d)}</div>`;
  return hpOverview();
}
const hHealthPill = f => { const h = hudHealth(f).health; return `<span class="hpill c-${h}">${{ ok: '良好', warn: '要確認', bad: '要対応' }[h]}</span>`; };
function hpOverview() {
  const att = hudAttention().slice(0, 6), m = hudMetrics();
  return `<i class="brk tl"></i><i class="brk tr"></i><div class="ph"><div class="pt"><span class="ptype">INSPECTOR</span></div><h2>全体の状況</h2></div><div class="pb">
    <p class="hint0">泡や衛星を選ぶと、ここに詳細とステータスが出ます。</p>
    <div class="hstat"><div><b>${D.FEATURES.length}</b><span>機能</span></div><div><b>${ITEMS().length}</b><span>開発アイテム</span></div><div><b>${countOpenQ()}</b><span>未決の協議</span></div><div><b>${m.attn}</b><span>要注意</span></div></div>
    ${hpLanes()}${hpOverviewCRs()}${hpOverviewOpen()}${hSec('要注意（重い順）')}${att.map(a => `<a class="hrow att s${a.sev}" data-act="hudsel" data-id="${a.id}"><span class="id">${a.id}</span><span class="hrt"><b>${e(a.label)}</b><em>${e(a.kind)}　${e(a.why)}</em></span></a>`).join('') || '<div class="muted">要注意はありません。</div>'}</div>`;
}
function hpLanes() {
  const st = HS(), Ls = st.lanes; if (!Ls) return '';
  const mk = (arr, axis) => (arr || []).map(l => `<a class="hrow lane${st.lane && st.lane.axis === axis && st.lane.key === String(l.key) ? ' on' : ''}" data-act="hudlane" data-axis="${axis}" data-key="${l.key}"><span class="hrt"><b>${e(l.label)}</b><em>${hudLaneStat(l, true)}</em></span></a>`).join('');
  return hSec('レーン別の状況（クリックで強調）') + mk(Ls.cols, 'x') + mk(Ls.rows, 'y');
}
function hpF(f) {
  const r = featureRow(f), { cells } = hudHealth(f), w = { ok: 100, part: 60, ng: 22, none: 0 };
  const items = ITEMS().filter(x => x.item.f === f.id), qs = D.QS.filter(q => q.refs.includes(f.id));
  const rel = [...new Set(EDGES.filter(e2 => e2[0] === f.id || e2[1] === f.id).map(e2 => e2[0] === f.id ? e2 : e2))];
  return `<div class="hbars">${cells.map((c, i) => `<div class="hbar ${c[0]}"><span>${hNames[i]}</span><i><u style="width:${w[c[0]]}%"></u></i><b>${e(hClean(c[1]) || '—')}</b></div>`).join('')}</div>
    <dl class="dl"><dt>入口</dt><dd class="mono sm">${e(f.entry)}</dd><dt>由来</dt><dd>${e(f.origin)}</dd><dt>文書</dt><dd>${e(f.doc)}</dd><dt>届く関数</dt><dd>${hFS(f)} 件</dd><dt>主に触るデータ</dt><dd>${hudPrimaryData(f.id) ? idl(hudPrimaryData(f.id)) + ' ' + e(DATA_NODES.find(n => n.id === hudPrimaryData(f.id)).name) : '—'}</dd><dt>機能の層</dt><dd>L${hudLayerMap()[f.id] ?? 0}（${(hudLayerMap()[f.id] ?? 0) === 0 ? '呼ばれない＝入口側' : '他の機能から呼ばれる'}）</dd></dl>
    ${hpOpenSec(f.id)}${hpCRs(f.id)}
    ${hSec(`連なる開発アイテム（${items.length}）`)}${items.map(x => hRow(x.item.id, `${pill(x.item.status)} <span class="sm">${e(x.item.summary)}</span>`)).join('') || '<div class="muted sm">なし</div>'}
    ${hSec(`協議（${qs.length}）`)}${qs.map(q => hRow(q.id, `${pill(q.status)} <span class="sm">${e(q.title)}</span>`)).join('') || '<div class="muted sm">なし</div>'}
    ${hSec(`検査事項（${r.ts.length}）`)}${r.ts.map(t => hRow(t.id, `${t.result ? pill(t.result) : t.verif ? pill('確認済み') : '<span class="pill st-todo">未連携</span>'} <span class="sm">${e(t.stmt)}</span>`)).join('') || '<div class="note bad">この機能には検査事項がありません。</div>'}
    ${hSec('つながり')}${rel.map(([a, b, ty, c]) => { const o = a === f.id ? b : a, nm = F(o)?.name || DATA_NODES.find(n => n.id === o)?.name; return hRow(o, `<span class="sm">${a === f.id ? ty + ' →' : '← ' + ty}</span> ${e(nm)} ${badgeCert(c === '推定' ? '推定' : '確実')}`); }).join('')}`;
}
function hpD(d) {
  const rd = EDGES.filter(x => x[1] === d.id && x[2] === '読む'), wr = EDGES.filter(x => x[1] === d.id && x[2] === '書く');
  const its = ITEMS().filter(x => x.item.d === d.id);
  return `${hpOpenSec(d.id)}${hpCRs(d.id)}${hSec(`書く機能（${wr.length}）`)}${wr.map(([a, , , c]) => hRow(a, `<span class="sm">${e(F(a).name)}</span> ${badgeCert(c === '推定' ? '推定' : '確実')}`)).join('') || '<div class="muted sm">なし</div>'}
    ${hSec(`読む機能（${rd.length}）`)}${rd.map(([a, , , c]) => hRow(a, `<span class="sm">${e(F(a).name)}</span> ${badgeCert(c === '推定' ? '推定' : '確実')}`)).join('') || '<div class="muted sm">なし</div>'}
    ${its.length ? hSec('このデータに連なる開発アイテム') + its.map(x => hRow(x.item.id, `${pill(x.item.status)} <span class="sm">${e(x.item.summary)}</span>`)).join('') : ''}
    <div class="note">このデータを変える変更では、「書く機能」と「読む機能」の両方が洗い出しの候補になる。</div>`;
}
function hpItem(x) {
  const it = x.item, order = ['未着手', '実装済み', 'テスト済み', '確認済み'], cur = order.indexOf(it.status);
  const track = order.map((s, i) => `<span class="trk ${i < cur ? 'past' : i === cur ? 'now' : ''}">${s}</span>`).join('<i></i>');
  const qs = it.waiting.map(Q).filter(Boolean);
  return `<div class="track">${cur >= 0 ? track : `<span class="trk now">${e(it.status)}</span>`}</div>
    <div class="row" style="margin:8px 0">${advBtn(it).replace(' data-stop="1"', '')}<a class="hrow inl" data-act="hudsel" data-id="${it.d || it.f}"><span class="sm muted">対象の要素 →</span> <span class="id">${it.d || it.f}</span></a></div>
    ${qs.length ? hSec('止めている協議') + qs.map(q => `<div class="hcard">${hRow(q.id, `${pill(q.status)} <span class="sm">${e(q.title)}（${qAge(q)} 日）</span>`)}<div class="sm muted">決めると、このアイテムの協議待ちが解除される</div></div>`).join('') : ''}
    ${hpCRs(it.id)}
    <dl class="dl"><dt>変更要求</dt><dd>${idl(x.cr.id)}</dd><dt>種類</dt><dd>${e(it.kind)}</dd><dt>機能</dt><dd>${it.f ? idl(it.f) : '—'}</dd>${it.test ? `<dt>検査事項</dt><dd>${idl(it.test)}</dd>` : ''}${it.decidedBy ? `<dt>採用した案</dt><dd>${idl(it.decidedBy.slice(0, 10))} <span class="id">${it.decidedBy.slice(-1)}</span></dd>` : ''}${it.reason ? `<dt>対象外の理由</dt><dd>${e(it.reason)}</dd>` : ''}${it.verified ? `<dt>確認</dt><dd>${e(it.verified)}</dd>` : ''}${it.ev ? `<dt>根拠</dt><dd>${e(it.ev)}</dd>` : ''}${it.anchor ? `<dt>anchor</dt><dd class="mono sm" style="word-break:break-all">${e(it.anchor)}<br>${e(it.hash)}</dd>` : ''}</dl>
    ${it.drift ? `<div class="diff"><div class="minus">− ${e(it.drift.from)}（台帳）</div><div class="plus">+ ${e(it.drift.to)}（ソースの現状）</div></div>` : ''}
    <div class="sm muted" style="margin-top:10px">履歴・解決ログは、下の「関連履歴」にまとめています。</div>`;
}
function hpQ(q) {
  const b = blockedBy(q), host = q.refs.filter(r => F(r) || DATA_NODES.find(n => n.id === r));
  return `<dl class="dl"><dt>相手</dt><dd>${e(q.who)}</dd><dt>質問日</dt><dd>${q.asked}${isOpenQ(q) ? `（<b style="color:${qAge(q) >= S.qa.stale ? 'var(--h-warn)' : 'inherit'}">${qAge(q)} 日経過</b>）` : ''}</dd>${q.parent ? `<dt>派生元</dt><dd>${idl(q.parent)}</dd>` : ''}<dt>関連する機能</dt><dd>${q.refs.map(idl).join(' ')}</dd><dt>出典</dt><dd class="sm">${e(q.src)}</dd></dl>${qaDetail(q)}${hpCRs(q.id)}`;
}

// ---------- 動き・操作 ----------
let hudRaf = 0, hudTw = 0, hudTweening = false;
function hudStop() { cancelAnimationFrame(hudRaf); hudRaf = 0; cancelAnimationFrame(hudTw); hudTw = 0; if (hudTweening) { hudTweening = false; if (S.hud) S.hud.needFit = true; } }
function hudAfter() {
  hudStop();
  const st = HS(), m = st.model, svg = $('#hud-svg'); if (!svg) return;
  // 状態が変わった要素を一瞬光らせる（描画時に flash クラスを付けた分の後始末と、次回比較用の記録）
  const snap = {}; D.FEATURES.forEach(f => snap[f.id] = hudHealth(f).health); ITEMS().forEach(x => snap[x.item.id] = x.item.status); D.QS.forEach(q => snap[q.id] = q.status);
  st.prev = snap;
  const els = m.sats.map(s => ({ s, g: $('#sat-' + CSS.escape(s.id)) })).filter(o => o.g);
  const lk = [...svg.querySelectorAll('line.lk')];
  const place = t => {
    const P = {}; els.forEach(o => { const q = satPos(o.s, t, m); P[o.s.id] = q; o.g.setAttribute('transform', `translate(${q.x.toFixed(1)} ${q.y.toFixed(1)})`); });
    lk.forEach(l => {
      if (l.dataset.q) { const a = P[l.dataset.q], b = P[l.dataset.b]; if (a && b) { l.setAttribute('x1', a.x.toFixed(1)); l.setAttribute('y1', a.y.toFixed(1)); l.setAttribute('x2', b.x.toFixed(1)); l.setAttribute('y2', b.y.toFixed(1)); } }
      else { const h = m.pos[l.dataset.a], b = P[l.dataset.b]; if (b) { l.setAttribute('x1', h.x.toFixed(1)); l.setAttribute('y1', h.y.toFixed(1)); l.setAttribute('x2', b.x.toFixed(1)); l.setAttribute('y2', b.y.toFixed(1)); } }
    });
  };
  const hostEls = m.hosts.map(h => ({ h, g: $('#h-' + h.id), l: $('#l-' + h.id) })), deEls = [...svg.querySelectorAll('path.de')];
  const applyPos = () => {
    hostEls.forEach(o => { const p = st.pos[o.h.id]; if (o.g) o.g.setAttribute('transform', `translate(${p.x.toFixed(1)} ${p.y.toFixed(1)})`); if (o.l) o.l.setAttribute('transform', `translate(${p.x.toFixed(1)} ${(p.y + +o.l.dataset.oy).toFixed(1)})`); });
    deEls.forEach(d => { const a = d.dataset.s, b = d.dataset.d; d.setAttribute('d', hudEdgePath(st.pos[a], st.pos[b], m.hp.get(a), m.hp.get(b), +d.dataset.k).d); });
    place(st.t);
  };
  place(st.t);
  if (st.pendingTween && st.fromVb) {          // 配置の切り替え: 泡と表示範囲をなめらかに動かす
    const p0 = {}; m.hosts.forEach(h => p0[h.id] = { ...st.pos[h.id] });
    const v0 = { ...st.fromVb }, v1 = hudFitVB(st.bounds, svg.clientWidth || 880, svg.clientHeight || 860), T0 = performance.now(), DUR = 900;
    st.pendingTween = false; st.vb = { ...v0 }; hudTweening = true;
    const step = now => {
      const k = Math.min(1, (now - T0) / DUR), q = k < .5 ? 2 * k * k : 1 - Math.pow(-2 * k + 2, 2) / 2;
      m.hosts.forEach(h => { const a = p0[h.id], b = st.target[h.id]; st.pos[h.id] = { x: a.x + (b.x - a.x) * q, y: a.y + (b.y - a.y) * q }; });
      st.vb = { x: v0.x + (v1.x - v0.x) * q, y: v0.y + (v1.y - v0.y) * q, w: v0.w + (v1.w - v0.w) * q, h: v0.h + (v1.h - v0.h) * q }; hudSetVB(svg); applyPos();
      if (k < 1) hudTw = requestAnimationFrame(step); else { hudTweening = false; st.vb = v1; st.needFit = false; render(); }
    };
    hudTw = requestAnimationFrame(step);
  } else if (st.needFit) { st.vb = hudFitVB(st.bounds, svg.clientWidth || 880, svg.clientHeight || 860); st.needFit = false; hudSetVB(svg); }
  if (st.anim) { let last = performance.now(); const loop = now => { const dt = Math.min(.1, (now - last) / 1000); last = now; if (!st.paused) { st.t += dt; place(st.t); } hudRaf = requestAnimationFrame(loop); }; hudRaf = requestAnimationFrame(loop); }
  // ホバー・ドラッグ・拡大縮小
  const stage = svg.closest('.hud-stage'), tip = $('#hud-tip');
  svg.addEventListener('pointerenter', () => { st.paused = true; }); svg.addEventListener('pointerleave', () => { st.paused = false; hudHover(null); });
  svg.addEventListener('mouseover', ev => { const g = ev.target.closest('.hn,.hs'); hudHover(g ? g.dataset.id : null, ev, stage, tip); });
  svg.addEventListener('mousemove', ev => { if (!tip.hidden) hudTipPos(ev, stage, tip); });
  svg.addEventListener('wheel', ev => { ev.preventDefault(); hudZoomAt(ev.deltaY < 0 ? 1 / 1.15 : 1.15, ev.clientX, ev.clientY); }, { passive: false });
  let pan = null;
  svg.addEventListener('pointerdown', ev => { if (ev.target.closest('.hn,.hs,.lane-c,.lane-r') || ev.button !== 0) return; pan = { x: ev.clientX, y: ev.clientY, vb: { ...st.vb }, moved: false }; svg.setPointerCapture(ev.pointerId); svg.classList.add('panning'); });
  svg.addEventListener('pointermove', ev => {
    if (!pan) return; const k = Math.min(svg.clientWidth / pan.vb.w, svg.clientHeight / pan.vb.h), dx = ev.clientX - pan.x, dy = ev.clientY - pan.y;
    if (Math.abs(dx) + Math.abs(dy) > 4) pan.moved = true; st.vb = { ...pan.vb, x: pan.vb.x - dx / k, y: pan.vb.y - dy / k }; hudSetVB(svg);
  });
  svg.addEventListener('pointerup', ev => { if (!pan) return; const was = pan; pan = null; svg.classList.remove('panning'); if (!was.moved) { st.sel = null; render(); } });
}
const hudZs = (v, cw, ch) => Math.min(1.4, Math.max(1, .78 / Math.min(cw / v.w, ch / v.h)));   // 縮小しているほど文字を大きく
function hudSetVB(svg) { const v = HS().vb, sv = svg || $('#hud-svg'); sv.setAttribute('viewBox', `${v.x.toFixed(1)} ${v.y.toFixed(1)} ${v.w.toFixed(1)} ${v.h.toFixed(1)}`); sv.style.setProperty('--zs', hudZs(v, sv.clientWidth || 880, sv.clientHeight || 860).toFixed(2)); }
function hudZoomAt(f, cx, cy) {
  const st = HS(), svg = $('#hud-svg'), r = svg.getBoundingClientRect(), v = st.vb, k = Math.min(r.width / v.w, r.height / v.h);
  const ox = (r.width - v.w * k) / 2, oy = (r.height - v.h * k) / 2, px = v.x + (cx - r.left - ox) / k, py = v.y + (cy - r.top - oy) / k;
  const bw = st.bounds.w, w = Math.max(bw / 5, Math.min(bw * 2.4, v.w * f)), h = w * v.h / v.w;
  st.vb = { x: px - (px - v.x) * w / v.w, y: py - (py - v.y) * h / v.h, w, h }; hudSetVB(svg);
}
function hudHover(id, ev, stage, tip) {
  const svg = $('#hud-svg'); if (!svg) return;
  $$('.hv-on', svg).forEach(x => x.classList.remove('hv-on')); svg.classList.remove('hovering');
  if (!id) { if (tip) tip.hidden = true; return; }
  const nb = hudNeighbors(id); svg.classList.add('hovering');
  $$('[data-id]', svg).forEach(x => { if (nb.has(x.dataset.id)) x.classList.add('hv-on'); });
  $$('[data-a]', svg).forEach(x => { if (x.dataset.a === id || x.dataset.b === id) x.classList.add('hv-on'); });
  if (tip && ev) { tip.innerHTML = hudTip(id); tip.hidden = false; hudTipPos(ev, stage, tip); }
}
function hudTipPos(ev, stage, tip) { const r = stage.getBoundingClientRect(); tip.style.left = Math.min(r.width - 250, ev.clientX - r.left + 16) + 'px'; tip.style.top = Math.min(r.height - 90, ev.clientY - r.top + 16) + 'px'; }
function hudTip(id) {
  const f = F(id), d = DATA_NODES.find(n => n.id === id), x = itemById(id), q = Q(id), t = T(id);
  if (f) return `<b>${e(f.name)}</b><span class="id">${f.id}</span><div>${hudWhy(f).map(e).join('<br>') || '要対応なし'}</div>`;
  if (d) return `<b>${e(d.name)}</b><span class="id">${d.kind}</span>`;
  if (x) return `<b>${e(x.item.summary)}</b><span class="id">${x.item.id}</span><div>${e(x.item.status)}${x.item.waiting.length ? '　待ち: ' + x.item.waiting.join(', ') : ''}</div>`;
  if (q) return `<b>${e(q.title)}</b><span class="id">${q.id}</span><div>${e(q.status)}　${qAge(q)} 日経過</div>`;
  if (t) return `<b>${e(t.stmt)}</b><span class="id">${t.id}</span>`;
  return '';
}
function hudHas(id) { return !!(F(id) || DATA_NODES.find(n => n.id === id) || itemById(id) || Q(id) || T(id)); }
function hudSelect(id) {
  const st = HS(); st.sel = id || null; if (id) st.lane = null; if (!id) { render(); return; }
  const x = itemById(id);
  if (x) { st.layers.items = true; if (st.cr !== 'all' && st.cr !== x.cr.id) st.cr = 'all'; }
  if (Q(id)) { st.layers.q = true; if (!isOpenQ(Q(id)) && Q(id).status !== '保留') st.layers.closedq = true; }
  if (T(id)) st.layers.t = true;
  if (DATA_NODES.find(n => n.id === id)) st.layers.data = true;
  render();
}
function hudSetAxes(x, y) {
  const st = HS(); if (st.ax.x === x && st.ax.y === y) return;
  st.fromVb = st.vb ? { ...st.vb } : null; st.ax = { x, y }; st.lane = null; st.pendingTween = !!st.fromVb && st.anim; st.vb = null; st.needFit = true; render();
}
// ---------- 未完了事項・関係する変更要求 ----------
const hDone = st => ['確認済み', '対象外'].includes(st);
function hudOpenOf(id) {                              // 未完了事項: 未了のアイテム・未決の協議・不合格/未実施の検査
  const f = F(id), d = DATA_NODES.find(n => n.id === id);
  const items = ITEMS().filter(x => (d ? x.item.d === id : (x.item.f === id && !x.item.d)) && !hDone(x.item.status));
  const qs = f ? D.QS.filter(q => isOpenQ(q) && q.refs.includes(id)) : [];
  const tests = f ? D.TESTS.filter(t => t.f === id && t.result && t.result !== '合格' && !t.verif) : [];
  return { items, qs, tests, n: items.length + qs.length + tests.length, review: items.some(x => x.item.status === '要確認'), blocked: items.some(x => x.item.status === '協議待ち') };
}
function hudCRsFor(id) {                              // 要素に関係する変更要求
  const f = F(id), d = DATA_NODES.find(n => n.id === id), x = itemById(id), q = Q(id), t = T(id);
  return D.CRS.filter(cr => (f && (cr.items.some(i => i.f === id || i.d === id) || cr.starts.some(s2 => s2.includes(id)) || cr.qs.some(k => Q(k)?.refs.includes(id))))
    || (d && cr.items.some(i => i.d === id)) || (x && cr.id === x.cr.id) || (q && cr.qs.includes(id)) || (t && cr.items.some(i => i.test === id || i.f === t.f)));
}
const hudBadge = h => { const o = hudOpenOf(h.id); return o.n ? `<g class="ubadge${o.review ? ' bad' : ''}" transform="translate(${(h.r * .74).toFixed(1)} ${(-h.r * .74).toFixed(1)})"><circle r="11"/><text y="4" text-anchor="middle">${o.n}</text></g>` : ''; };
const hudCRProg = cr => { const tot = cr.items.length, done = cr.items.filter(i => hDone(i.status)).length; return { tot, done, un: tot - done, pct: tot ? done / tot * 100 : 0 }; };
function hpOpenSec(id) {
  const o = hudOpenOf(id);
  if (!o.n) return hSec('未完了事項') + '<div class="note" style="border-color:var(--h-ok)">未完了事項はありません。</div>';
  return hSec(`未完了事項（${o.n}）`) + o.items.map(x => hRow(x.item.id, `${pill(x.item.status)} <span class="sm">${e(x.item.summary)}</span>`)).join('')
    + o.qs.map(q => hRow(q.id, `${pill(q.status)} <span class="sm">${e(q.title)}（${qAge(q)} 日）</span>`)).join('')
    + o.tests.map(t => hRow(t.id, `${pill(t.result)} <span class="sm">${e(t.stmt)}</span>`)).join('');
}
function hpCRs(id) {
  const st = HS(), crs = hudCRsFor(id);
  return hSec(`関係する変更要求（${crs.length}）`) + (crs.map(cr => {
    const p = hudCRProg(cr), mine = cr.items.filter(i => i.f === id || i.d === id || i.id === id || i.test === id), on = st.cr === cr.id;
    return `<div class="hcr${on ? ' on' : ''}"><div class="hcr-h"><a class="id" data-act="hudcrfocus" data-id="${cr.id}" title="この変更要求だけを地図で見る">${cr.id}</a>${pill(cr.status)}<b>${e(cr.title)}</b></div>
      <div class="hcr-p"><i><u style="width:${p.pct.toFixed(0)}%"></u></i><span>${p.done}/${p.tot} 完了${p.un ? `・未了 ${p.un}` : ''}</span></div>
      ${mine.length ? `<div class="hcr-i"><span class="sm muted">この要素に関わる:</span>${mine.map(i => `<a data-act="hudsel" data-id="${i.id}"><span class="id">${i.id.slice(-2)}</span>${pill(i.status)}</a>`).join('')}</div>` : ''}
      <div class="hcr-a"><button class="btn sm" data-act="hudcrfocus" data-id="${cr.id}">${on ? '絞り込みを解除' : 'この変更だけ地図で見る'}</button><button class="btn sm" data-act="gocr" data-id="${cr.id}">変更要求の画面へ</button></div></div>`;
  }).join('') || '<div class="muted sm">この要素に関係する変更要求はありません。</div>');
}
function hpOverviewCRs() {
  const st = HS();
  return hSec('変更要求') + D.CRS.map(cr => { const p = hudCRProg(cr); return `<a class="hrow${st.cr === cr.id ? ' lane on' : ''}" data-act="hudcrfocus" data-id="${cr.id}"><span class="id">${cr.id}</span><span class="hrt"><b>${e(cr.title)}</b><em>${e(cr.status)}　${p.done}/${p.tot} 完了${p.un ? `・未了 ${p.un}` : ''}</em></span></a>`; }).join('');
}
function hpOverviewOpen() {
  const rows = [...D.FEATURES, ...DATA_NODES].map(h => ({ h, o: hudOpenOf(h.id) })).filter(x => x.o.n).sort((a, b) => b.o.n - a.o.n);
  return hSec(`未完了事項（要素ごと・${rows.reduce((p, x) => p + x.o.n, 0)} 件）`) + (rows.map(({ h, o }) => hRow(h.id, `<b>${e(h.name)}</b><em class="hem">${[o.items.length ? `アイテム${o.items.length}` : '', o.qs.length ? `未決${o.qs.length}` : '', o.tests.length ? `検査${o.tests.length}` : ''].filter(Boolean).join('・')}${o.review ? '・<span style="color:var(--h-bad)">要確認あり</span>' : ''}</em>`)).join('') || '<div class="muted sm">未完了事項はありません。</div>');
}

// ---------- 関連履歴・解決ログ（右パネルの下のミニパネル）----------
function hudQBase(q) {                              // 協議事項の履歴（台帳に履歴がない分は、状態から組み立てる）
  const d = q.asked, out = [[d + ' 09:00', '未回答', `質問を登録（${q.src}）`]];
  if (q.alts.length || ['決定', '案提示・決定待ち'].includes(q.status)) out.push([d + ' 15:00', '案提示・決定待ち', `案 ${q.alts.length} 件を回答`]);
  if (q.status === '決定') out.push(['2026-11-06 10:00', '決定', `${q.decision} を採用`]);
  else if (q.status === '保留') out.push([d + ' 12:00', '保留', `${q.until} に再検討`]);
  else if (q.status === '回答済み（決定不要）') out.push([d + ' 12:00', q.status, '情報の確認のみ']);
  else if (q.status === '取り下げ') out.push([d + ' 12:00', q.status, '質問が不要になった']);
  return out;
}
const hResolved = ev => ['決定', '確認済み', '回答済み（決定不要）', '取り下げ', '対象外', 'テスト済み'].includes(ev.st) || /解除|解消|決定/.test(ev.why);
function hudLogEvents() {
  const sel = HS().sel, all = [];
  ITEMS().forEach(x => x.item.hist.forEach(h => all.push({ at: h[0], id: x.item.id, kind: '開発アイテム', st: h[1], why: h[2], ref: [x.item.f, x.item.d, x.item.id].filter(Boolean) })));
  D.QS.forEach(q => (q.hist || hudQBase(q)).forEach(h => all.push({ at: h[0], id: q.id, kind: '協議', st: h[1], why: h[2], ref: [...q.refs, q.id] })));
  let scope = '全体', rel = all;
  if (sel) {
    const f = F(sel), x = itemById(sel), q = Q(sel), t = T(sel), d = DATA_NODES.find(n => n.id === sel);
    if (f || d) { rel = all.filter(v => v.ref.includes(sel)); scope = (f ? f.name : d.name) + ' に連なるもの'; }
    else if (x) { const qs = new Set([...x.item.waiting, (x.item.decidedBy || '').slice(0, 10)]); rel = all.filter(v => v.id === sel || qs.has(v.id)); scope = x.item.id + ' と、関わる協議'; }
    else if (q) { const ids = new Set(ITEMS().filter(y => y.item.waiting.includes(sel) || (y.item.decidedBy || '').startsWith(sel)).map(y => y.item.id)); rel = all.filter(v => v.id === sel || ids.has(v.id)); scope = q.id + ' と、止めている/反映先のアイテム'; }
    else if (t) { rel = all.filter(v => v.ref.includes(t.f)); scope = t.id + ' の機能に連なるもの'; }
  }
  const total = rel.length;
  if (HS().logf === 'resolved') rel = rel.filter(hResolved);
  return { list: rel.sort((a, b) => b.at.localeCompare(a.at)), scope, total };
}
function hudLog() {
  const st = HS(), { list, scope, total } = hudLogEvents();
  return `<section class="hlog${st.logOpen ? '' : ' closed'}" aria-label="関連履歴">
    <header><b>関連履歴・解決ログ</b><span class="hseg" role="group" aria-label="履歴の絞り込み"><button aria-pressed="${st.logf === 'all'}" data-act="hudlogf" data-k="all">すべて</button><button aria-pressed="${st.logf === 'resolved'}" data-act="hudlogf" data-k="resolved">解決のみ</button></span>
      <button class="hclose2" data-act="hudlogtoggle" aria-label="${st.logOpen ? '畳む' : '開く'}" aria-expanded="${st.logOpen}">${st.logOpen ? '▾' : '▴'}</button></header>
    <div class="hl-scope">${e(scope)} ・ ${list.length}${list.length !== total ? ` / ${total}` : ''} 件</div>
    <ul class="hl-body">${list.map(v => `<li><a class="hle" data-act="hudsel" data-id="${v.id}"><time>${v.at.slice(5)}</time><b class="id">${v.id}</b>${pill(v.st)}<span class="why">${e(v.why)}</span></a></li>`).join('') || '<li class="muted sm" style="padding:6px 0">該当する履歴はありません。</li>'}</ul></section>`;
}
const HUD_ACT = {
  hudaxtoggle: () => { const st = HS(); st.axOpen = !(st.axOpen ?? !$('#app').classList.contains('narrow')); render(); },
  hudonly: () => { HS().onlyOpen = !HS().onlyOpen; render(); },
  hudcrfocus: el => { const st = HS(); st.cr = st.cr === el.dataset.id ? 'all' : el.dataset.id; render(); },
  hudlogf: el => { HS().logf = el.dataset.k; render(); },
  hudlogtoggle: () => { HS().logOpen = !HS().logOpen; render(); },
  hudpreset: el => { const q = H_PRESETS.find(r => r[0] === el.dataset.k); hudSetAxes(q[2], q[3]); },
  hudax: el => { const ax = HS().ax; el.dataset.axis === 'x' ? hudSetAxes(el.value, ax.y) : hudSetAxes(ax.x, el.value); },
  hudlane: el => { const st = HS(), same = st.lane && st.lane.axis === el.dataset.axis && st.lane.key === el.dataset.key; st.lane = same ? null : { axis: el.dataset.axis, key: el.dataset.key }; st.sel = null; render(); },
  hudsel: el => hudSelect(el.dataset.id),
  hudcr: el => { HS().cr = el.dataset.k; HS().sel = null; render(); },
  hudlayer: el => { const L = HS().layers, k = el.dataset.k; L[k] = !L[k]; const s = HS().sel; if (s && !HS().model?.shown.has(s) && !(k === 'items' || k === 'q' || k === 't' || k === 'data')) HS().sel = null; render(); },
  hudzoom: el => { const st = HS(), k = el.dataset.k; if (k === 'fit') { const sv = $('#hud-svg'); st.vb = hudFitVB(st.bounds, sv.clientWidth || 880, sv.clientHeight || 860); } else { const r = $('#hud-svg').getBoundingClientRect(); hudZoomAt(k === 'in' ? 1 / 1.25 : 1.25, r.left + r.width / 2, r.top + r.height / 2); return; } render(); },
  hudanim: () => { const st = HS(); st.anim = !st.anim; render(); },
  hudlegend: () => { HS().legend = !HS().legend; render(); },
};
document.addEventListener('keydown', ev => {
  if (typeof S === 'undefined' || S.view !== 'hud') return;
  const g = ev.target.closest && ev.target.closest('.hn,.hs');
  if (g && (ev.key === 'Enter' || ev.key === ' ')) { ev.preventDefault(); hudSelect(g.dataset.id); }
});
