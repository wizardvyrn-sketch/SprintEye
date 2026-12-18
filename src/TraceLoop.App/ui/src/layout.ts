// システムマップの配置（純粋な計算。DOM に依存しない。位置は台帳に保存しない: U-05-6）。同じ入力なら必ず同じ配置になる（乱数を使わない）。
// 注意: Node の型除去(--experimental-strip-types)でそのまま動くよう、enum・コンストラクターの引数プロパティを使わない。
import type { MapData, MapEdge, MapFeature } from './contract.generated.ts';

export interface Pos { x: number; y: number }
export interface Bounds { x0: number; y0: number; x1: number; y1: number }

/** 泡の半径（関数の数の平方根に比例。0 でも読める大きさ）。 */
export const bubbleR = (f: Pick<MapFeature, 'functions'>) => 20 + Math.sqrt(Math.max(0, f.functions)) * 4.5;
export const HEX_R = 13;

/** つながりの強さによる自動配置（自由）。反発・ばね・中心への引力・重なりの解消を一定回数。入力の順に依らない（ID 順に初期配置）。 */
export function forceLayout(features: MapFeature[], data: MapData[], edges: MapEdge[], iterations = 320): Record<string, Pos> {
  const nodes = [
    ...[...features].sort((a, b) => a.id.localeCompare(b.id)).map((f) => ({ id: f.id, r: bubbleR(f) + 44 })),
    ...[...data].sort((a, b) => a.id.localeCompare(b.id)).map((d) => ({ id: d.id, r: HEX_R + 22 })),
  ];
  const n = nodes.length;
  const px = new Float64Array(n), py = new Float64Array(n), vx = new Float64Array(n), vy = new Float64Array(n);
  const idx = new Map(nodes.map((nd, i) => [nd.id, i]));
  for (let i = 0; i < n; i++) { const a = i * 2.399963, rr = 60 * Math.sqrt(i + 1); px[i] = Math.cos(a) * rr; py[i] = Math.sin(a) * rr; }   // 黄金角の螺旋
  const links = [...edges].sort((a, b) => a.feature.localeCompare(b.feature) || a.data.localeCompare(b.data)).map((e) => [idx.get(e.feature), idx.get(e.data), 1 + Math.log2(1 + e.weight)] as const).filter((l): l is [number, number, number] => l[0] !== undefined && l[1] !== undefined);
  for (let it = 0; it < iterations; it++) {
    const cool = 1 - it / iterations;
    for (let i = 0; i < n; i++) { vx[i] *= 0.6; vy[i] *= 0.6; }
    for (let i = 0; i < n; i++) for (let j = i + 1; j < n; j++) {
      let dx = px[i] - px[j], dy = py[i] - py[j]; let d2 = dx * dx + dy * dy;
      if (d2 < 0.01) { dx = 0.1 * (i - j); dy = 0.1; d2 = 0.02; }
      const d = Math.sqrt(d2), min = nodes[i].r + nodes[j].r;
      const rep = (d < min ? 2600 : 900) / d2 * 60;
      vx[i] += dx / d * rep; vy[i] += dy / d * rep; vx[j] -= dx / d * rep; vy[j] -= dy / d * rep;
    }
    for (const [a, b, w] of links) {
      const dx = px[b] - px[a], dy = py[b] - py[a], d = Math.sqrt(dx * dx + dy * dy) || 1;
      const target = nodes[a].r + nodes[b].r + 20, f = (d - target) * 0.02 * Math.min(2.5, w);
      vx[a] += dx / d * f; vy[a] += dy / d * f; vx[b] -= dx / d * f; vy[b] -= dy / d * f;
    }
    for (let i = 0; i < n; i++) {
      vx[i] -= px[i] * 0.012; vy[i] -= py[i] * 0.012;
      px[i] += Math.max(-40, Math.min(40, vx[i])) * cool; py[i] += Math.max(-40, Math.min(40, vy[i])) * cool;
    }
  }
  const out: Record<string, Pos> = {};
  nodes.forEach((nd, i) => { out[nd.id] = { x: px[i], y: py[i] }; });
  return out;
}

/** データ軸: 機能が主に触るデータごとの列（データの六角は列の下端＝土台）。データに触らない機能は最後の「データなし」の列。 */
export function dataAxisLayout(features: MapFeature[], data: MapData[]): { pos: Record<string, Pos>; lanes: { key: string; label: string; x: number; count: number }[] } {
  const groups = new Map<string, MapFeature[]>();
  for (const f of [...features].sort((a, b) => a.id.localeCompare(b.id))) {
    const key = f.primaryData && data.some((d) => d.id === f.primaryData) ? f.primaryData : '';
    (groups.get(key) ?? groups.set(key, []).get(key)!).push(f);
  }
  const keys = [...groups.keys()].filter((k) => k !== '').sort((a, b) => groups.get(b)!.length - groups.get(a)!.length || a.localeCompare(b));
  if (groups.has('')) keys.push('');
  const pos: Record<string, Pos> = {}; const lanes: { key: string; label: string; x: number; count: number }[] = [];
  let x = 0;
  for (const k of keys) {
    const fs = groups.get(k)!;
    const cols = Math.max(1, Math.ceil(Math.sqrt(fs.length / 2)));   // 縦に長くなりすぎないよう、機能が多い列は折り返す
    const rowsN = Math.ceil(fs.length / cols);
    const colW = Math.max(...fs.map((f) => bubbleR(f))) * 2 + 70;
    let y = 0;
    fs.forEach((f, i) => {
      const col = i % cols, row = Math.floor(i / cols);
      pos[f.id] = { x: x + col * colW + colW / 2, y: row * (Math.max(...fs.map((q) => bubbleR(q))) * 2 + 96) };
      y = Math.max(y, pos[f.id].y);
    });
    if (k !== '') pos[k] = { x: x + (cols * colW) / 2, y: y + Math.max(...fs.map((q) => bubbleR(q))) + 80 };
    lanes.push({ key: k, label: k === '' ? 'データなし' : data.find((d) => d.id === k)?.name ?? k, x: x + (cols * colW) / 2, count: fs.length });
    x += cols * colW + 60;
    void rowsN;
  }
  // 主に触るデータの列に入らなかったデータ（他の機能が触るもの）は、下の段に並べる
  const placed = new Set(Object.keys(pos));
  const extra = data.filter((d) => !placed.has(d.id)).sort((a, b) => a.id.localeCompare(b.id));
  const maxY = Math.max(0, ...Object.values(pos).map((p) => p.y));
  extra.forEach((d, i) => { pos[d.id] = { x: (i + 0.5) * 70, y: maxY + 170 }; });
  return { pos, lanes };
}

export function boundsOf(pos: Record<string, Pos>, pad = 90): Bounds {
  const ps = Object.values(pos);
  if (ps.length === 0) return { x0: -200, y0: -150, x1: 200, y1: 150 };
  return { x0: Math.min(...ps.map((p) => p.x)) - pad, y0: Math.min(...ps.map((p) => p.y)) - pad, x1: Math.max(...ps.map((p) => p.x)) + pad, y1: Math.max(...ps.map((p) => p.y)) + pad };
}

/** 表示領域に内容を収める viewBox（余白つき。縦横比を保つ）。 */
export function fitViewBox(b: Bounds, cw: number, ch: number): { x: number; y: number; w: number; h: number } {
  const bw = b.x1 - b.x0, bh = b.y1 - b.y0, ar = cw / Math.max(1, ch);
  let w = bw, h = bh;
  if (bw / bh > ar) h = bw / ar; else w = bh * ar;
  return { x: b.x0 - (w - bw) / 2, y: b.y0 - (h - bh) / 2, w, h };
}
