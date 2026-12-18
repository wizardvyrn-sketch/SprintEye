// R-16: (1) 親子ありの ELK を Web Worker で動かして Cytoscape に座標を渡す、(2) システムマップの描画方式の比較（使い捨て）。
// WebView2 の中で動かし、結果は window.__bench（CDP の dbg.py eval で読む）と画面に出す。
import cytoscape from 'cytoscape';
import elk from 'cytoscape-elk';
import ELK from 'elkjs/lib/elk-api.js';
import workerUrl from 'elkjs/lib/elk-worker.min.js?url';

cytoscape.use(elk);
const out = document.getElementById('out')!;
const stage = document.getElementById('stage')!;
const results: Record<string, unknown> = {};
(window as any).__bench = results;
const log = (s: string) => { out.textContent += '\n' + s; };
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
const raf = () => new Promise<number>((r) => requestAnimationFrame(r));

// ---- 乱数（再現できるように固定の種）----
function rng(seed: number) { let s = seed >>> 0; return () => ((s = (s * 1664525 + 1013904223) >>> 0) / 4294967296); }

// ================= (1) 親子ありの ELK =================
function hgraph(n: number) {
  const groups = Math.max(3, Math.round(n / 12));
  const r = rng(7);
  const fn = Array.from({ length: n }, (_, i) => ({ id: 'n' + i, parent: 'g' + (i % groups) }));
  const edges: { id: string; s: string; t: string }[] = [];
  for (let i = 1; i < n; i++) {
    edges.push({ id: 'e' + i, s: 'n' + Math.floor(r() * i), t: 'n' + i });
    if (i % 3 === 0) edges.push({ id: 'x' + i, s: 'n' + Math.floor(r() * n), t: 'n' + i });
  }
  return { groups, fn, edges: edges.filter((e) => e.s !== e.t) };
}

async function elkCompound(n: number, opts: Record<string, string> = {}, ext?: ReturnType<typeof hgraph>) {
  const g = ext ?? hgraph(n);
  const children = Array.from({ length: g.groups }, (_, k) => ({ id: 'g' + k, layoutOptions: { 'elk.padding': '[top=14,left=8,bottom=8,right=8]' }, children: g.fn.filter((f) => f.parent === 'g' + k).map((f) => ({ id: f.id, width: 18, height: 18 })) }));
  const api = new ELK({ workerUrl });
  let last = performance.now(), maxGap = 0;
  const timer = setInterval(() => { const t = performance.now(); maxGap = Math.max(maxGap, t - last); last = t; }, 10);
  const t0 = performance.now();
  const res: any = await api.layout({
    id: 'root', layoutOptions: { 'elk.algorithm': 'layered', 'elk.direction': 'RIGHT', 'elk.hierarchyHandling': 'INCLUDE_CHILDREN', ...opts },
    children, edges: g.edges.map((e) => ({ id: e.id, sources: [e.s], targets: [e.t] })),
  });
  const ms = performance.now() - t0;
  clearInterval(timer);
  // 座標: 子は親からの相対 → 絶対にして Cytoscape の preset に渡す
  const pos: Record<string, { x: number; y: number }> = {};
  for (const gr of res.children) for (const c of gr.children ?? []) pos[c.id] = { x: gr.x + c.x + c.width / 2, y: gr.y + c.y + c.height / 2 };
  const els: cytoscape.ElementDefinition[] = [
    ...Array.from({ length: g.groups }, (_, k) => ({ data: { id: 'g' + k } })),
    ...g.fn.map((f) => ({ data: { id: f.id, parent: f.parent }, position: pos[f.id] })),
    ...g.edges.map((e) => ({ data: { id: e.id, source: e.s, target: e.t } })),
  ];
  const t1 = performance.now();
  const cy = cytoscape({ container: stage, elements: els, layout: { name: 'preset' }, style: [{ selector: 'node', style: { width: 18, height: 18, 'background-color': '#3aa0ff' } }, { selector: ':parent', style: { 'background-color': '#14233f', 'border-width': 1, 'border-color': '#3aa0ff' } }, { selector: 'edge', style: { width: 1, 'line-color': '#4a6a94' } }] });
  cy.fit();
  await raf();
  const applyMs = performance.now() - t1;
  const ok = cy.nodes().length === n + g.groups && cy.$(':parent').length === g.groups;
  const parentBox = cy.$('#g0').boundingBox();
  // 配置の質: 重なり（中心が 14px 未満の組）・全体の広さ・辺の平均の長さ
  const pts = g.fn.map((f) => pos[f.id]); const cell = new Map<string, number[]>(); let overlaps = 0;
  pts.forEach((pt, i) => { const k = `${Math.floor(pt.x / 14)},${Math.floor(pt.y / 14)}`; (cell.get(k) ?? cell.set(k, []).get(k)!).push(i); });
  pts.forEach((pt, i) => { for (let dx = -1; dx <= 1; dx++) for (let dy = -1; dy <= 1; dy++) for (const j of cell.get(`${Math.floor(pt.x / 14) + dx},${Math.floor(pt.y / 14) + dy}`) ?? []) if (j > i && Math.hypot(pts[j].x - pt.x, pts[j].y - pt.y) < 14) overlaps++; });
  const xs = pts.map((q) => q.x), ys = pts.map((q) => q.y); const area = Math.round((Math.max(...xs) - Math.min(...xs)) * (Math.max(...ys) - Math.min(...ys)) / 1000);
  const idx = new Map(g.fn.map((f, i) => [f.id, i])); const meanEdge = Math.round(g.edges.reduce((a, e) => a + Math.hypot(pts[idx.get(e.s)!].x - pts[idx.get(e.t)!].x, pts[idx.get(e.s)!].y - pts[idx.get(e.t)!].y), 0) / g.edges.length);
  cy.destroy();
  return { n, groups: g.groups, workerMs: Math.round(ms), maxGapMs: Math.round(maxGap), applyMs: Math.round(applyMs), ok, parentW: Math.round(parentBox.w), overlaps, areaK: area, meanEdge };
}

async function elkMainThread(n: number) {
  const g = hgraph(n);
  const els: cytoscape.ElementDefinition[] = [
    ...Array.from({ length: g.groups }, (_, k) => ({ data: { id: 'g' + k } })),
    ...g.fn.map((f) => ({ data: { id: f.id, parent: f.parent } })),
    ...g.edges.map((e) => ({ data: { id: e.id, source: e.s, target: e.t } })),
  ];
  const cy = cytoscape({ container: stage, elements: els, style: [{ selector: 'node', style: { width: 18, height: 18 } }] });
  let last = performance.now(), maxGap = 0;
  const timer = setInterval(() => { const t = performance.now(); maxGap = Math.max(maxGap, t - last); last = t; }, 10);
  const t0 = performance.now();
  const l = cy.layout({ name: 'elk', elk: { algorithm: 'layered', 'elk.direction': 'RIGHT', 'elk.hierarchyHandling': 'INCLUDE_CHILDREN' }, animate: false, fit: true } as any);
  const done = l.promiseOn('layoutstop'); l.run(); await done;
  const ms = performance.now() - t0;
  clearInterval(timer);
  cy.destroy();
  return { n, mainMs: Math.round(ms), maxGapMs: Math.round(maxGap) };
}

// ================= (2) 描画方式の比較 =================
interface Bubble { x: number; y: number; r: number; sats: number; bad: boolean; hue: number }
function mapData(n: number, s: number) {
  const r = rng(n * 31 + s);
  const cols = Math.ceil(Math.sqrt(n * 1.3));
  const bubbles: Bubble[] = Array.from({ length: n }, (_, i) => ({ x: 120 + (i % cols) * 150 + r() * 40, y: 100 + Math.floor(i / cols) * 150 + r() * 40, r: 18 + r() * 18, sats: s, bad: r() < 0.2, hue: 190 + r() * 120 }));
  const edges: [number, number][] = Array.from({ length: Math.round(n * 1.5) }, () => { const a = Math.floor(r() * n); return [a, Math.min(n - 1, a + 1 + Math.floor(r() * 3))] as [number, number]; });
  const W = 120 + cols * 150 + 80, H = 100 + Math.ceil(n / cols) * 150 + 80;
  return { bubbles, edges, W, H };
}
type D = ReturnType<typeof mapData>;
const satPos = (b: Bubble, k: number, t: number) => { const a = (k / b.sats) * Math.PI * 2 + t * (0.4 + (k % 3) * 0.15) * (k % 2 ? -1 : 1); const rr = b.r + 10 + (k % 3) * 6; return [b.x + Math.cos(a) * rr, b.y + Math.sin(a) * rr]; };
const NS = 'http://www.w3.org/2000/svg';
const el = (tag: string, attrs: Record<string, string | number> = {}, parent?: Element) => { const e = document.createElementNS(NS, tag); for (const k in attrs) e.setAttribute(k, String(attrs[k])); parent?.appendChild(e); return e; };

interface Impl { name: string; build(d: D): void; frame(t: number): void; zoom(k: number): void; destroy(): void }

// A: SVG + JS が毎フレーム衛星の位置を更新（モックと同じ作り。グローは feGaussianBlur）
function svgJs(): Impl {
  let svg: SVGSVGElement; let sats: { c: Element; b: Bubble; k: number }[] = []; let flows: Element[] = []; let d0: D;
  return {
    name: 'A: SVG + JS（毎フレーム）',
    build(d) {
      d0 = d; stage.innerHTML = '';
      svg = el('svg', { viewBox: `0 0 ${d.W} ${d.H}`, width: 900, height: 700 }) as SVGSVGElement; stage.appendChild(svg);
      const defs = el('defs', {}, svg); const f = el('filter', { id: 'bl', x: '-50%', y: '-50%', width: '200%', height: '200%' }, defs); el('feGaussianBlur', { stdDeviation: 7 }, f);
      for (const [a, b] of d.edges) flows.push(el('line', { x1: d.bubbles[a].x, y1: d.bubbles[a].y, x2: d.bubbles[b].x, y2: d.bubbles[b].y, stroke: '#4a6a94', 'stroke-width': 1, 'stroke-dasharray': '4 6' }, svg));
      d.bubbles.forEach((b) => {
        if (b.bad) el('circle', { cx: b.x, cy: b.y, r: b.r + 8, fill: '#ff5a5a', opacity: 0.5, filter: 'url(#bl)' }, svg);
        el('circle', { cx: b.x, cy: b.y, r: b.r, fill: `hsl(${b.hue} 60% 30%)`, stroke: '#3aa0ff' }, svg);
        for (let q = 0; q < 5; q++) el('path', { d: `M ${b.x + Math.cos(q * 1.256) * (b.r + 3)} ${b.y + Math.sin(q * 1.256) * (b.r + 3)} A ${b.r + 3} ${b.r + 3} 0 0 1 ${b.x + Math.cos(q * 1.256 + 1) * (b.r + 3)} ${b.y + Math.sin(q * 1.256 + 1) * (b.r + 3)}`, stroke: '#38d39f', fill: 'none', 'stroke-width': 2 }, svg);
        const tx = el('text', { x: b.x, y: b.y + b.r + 26, fill: '#cfe3ff', 'font-size': 10, 'text-anchor': 'middle' }, svg); tx.textContent = 'F';
        for (let k = 0; k < b.sats; k++) sats.push({ c: el('circle', { r: 3.5, fill: '#ffb020' }, svg), b, k });
      });
    },
    frame(t) {
      for (const s of sats) { const [x, y] = satPos(s.b, s.k, t); s.c.setAttribute('cx', x.toFixed(1)); s.c.setAttribute('cy', y.toFixed(1)); }
      const off = (-t * 20) % 10; for (const l of flows) l.setAttribute('stroke-dashoffset', off.toFixed(1));
    },
    zoom(k) { const w = d0.W / k, h = d0.H / k; svg.setAttribute('viewBox', `${(d0.W - w) / 2} ${(d0.H - h) / 2} ${w} ${h}`); },
    destroy() { stage.innerHTML = ''; sats = []; flows = []; },
  };
}

// B: SVG + CSS アニメーション（JS は毎フレーム何もしない。衛星は泡ごとのグループを回す。線の流れも CSS）
function svgCss(): Impl {
  let svg: SVGSVGElement; let d0: D; const style = document.createElement('style');
  return {
    name: 'B: SVG + CSS アニメーション',
    build(d) {
      d0 = d; stage.innerHTML = '';
      style.textContent = '@keyframes orb{to{transform:rotate(360deg)}}@keyframes fl{to{stroke-dashoffset:-10}}.orb{transform-box:fill-box;transform-origin:center}.fl{animation:fl 0.5s linear infinite}';
      document.head.appendChild(style);
      svg = el('svg', { viewBox: `0 0 ${d.W} ${d.H}`, width: 900, height: 700 }) as SVGSVGElement; stage.appendChild(svg);
      const defs = el('defs', {}, svg); const f = el('filter', { id: 'bl2', x: '-50%', y: '-50%', width: '200%', height: '200%' }, defs); el('feGaussianBlur', { stdDeviation: 7 }, f);
      for (const [a, b] of d.edges) { const l = el('line', { x1: d.bubbles[a].x, y1: d.bubbles[a].y, x2: d.bubbles[b].x, y2: d.bubbles[b].y, stroke: '#4a6a94', 'stroke-width': 1, 'stroke-dasharray': '4 6' }, svg); l.setAttribute('class', 'fl'); }
      d.bubbles.forEach((b, i) => {
        if (b.bad) el('circle', { cx: b.x, cy: b.y, r: b.r + 8, fill: '#ff5a5a', opacity: 0.5, filter: 'url(#bl2)' }, svg);
        el('circle', { cx: b.x, cy: b.y, r: b.r, fill: `hsl(${b.hue} 60% 30%)`, stroke: '#3aa0ff' }, svg);
        const tx = el('text', { x: b.x, y: b.y + b.r + 26, fill: '#cfe3ff', 'font-size': 10, 'text-anchor': 'middle' }, svg); tx.textContent = 'F';
        const g = el('g', {}, svg); g.setAttribute('class', 'orb'); (g as SVGElement).style.animation = `orb ${6 + (i % 5)}s linear infinite${i % 2 ? ' reverse' : ''}`;
        for (let k = 0; k < b.sats; k++) { const [x, y] = satPos(b, k, 0); el('circle', { cx: x, cy: y, r: 3.5, fill: '#ffb020' }, g); }
      });
    },
    frame() { /* CSS が動かす */ },
    zoom(k) { const w = d0.W / k, h = d0.H / k; svg.setAttribute('viewBox', `${(d0.W - w) / 2} ${(d0.H - h) / 2} ${w} ${h}`); },
    destroy() { stage.innerHTML = ''; style.remove(); },
  };
}

// C: Canvas2D（毎フレーム全部描く。グローは先に作った画像の貼り付け）
function canvas2d(): Impl {
  let cv: HTMLCanvasElement; let ctx: CanvasRenderingContext2D; let d0: D; let zoomK = 1; let glow: HTMLCanvasElement; let t = 0;
  const draw = () => {
    const d = d0; ctx.setTransform(1, 0, 0, 1, 0, 0); ctx.clearRect(0, 0, cv.width, cv.height);
    const s = Math.min(900 / d.W, 700 / d.H) * zoomK; ctx.setTransform(s, 0, 0, s, (900 - d.W * s) / 2, (700 - d.H * s) / 2);
    ctx.strokeStyle = '#4a6a94'; ctx.lineWidth = 1; ctx.setLineDash([4, 6]); ctx.lineDashOffset = (-t * 20) % 10;
    ctx.beginPath(); for (const [a, b] of d.edges) { ctx.moveTo(d.bubbles[a].x, d.bubbles[a].y); ctx.lineTo(d.bubbles[b].x, d.bubbles[b].y); } ctx.stroke(); ctx.setLineDash([]);
    for (const b of d.bubbles) {
      if (b.bad) ctx.drawImage(glow, b.x - (b.r + 8) * 2, b.y - (b.r + 8) * 2, (b.r + 8) * 4, (b.r + 8) * 4);
      ctx.fillStyle = `hsl(${b.hue} 60% 30%)`; ctx.beginPath(); ctx.arc(b.x, b.y, b.r, 0, 6.2832); ctx.fill(); ctx.strokeStyle = '#3aa0ff'; ctx.stroke();
      ctx.strokeStyle = '#38d39f'; ctx.lineWidth = 2; for (let q = 0; q < 5; q++) { ctx.beginPath(); ctx.arc(b.x, b.y, b.r + 3, q * 1.256, q * 1.256 + 1); ctx.stroke(); } ctx.lineWidth = 1;
      ctx.fillStyle = '#cfe3ff'; ctx.font = '10px system-ui'; ctx.textAlign = 'center'; ctx.fillText('F', b.x, b.y + b.r + 26);
      ctx.fillStyle = '#ffb020'; for (let k = 0; k < b.sats; k++) { const [x, y] = satPos(b, k, t); ctx.beginPath(); ctx.arc(x, y, 3.5, 0, 6.2832); ctx.fill(); }
    }
  };
  return {
    name: 'C: Canvas2D（自前）',
    build(d) {
      d0 = d; stage.innerHTML = ''; cv = document.createElement('canvas'); cv.width = 900; cv.height = 700; stage.appendChild(cv); ctx = cv.getContext('2d')!;
      glow = document.createElement('canvas'); glow.width = glow.height = 64; const g = glow.getContext('2d')!; const gr = g.createRadialGradient(32, 32, 4, 32, 32, 32); gr.addColorStop(0, 'rgba(255,90,90,0.6)'); gr.addColorStop(1, 'rgba(255,90,90,0)'); g.fillStyle = gr; g.fillRect(0, 0, 64, 64);
      draw();
    },
    frame(tt) { t = tt; draw(); },
    zoom(k) { zoomK = k; draw(); },
    destroy() { stage.innerHTML = ''; },
  };
}

// D: Cytoscape（canvas。衛星もノードにして毎フレーム位置を更新。グローは無し）
function cyImpl(): Impl {
  let cy: cytoscape.Core; let d0: D; let sats: { id: string; b: Bubble; k: number }[] = [];
  return {
    name: 'D: Cytoscape（canvas、衛星もノード）',
    build(d) {
      d0 = d; stage.innerHTML = ''; sats = [];
      const els: cytoscape.ElementDefinition[] = [];
      d.bubbles.forEach((b, i) => { els.push({ data: { id: 'b' + i, r: b.r * 2, hue: b.hue }, position: { x: b.x, y: b.y }, classes: 'bub' }); for (let k = 0; k < b.sats; k++) { const [x, y] = satPos(b, k, 0); els.push({ data: { id: `s${i}_${k}` }, position: { x, y }, classes: 'sat' }); sats.push({ id: `s${i}_${k}`, b, k }); } });
      d.edges.forEach(([a, b], i) => els.push({ data: { id: 'e' + i, source: 'b' + a, target: 'b' + b } }));
      cy = cytoscape({ container: stage, elements: els, layout: { name: 'preset' }, style: [
        { selector: '.bub', style: { width: 'data(r)', height: 'data(r)', 'background-color': '#14233f', 'border-color': '#3aa0ff', 'border-width': 1, label: 'F', color: '#cfe3ff', 'font-size': 10, 'text-valign': 'bottom' } },
        { selector: '.sat', style: { width: 7, height: 7, 'background-color': '#ffb020' } },
        { selector: 'edge', style: { width: 1, 'line-color': '#4a6a94', 'line-style': 'dashed' } },
      ], userZoomingEnabled: false, userPanningEnabled: false, boxSelectionEnabled: false });
      cy.fit(undefined, 10);
    },
    frame(t) { cy.batch(() => { for (const s of sats) { const [x, y] = satPos(s.b, s.k, t); cy.getElementById(s.id).position({ x, y }); } }); },
    zoom(k) { cy.zoom({ level: cy.zoom() * k, renderedPosition: { x: 450, y: 350 } }); },
    destroy() { cy.destroy(); stage.innerHTML = ''; },
  };
}

const pct = (a: number[], p: number) => { const s = [...a].sort((x, y) => x - y); return s[Math.min(s.length - 1, Math.floor(p * s.length))]; };

async function runImpl(make: () => Impl, d: D) {
  const im = make();
  const t0 = performance.now(); im.build(d); await raf(); const buildMs = performance.now() - t0;
  // アニメーション: 90 フレーム。rAF の間隔（描画まで含む）と、JS の更新・描画の時間
  const intervals: number[] = [], work: number[] = []; let prev = await raf(); const start = prev;
  for (let i = 0; i < 90; i++) {
    const now = await raf(); intervals.push(now - prev); prev = now;
    const w0 = performance.now(); im.frame((now - start) / 1000); work.push(performance.now() - w0);
  }
  // 拡大縮小: 40 ステップ（ステップごとの更新 + 次の描画まで）
  const zi: number[] = []; let zprev = await raf();
  for (let i = 0; i < 40; i++) { im.zoom(1 + 0.5 * Math.abs(Math.sin(i / 6))); const now = await raf(); zi.push(now - zprev); zprev = now; }
  im.destroy();
  const r1 = (x: number) => Math.round(x * 10) / 10;
  return { name: im.name, buildMs: Math.round(buildMs), frame_p50: r1(pct(intervals, 0.5)), frame_p95: r1(pct(intervals, 0.95)), frame_max: r1(Math.max(...intervals)), js_mean: r1(work.reduce((a, b) => a + b, 0) / work.length), zoom_p50: r1(pct(zi, 0.5)), zoom_p95: r1(pct(zi, 0.95)) };
}

(async () => {
  try {
    out.textContent = 'R-16 bench';
    // 描画の基準: 何もしない rAF の間隔（60 fps なら約 16.7 ms）
    const idle: number[] = []; let p = await raf(); for (let i = 0; i < 40; i++) { const n = await raf(); idle.push(n - p); p = n; }
    results.idle_raf_p50 = Math.round(pct(idle, 0.5) * 10) / 10;
    log(`rAF の基準 p50 ${results.idle_raf_p50} ms`);

    const q = new URLSearchParams(location.search);
    const big = q.get('big') === '1';   // 描画の負荷を上げて、窓が画面の外でも描画の費用が測れているかを確かめる
    // (1) 親子ありの ELK
    results.elk = [];
    for (const n of big ? [] : [50, 200, 500, 1000]) {
      const w = await elkCompound(n); const m = n <= 500 ? await elkMainThread(n) : await elkMainThread(n);
      (results.elk as any[]).push({ ...w, mainMs: m.mainMs, mainMaxGapMs: m.maxGapMs });
      log(`ELK 親子あり n=${n}: Worker ${w.workerMs}ms（主スレッドの最大の遅れ ${w.maxGapMs}ms、Cytoscape に反映 ${w.applyMs}ms、ok=${w.ok}）／主スレッド ${m.mainMs}ms（最大の遅れ ${m.maxGapMs}ms）`);
    }

    if (q.get('real') === '1') {
      // 実際の呼び出し関係（FocusCoach 0.12A の親の版。関数名を含まない匿名化した添字だけ）と、型ごと+入口の近さの機能候補で、ELK の設定を比べる
      const g = await (await fetch('/bench-graph.json')).json();
      results.elkreal = [];
      for (const [name, o] of [['layered 既定', {}], ['layered 絞る', { 'elk.layered.nodePlacement.strategy': 'SIMPLE', 'elk.layered.thoroughness': '1' }], ['force', { 'elk.algorithm': 'force' }], ['stress', { 'elk.algorithm': 'stress' }], ['rectpacking', { 'elk.algorithm': 'rectpacking', 'elk.hierarchyHandling': 'SEPARATE_CHILDREN' }]] as [string, Record<string, string>][]) {
        try { const r = await elkCompound(g.fn.length, o, g); (results.elkreal as any[]).push({ name, ...r }); log(`実グラフ ${g.fn.length}関数・${g.groups}機能・辺${g.edges.length} ${name}: Worker ${r.workerMs}ms、最大の遅れ ${r.maxGapMs}ms、重なり ${r.overlaps}、広さ ${r.areaK}k px²、辺の平均の長さ ${r.meanEdge}px、ok=${r.ok}`); }
        catch (e: any) { log(`${name}: 失敗 ${String(e?.message ?? e).slice(0, 80)}`); }
      }
      results.done = true; log('DONE'); return;
    }
    if (q.get('elkopts') === '1') {
      // 1000 関数・83 機能の親子つきで、ELK の設定を比べる（既定の layered は約 9 秒）
      results.elkopts = [];
      const variants: [string, Record<string, string>][] = [
        ['layered 既定', {}],
        ['layered 設定を絞る（配置は単純・徹底度 1）', { 'elk.layered.nodePlacement.strategy': 'SIMPLE', 'elk.layered.thoroughness': '1' }],
        ['force', { 'elk.algorithm': 'force' }],
        ['stress', { 'elk.algorithm': 'stress' }],
        ['rectpacking（親だけ詰めて並べる）', { 'elk.algorithm': 'rectpacking', 'elk.hierarchyHandling': 'SEPARATE_CHILDREN' }],
      ];
      for (const [name, o] of variants) {
        try { const r = await elkCompound(1000, o); (results.elkopts as any[]).push({ name, ...r }); log(`ELK 1000 ${name}: Worker ${r.workerMs}ms、最大の遅れ ${r.maxGapMs}ms、重なり ${r.overlaps} 組、全体の広さ ${r.areaK}k px²、辺の平均の長さ ${r.meanEdge}px、ok=${r.ok}`); }
        catch (e: any) { (results.elkopts as any[]).push({ name, error: String(e?.message ?? e) }); log(`ELK 1000 ${name}: 失敗 ${e?.message ?? e}`); }
      }
      results.done = true; log('DONE'); return;
    }
    // (2) 描画方式の比較
    results.render = [];
    for (const [n, s] of (big ? [[400, 10], [800, 10]] : [[25, 6], [50, 8], [100, 10], [200, 10]]) as readonly (readonly [number, number])[]) {
      const d = mapData(n, s);
      for (const make of [svgJs, svgCss, canvas2d, cyImpl]) {
        const r = await runImpl(make, d);
        (results.render as any[]).push({ bubbles: n, sats: s, elements: n * (1 + s), ...r });
        log(`${n}泡×${s}衛星(${n * (1 + s)}) ${r.name}: 構築 ${r.buildMs}ms、フレーム間隔 p50 ${r.frame_p50} / p95 ${r.frame_p95} / 最大 ${r.frame_max}ms、JS ${r.js_mean}ms、拡大 p50 ${r.zoom_p50} / p95 ${r.zoom_p95}ms`);
        await sleep(50);
      }
    }
    results.done = true; log('DONE');
  } catch (e: any) { results.error = String(e?.stack ?? e); log('FAILED ' + e); results.done = true; }
})();
