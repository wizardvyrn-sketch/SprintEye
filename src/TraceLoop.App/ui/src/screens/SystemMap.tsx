import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { PointerEvent as RPointerEvent } from 'react';
import { LoadError, useApp, useQuery } from '../hooks.tsx';
import { useLang } from '../i18n.tsx';
import type { MapData, MapFeature, MapResult } from '../contract.generated.ts';
import { bubbleR, boundsOf, dataAxisLayout, fitViewBox, forceLayout, HEX_R } from '../layout.ts';
import type { Pos } from '../layout.ts';
import { attentionList, crFocus, crProgress, DEFAULT_LAYERS, healthTone, isOpenItem, isOpenTalk, itemTone, groupItems, orbitItems, lit, metrics, neighbors, openFocus, unlinkedItems, scopeHeading, SCOPE_REASON } from '../mapmodel.ts';
import type { Layers, Sel } from '../mapmodel.ts';

type Go = (screen: 'features' | 'discussions', focusId?: string) => void;
/** ほかの画面へ行って戻っても残す、地図の選択・絞り込み（画面の外に持つ） */
export interface MapMemo { sel?: Sel | null; cr?: string | null; layers?: Layers; onlyOpen?: boolean; axis?: Axis; motion?: boolean }
type Axis = 'free' | 'data';
type VB = { x: number; y: number; w: number; h: number };

// リングの区画の状態の語（日本語の原文。表示のとき t() で言語に合わせる）
const RING_WORD: Record<string, string> = { ok: '満たす', partial: '一部', gap: '抜け', unlinked: '未連携' };
const ACCESS_WORD: Record<string, string> = { write: '書く', read: '読む', both: '読む・書く' };
const reducedMotion = () => typeof matchMedia === 'function' && matchMedia('(prefers-reduced-motion: reduce)').matches;
const talkTone = (status: string) => (status === '未回答' ? 'err' : isOpenTalk(status) ? 'warn' : 'muted');

/** システムマップ（spec 05 §5.5）: 機能＝泡・データ＝六角・開発アイテムと協議＝衛星。選ぶと右のパネルに詳細。機能名・アイテムの要約・協議の見出しは人が入力した文で翻訳しない */
export function SystemMap({ go, memo }: { go: Go; memo: { current: MapMemo } }) {
  const { t } = useLang();
  const q = useQuery('map.model', {});
  // 「読み直す」は、地図だけでなく上の帯の件数も読み直す（画面の外で台帳が変わったときに食い違わないように）
  const { changed } = useApp();
  const { reload } = q;
  const reloadAll = useCallback(() => { reload(); changed(); }, [reload, changed]);
  if (q.loading && !q.data) return <p className="muted">{t('読み込み中…')}</p>;
  if (q.error && !q.data) return <LoadError error={q.error} onRetry={reloadAll} />;
  return <MapView m={q.data!} reload={reloadAll} go={go} memo={memo} />;
}

function MapView({ m, reload, go, memo }: { m: MapResult; reload: () => void; go: Go; memo: { current: MapMemo } }) {
  const { t, v } = useLang();
  const saved = memo.current;
  const [sel, setSel] = useState<Sel | null>(saved.sel ?? null);
  const [cr, setCr] = useState<string | null>(saved.cr ?? null);
  const [layers, setLayers] = useState<Layers>(saved.layers ?? DEFAULT_LAYERS);
  const [onlyOpen, setOnlyOpen] = useState(saved.onlyOpen ?? false);
  const [axis, setAxis] = useState<Axis>(saved.axis ?? 'free');
  const [motion, setMotion] = useState(saved.motion ?? !reducedMotion());
  useEffect(() => { memo.current = { sel, cr, layers, onlyOpen, axis, motion }; }, [memo, sel, cr, layers, onlyOpen, axis, motion]);
  const stage = useRef<HTMLDivElement>(null);
  const [size, setSize] = useState({ w: 900, h: 640 });
  const [vb, setVb] = useState<VB>({ x: -450, y: -320, w: 900, h: 640 });

  // 配置（自由は力学、データ軸は列）。入力が変わったときだけ計算し直す
  const laid = useMemo(() => {
    if (axis === 'data') return dataAxisLayout(m.features, m.data);
    return { pos: forceLayout(m.features, m.data, m.edges), lanes: [] as { key: string; label: string; x: number; count: number }[] };
  }, [m, axis]);
  const pos = laid.pos;

  useEffect(() => {
    const el = stage.current; if (!el) return;
    const ro = new ResizeObserver(() => setSize({ w: el.clientWidth || 900, h: el.clientHeight || 640 }));
    ro.observe(el); setSize({ w: el.clientWidth || 900, h: el.clientHeight || 640 });
    return () => ro.disconnect();
  }, []);
  const fit = useCallback(() => setVb(fitViewBox(boundsOf(pos), size.w, size.h)), [pos, size.w, size.h]);
  useEffect(() => { fit(); }, [pos, fit]);

  const near = useMemo(() => neighbors(m, sel), [m, sel]);
  const crSet = useMemo(() => crFocus(m, cr), [m, cr]);
  const openSet = useMemo(() => (onlyOpen ? openFocus(m) : null), [m, onlyOpen]);
  const on = (id: string) => lit(id, near, crSet, openSet);
  const select = (kind: Sel['kind'], id: string) => setSel(sel?.id === id ? null : { kind, id });

  // ---- 移動・拡大 ----
  const drag = useRef<{ x: number; y: number; vb: VB; moved: boolean } | null>(null);
  const onDown = (e: RPointerEvent<SVGSVGElement>) => { drag.current = { x: e.clientX, y: e.clientY, vb, moved: false }; (e.currentTarget as Element).setPointerCapture(e.pointerId); };
  const onMove = (e: RPointerEvent<SVGSVGElement>) => {
    const d = drag.current; if (!d) return;
    const dx = e.clientX - d.x, dy = e.clientY - d.y;
    if (Math.abs(dx) + Math.abs(dy) > 4) d.moved = true;
    if (d.moved) setVb({ ...d.vb, x: d.vb.x - dx * (d.vb.w / size.w), y: d.vb.y - dy * (d.vb.h / size.h) });
  };
  const onUp = () => { const d = drag.current; drag.current = null; if (d && !d.moved) setSel(null); };
  const onWheel = (e: React.WheelEvent<SVGSVGElement>) => {
    const r = e.currentTarget.getBoundingClientRect();
    const f = e.deltaY > 0 ? 1.15 : 1 / 1.15;
    const cx = vb.x + ((e.clientX - r.left) / r.width) * vb.w, cy = vb.y + ((e.clientY - r.top) / r.height) * vb.h;
    setVb({ x: cx - (cx - vb.x) * f, y: cy - (cy - vb.y) * f, w: vb.w * f, h: vb.h * f });
  };

  const showData = layers.data, dataIds = new Set(m.data.map((d) => d.id));
  const byFeature = (id: string) => m.features.find((f) => f.id === id);

  return (
    <section className="map" data-testid="map" id="map" aria-label={t('システムマップ')}>
      <div className="mapbar">
        <h1>{t('システムマップ')}</h1>
        <label>{t('変更要求')}
          <select value={cr ?? ''} onChange={(e) => setCr(e.target.value || null)} id="fld-map-cr" aria-label={t('変更要求で絞り込む')}>
            <option value="">{t('すべて')}</option>
            {m.crs.map((c) => <option key={c.id} value={c.id}>{c.id} {c.title}</option>)}
          </select>
        </label>
        <label>{t('配置')}
          <select value={axis} onChange={(e) => setAxis(e.target.value as Axis)} id="fld-map-axis" aria-label={t('配置')}>
            <option value="free">{t('自由（つながりで配置）')}</option><option value="data">{t('データ軸（主に触るデータごと）')}</option>
          </select>
        </label>
        <span className="layers" role="group" aria-label={t('レイヤー')}>
          <label><input type="checkbox" checked={layers.data} onChange={(e) => setLayers({ ...layers, data: e.target.checked })} id="fld-layer-data" /> {t('データ')}</label>
          <label><input type="checkbox" checked={layers.items} onChange={(e) => setLayers({ ...layers, items: e.target.checked })} id="fld-layer-items" /> {t('開発アイテム')}</label>
          <label><input type="checkbox" checked={layers.talks} onChange={(e) => setLayers({ ...layers, talks: e.target.checked })} id="fld-layer-talks" /> {t('協議')}</label>
        </span>
        <label><input type="checkbox" checked={onlyOpen} onChange={(e) => setOnlyOpen(e.target.checked)} id="fld-map-open-only" /> {t('未完了だけ')}</label>
        <label><input type="checkbox" checked={motion} onChange={(e) => setMotion(e.target.checked)} id="fld-map-motion" /> {t('動き')}</label>
        <button className="btn small" onClick={fit} id="act-map-fit">{t('全体')}</button>
        <button className="btn small" onClick={reload} id="act-map-reload">{t('読み直す')}</button>
      </div>
      {!m.hasAnalysis && <div className="banner info"><span>{t('ソースを解析していないので、泡の大きさ・データ・線は出ません')}（<code>trace scan --reverse</code>）</span></div>}
      {m.features.length === 0 && <div className="banner info">{t('確定した機能がありません。「機能候補の確定」で機能を作ると、ここに泡が出ます。')}</div>}
      {m.level && m.level !== '良好' && <div className="banner warn">{t('解析の入力の品質が「{level}」です。線・データに取りこぼしがあるかもしれません。', { level: v(m.level) })}</div>}

      <div className="mapgrid">
        <div className="stage" ref={stage}>
          <svg role="img" aria-label={t('システムマップ')} viewBox={`${vb.x} ${vb.y} ${vb.w} ${vb.h}`} className={motion ? 'moving' : ''}
            onPointerDown={onDown} onPointerMove={onMove} onPointerUp={onUp} onWheel={onWheel} data-bubbles={m.features.length}>
            <defs>
              <pattern id="grid" width="60" height="60" patternUnits="userSpaceOnUse"><path d="M 60 0 L 0 0 0 60" className="gridline" /></pattern>
            </defs>
            <rect x={vb.x - 5000} y={vb.y - 5000} width={vb.w + 10000} height={vb.h + 10000} fill="url(#grid)" />
            {axis === 'data' && laid.lanes.map((l) => <text key={l.key || 'none'} x={l.x} y={-72} className="lane">{l.key === '' ? t('データなし') : l.label}（{l.count}）</text>)}

            {showData && m.edges.map((e) => {
              const a = pos[e.feature], b = pos[e.data]; if (!a || !b || !dataIds.has(e.data)) return null;
              const dim = !(on(e.feature) && on(e.data));
              return <line key={e.feature + e.data} x1={a.x} y1={a.y} x2={b.x} y2={b.y} className={`edge ${e.access}${e.certainty === '推定' ? ' guess' : ''}${dim ? ' dim' : ''}`}
                strokeWidth={Math.min(3.5, 1 + Math.log2(1 + e.weight) / 2)}><title>{`${byFeature(e.feature)?.name ?? e.feature} → ${m.data.find((d) => d.id === e.data)?.name}: ${t(ACCESS_WORD[e.access] ?? e.access)}（${v(e.certainty)}）`}</title></line>;
            })}
            {showData && m.data.map((d) => pos[d.id] && <Hex key={d.id} d={d} p={pos[d.id]} dim={!on(d.id)} selected={sel?.id === d.id} onSelect={() => select('d', d.id)} />)}
            {m.features.map((f) => pos[f.id] && (
              <Bubble key={f.id} f={f} p={pos[f.id]} m={m} layers={layers} dim={!on(f.id)} selected={sel?.id === f.id} motion={motion}
                on={on} sel={sel} onSelect={select} />
            ))}
          </svg>
          <Legend />
        </div>
        <aside className="inspector" aria-label={t('詳細')} data-testid="inspector" id="inspector">
          <Inspector m={m} sel={sel} cr={cr} setCr={setCr} select={select} go={go} />
        </aside>
      </div>
    </section>
  );
}

function Hex({ d, p, dim, selected, onSelect }: { d: MapData; p: Pos; dim: boolean; selected: boolean; onSelect: () => void }) {
  const { t } = useLang();
  const pts = Array.from({ length: 6 }, (_, i) => `${(p.x + Math.cos((i * Math.PI) / 3) * HEX_R).toFixed(1)},${(p.y + Math.sin((i * Math.PI) / 3) * HEX_R).toFixed(1)}`).join(' ');
  return (
    <g className={'hexnode' + (dim ? ' dim' : '') + (selected ? ' selected' : '')} role="button" tabIndex={0} aria-label={t('データ {name}', { name: d.name })} data-node={d.id}
      onPointerDown={(e) => e.stopPropagation()} onClick={(e) => { e.stopPropagation(); onSelect(); }} onKeyDown={(e) => { if (e.key === 'Enter') onSelect(); }}>
      <polygon points={pts} /><text x={p.x} y={p.y + 4} className="hexmark">D</text>
      <text x={p.x} y={p.y + HEX_R + 13} className="nodelabel small">{d.name}</text>
      <title>{t('{name}（書く {w}・読む {r}）', { name: d.name, w: d.writers, r: d.readers })}</title>
    </g>
  );
}

const arc = (cx: number, cy: number, r: number, a0: number, a1: number) => {
  const p = (a: number) => [cx + r * Math.cos(a), cy + r * Math.sin(a)];
  const [x0, y0] = p(a0), [x1, y1] = p(a1);
  return `M ${x0.toFixed(1)} ${y0.toFixed(1)} A ${r} ${r} 0 ${a1 - a0 > Math.PI ? 1 : 0} 1 ${x1.toFixed(1)} ${y1.toFixed(1)}`;
};

function Bubble({ f, p, m, layers, dim, selected, motion, on, sel, onSelect }: {
  f: MapFeature; p: Pos; m: MapResult; layers: Layers; dim: boolean; selected: boolean; motion: boolean;
  on: (id: string) => boolean; sel: Sel | null; onSelect: (k: Sel['kind'], id: string) => void;
}) {
  const { t, v } = useLang();
  const r = bubbleR(f);
  const items = m.items.filter((i) => i.feature === f.id);
  const orbit = orbitItems(items);
  const talks = m.talks.filter((tk) => tk.features.includes(f.id));
  const open = f.openItems + f.openTalks;
  const ringR = r + 7;
  return (
    <g className={'bubble ' + healthTone(f.health) + (dim ? ' dim' : '') + (selected ? ' selected' : '')} data-node={f.id}>
      <g role="button" tabIndex={0} aria-label={t('機能 {name}。{health}。関数 {f}、未了 {open}', { name: f.name, health: v(f.health), f: f.functions, open })}
        onPointerDown={(e) => e.stopPropagation()} onClick={(e) => { e.stopPropagation(); onSelect('f', f.id); }} onKeyDown={(e) => { if (e.key === 'Enter') onSelect('f', f.id); }}>
        <circle cx={p.x} cy={p.y} r={r} className="body" />
        <text x={p.x} y={p.y + 5} className="mark">{f.id.slice(-3)}</text>
        {f.ring.map((s, i) => {
          const a0 = -Math.PI / 2 + (i * 2 * Math.PI) / 5 + 0.09, a1 = -Math.PI / 2 + ((i + 1) * 2 * Math.PI) / 5 - 0.09;
          return <path key={s.key} d={arc(p.x, p.y, ringR, a0, a1)} className={'seg ' + s.state}><title>{`${v(s.label)}: ${t(RING_WORD[s.state])}`}</title></path>;
        })}
        {open > 0 && <g className={'badge' + (f.health === '要対応' ? ' err' : '')}><circle cx={p.x + r * 0.78} cy={p.y - r * 0.78} r={9} /><text x={p.x + r * 0.78} y={p.y - r * 0.78 + 4}>{open}</text></g>}
        <text x={p.x} y={p.y + ringR + 16} className="nodelabel">{f.name.length > 16 ? f.name.slice(0, 15) + '…' : f.name}</text>
        <text x={p.x} y={p.y + ringR + 30} className="nodelabel small">{t('関数 {f}・未了 {i}・未決 {q}', { f: f.functions, i: f.openItems, q: f.openTalks })}</text>
        <title>{`${f.name}（${f.id}）: ${v(f.health)}`}</title>
      </g>
      {layers.items && orbit.more > 0 && <text x={p.x - r * 0.78} y={p.y - r * 0.78 + 4} className="nodelabel small satmore" data-more={orbit.more}><title>{t('ほか {n}', { n: orbit.more })}</title>+{orbit.more}</text>}
      {layers.items && orbit.shown.length > 0 && (
        <g className="orbit" style={{ transformOrigin: `${p.x}px ${p.y}px`, animationPlayState: motion ? 'running' : 'paused' }}>
          {orbit.shown.map((it, i, arr) => {
            const a = (i / arr.length) * Math.PI * 2, rr = ringR + 15;
            return <circle key={it.id} cx={p.x + Math.cos(a) * rr} cy={p.y + Math.sin(a) * rr} r={5.5} data-sat={it.id}
              className={'sat item ' + itemTone(it.status) + (on(it.id) ? '' : ' dim') + (sel?.id === it.id ? ' selected' : '')}
              onPointerDown={(e) => e.stopPropagation()} onClick={(e) => { e.stopPropagation(); onSelect('i', it.id); }}><title>{`${it.id} ${it.summary}（${v(it.status)}）`}</title></circle>;
          })}
        </g>
      )}
      {layers.talks && talks.length > 0 && (
        <g className="orbit rev" style={{ transformOrigin: `${p.x}px ${p.y}px`, animationPlayState: motion ? 'running' : 'paused' }}>
          {talks.slice(0, 8).map((tk, i, arr) => {
            const a = (i / arr.length) * Math.PI * 2 + 0.5, rr = ringR + 30, cx = p.x + Math.cos(a) * rr, cy = p.y + Math.sin(a) * rr;
            const pts = Array.from({ length: 6 }, (_, k) => `${(cx + Math.cos((k * Math.PI) / 3) * 6.5).toFixed(1)},${(cy + Math.sin((k * Math.PI) / 3) * 6.5).toFixed(1)}`).join(' ');
            return <polygon key={tk.id} points={pts} data-sat={tk.id} className={'sat talk ' + talkTone(tk.status) + (on(tk.id) ? '' : ' dim') + (sel?.id === tk.id ? ' selected' : '')}
              onPointerDown={(e) => e.stopPropagation()} onClick={(e) => { e.stopPropagation(); onSelect('q', tk.id); }}><title>{`${tk.id} ${tk.title}（${v(tk.status)}）`}</title></polygon>;
          })}
        </g>
      )}
    </g>
  );
}

function Legend() {
  const { t } = useLang();
  return (
    <div className="legend" aria-label={t('凡例')}>
      <span><i className="lg ok" /> {t('満たす')}</span><span><i className="lg warn" /> {t('一部')}</span><span><i className="lg err" /> {t('抜け')}</span><span><i className="lg dash" /> {t('未連携')}</span>
      <span>◯ {t('機能')}</span><span>⬡ {t('データ')}</span><span>● {t('開発アイテム')}</span><span>⬡ {t('協議（赤＝未回答・橙＝決定待ち）')}</span>
    </div>
  );
}

// ---- 右のパネル ----
type SelectFn = (kind: Sel['kind'], id: string) => void;
function Inspector({ m, sel, cr, setCr, select, go }: { m: MapResult; sel: Sel | null; cr: string | null; setCr: (c: string | null) => void; select: SelectFn; go: Go }) {
  if (!sel) return <Overview m={m} cr={cr} setCr={setCr} select={select} />;
  if (sel.kind === 'f') { const f = m.features.find((x) => x.id === sel.id); return f ? <FeaturePanel m={m} f={f} select={select} /> : null; }
  if (sel.kind === 'd') { const d = m.data.find((x) => x.id === sel.id); return d ? <DataPanel m={m} d={d} select={select} /> : null; }
  if (sel.kind === 'i') return <ItemPanel m={m} id={sel.id} select={select} setCr={setCr} />;
  return <TalkPanel m={m} id={sel.id} select={select} go={go} />;
}

function Row({ children, onClick, label, id }: { children: React.ReactNode; onClick: () => void; label?: string; id?: string }) {
  return <li><button className="linkrow" onClick={onClick} aria-label={label} id={id}>{children}</button></li>;
}

function Overview({ m, cr, setCr, select }: { m: MapResult; cr: string | null; setCr: (c: string | null) => void; select: SelectFn }) {
  const { t, v } = useLang();
  const k = metrics(m);
  const att = attentionList(m);
  const un = unlinkedItems(m);
  return (
    <div data-testid="map-overview" id="map-overview">
      <h2>{t('全体の状況')}</h2>
      <div className="gauges">
        <div className="gauge"><b>{k.features}</b><span>{t('機能')}</span></div>
        <div className="gauge err"><b>{k.need}</b><span>{t('要対応')}</span></div>
        <div className="gauge warn"><b>{k.check}</b><span>{t('要確認')}</span></div>
        <div className="gauge"><b>{k.openItems}/{k.items}</b><span>{t('未了アイテム')}</span></div>
        <div className="gauge warn"><b>{k.openTalks}</b><span>{t('未決の協議')}</span></div>
      </div>
      {un.total > 0 && (
        <details data-testid="unlinked-items" id="unlinked-items">
          <summary>{t('機能に紐づかないアイテム {n} 件（うち未完了 {m} 件）', { n: un.total, m: un.open })}</summary>
          <p className="muted">{t('地図の泡には出ません。変更要求の画面で確かめられます。')}</p>
          <ul className="plain">{un.shown.map((i) => <Row key={i.id} onClick={() => select('i', i.id)}><span className={'pill ' + itemTone(i.status)}>{v(i.status)}</span> <code>{i.id}</code> {i.summary}</Row>)}</ul>
          {un.more > 0 && <p className="muted">{t('ほか {n} 件', { n: un.more })}</p>}
        </details>
      )}
      <h3>{t('変更要求（選ぶと地図を絞り込む）')}</h3>
      {m.crs.length === 0 ? <p className="muted">{t('変更要求はありません。')}</p> : (
        <ul className="plain">
          {m.crs.map((c) => (
            <Row key={c.id} onClick={() => setCr(cr === c.id ? null : c.id)}>
              <span className={cr === c.id ? 'pick' : ''}><code>{c.id}</code> {c.title}</span>
              <span className="bar" aria-label={t('進捗 {n}%', { n: crProgress(c.done, c.total) })}><i style={{ width: `${crProgress(c.done, c.total)}%` }} /></span>
              <span className="muted">{c.done}/{c.total}{(c.cleaned ?? 0) > 0 ? t('（うち整理 {n}）', { n: c.cleaned ?? 0 }) : ''}</span>
            </Row>
          ))}
        </ul>
      )}
      <h3>{t('要注意（重い順）')}</h3>
      {att.length === 0 ? <p className="muted">{t('要注意の機能はありません。')}</p> : (
        <ul className="plain">{att.map((f) => <Row key={f.id} id={'attn-' + f.id} onClick={() => select('f', f.id)}><span className={'pill ' + healthTone(f.health)}>{v(f.health)}</span> {f.name} <span className="muted">{t('未了 {i}・未決 {q}', { i: f.openItems, q: f.openTalks })}</span></Row>)}</ul>
      )}
    </div>
  );
}

function FeaturePanel({ m, f, select }: { m: MapResult; f: MapFeature; select: SelectFn }) {
  const { t, v } = useLang();
  const items = m.items.filter((i) => i.feature === f.id);
  const talks = m.talks.filter((tk) => tk.features.includes(f.id));
  const data = m.edges.filter((e) => e.feature === f.id);
  const grouped = groupItems(items);
  const heading = scopeHeading(f);
  const notes = (f.scopeNotes ?? []).map((n) => ({ label: n.label, why: t(SCOPE_REASON[n.reason] ?? n.reason) }));
  const itemRow = (i: (typeof items)[number]) => <Row key={i.id} onClick={() => select('i', i.id)}><span className={'pill ' + itemTone(i.status)}>{v(i.status)}</span> <code>{i.id}</code> {i.summary}</Row>;
  return (
    // 役割と名前の無い div は、id があっても UI Automation に出ない（spec 05 §5.10）
    <div data-testid="panel-feature" id="panel-feature" role="group" aria-label={f.name} data-id={f.id}>
      <h2>{f.name}</h2>
      <div className="muted"><code>{f.id}</code>{t('・関数 {f}・入口 {e}・層 {l}', { f: f.functions, e: f.entries, l: f.layer })}</div>
      <p><span className={'pill ' + healthTone(f.health)}>{v(f.health)}</span></p>
      <h3>{t('状況（外周リング）')}</h3>
      <ul className="plain">{f.ring.map((s) => <li key={s.key}><span className={'dot ' + s.state} /> {v(s.label)}: {t(RING_WORD[s.state])}{s.state === 'unlinked' && s.key !== 'talk' && s.key !== 'tests' ? t('（まだ元になる機能がありません）') : ''}</li>)}</ul>
      {heading && (
        <div data-testid="scope-notes" id="scope-notes" role="group" aria-label={t(heading)}>
          <p className="muted">{t(heading)}</p>
          <ul className="plain" id="scope-note-list" aria-label={notes.map((n) => `${n.label} ${n.why}`.trim()).join(' / ')}>{notes.map((n, i) => <li key={i}>{n.label && <code>{n.label}</code>} {n.why}</li>)}</ul>
          {(f.scopeMore ?? 0) > 0 && <p className="muted">{t('ほか {n} 件', { n: f.scopeMore ?? 0 })}</p>}
        </div>
      )}
      <h3>{t('開発アイテム（{n}）', { n: items.length })}</h3>
      {items.length === 0 ? <p className="muted">{t('なし')}</p> : (
        <>
          {grouped.open.length === 0 ? <p className="muted">{t('未完了はありません')}</p> : <ul className="plain" data-testid="items-open" id="items-open" aria-label={t('未完了のアイテム')}>{grouped.open.map(itemRow)}</ul>}
          {grouped.done.length > 0 && <details data-testid="items-done" id="items-done"><summary>{t('完了 {n} 件', { n: grouped.done.length })}</summary><ul className="plain">{grouped.done.map(itemRow)}</ul></details>}
          {grouped.excluded.length > 0 && <details data-testid="items-excluded" id="items-excluded"><summary>{t('対象外 {n} 件', { n: grouped.excluded.length })}</summary><ul className="plain">{grouped.excluded.map(itemRow)}</ul></details>}
        </>
      )}
      <h3>{t('協議（{n}）', { n: talks.length })}</h3>
      {talks.length === 0 ? <p className="muted">{t('なし')}</p> : <ul className="plain">{talks.map((tk) => <Row key={tk.id} onClick={() => select('q', tk.id)}><span className={'pill ' + talkTone(tk.status)}>{v(tk.status)}</span> <code>{tk.id}</code> {tk.title}</Row>)}</ul>}
      <h3>{t('データ（{n}）', { n: data.length })}</h3>
      {data.length === 0 ? <p className="muted">{t('なし')}</p> : <ul className="plain">{data.map((e) => <Row key={e.data} onClick={() => select('d', e.data)}>{m.data.find((d) => d.id === e.data)?.name} <span className="muted">{t(ACCESS_WORD[e.access] ?? e.access)}{e.certainty === '推定' ? t('（推定）') : ''}{f.primaryData === e.data ? t('・主に触る') : ''}</span></Row>)}</ul>}
    </div>
  );
}

function DataPanel({ m, d, select }: { m: MapResult; d: MapData; select: SelectFn }) {
  const { t, v } = useLang();
  const es = m.edges.filter((e) => e.data === d.id);
  const w = es.filter((e) => e.access !== 'read'), r = es.filter((e) => e.access !== 'write');
  const list = (xs: typeof es) => xs.length === 0 ? <p className="muted">{t('なし')}</p> : <ul className="plain">{xs.map((e) => <Row key={e.feature} onClick={() => select('f', e.feature)}>{m.features.find((f) => f.id === e.feature)?.name}</Row>)}</ul>;
  return (
    <div data-testid="panel-data" id="panel-data"><h2>{d.name}</h2><div className="muted">{v(d.kind)}</div>
      <h3>{t('書く機能（{n}）', { n: w.length })}</h3>{list(w)}<h3>{t('読む機能（{n}）', { n: r.length })}</h3>{list(r)}</div>
  );
}

function ItemPanel({ m, id, select, setCr }: { m: MapResult; id: string; select: SelectFn; setCr: (c: string | null) => void }) {
  const { t, v } = useLang();
  const it = m.items.find((i) => i.id === id); if (!it) return null;
  const blockers = m.talks.filter((tk) => tk.blocks.includes(id));
  const f = m.features.find((x) => x.id === it.feature);
  return (
    <div data-testid="panel-item" id="panel-item"><h2><code>{it.id}</code></h2><p>{it.summary}</p>
      <p><span className={'pill ' + itemTone(it.status)}>{v(it.status)}</span> <span className="muted">{v(it.kind)}</span></p>
      <h3>{t('変更要求')}</h3><ul className="plain"><Row onClick={() => setCr(it.cr)}><code>{it.cr}</code>{t('（この変更だけ地図で見る）')}</Row></ul>
      <h3>{t('機能')}</h3>{f ? <ul className="plain"><Row onClick={() => select('f', f.id)}>{f.name}</Row></ul> : <p className="muted">{t('どの機能にも属していません（対象の関数が確定した機能の範囲に無い）。')}</p>}
      <h3>{t('止めている協議（{n}）', { n: blockers.length })}</h3>
      {blockers.length === 0 ? <p className="muted">{t('なし')}</p> : <ul className="plain">{blockers.map((tk) => <Row key={tk.id} onClick={() => select('q', tk.id)}><span className={'pill ' + talkTone(tk.status)}>{v(tk.status)}</span> {tk.title}</Row>)}</ul>}
      {isOpenItem(it.status) ? null : <p className="muted">{t('完了しています。')}</p>}
    </div>
  );
}

function TalkPanel({ m, id, select, go }: { m: MapResult; id: string; select: SelectFn; go: Go }) {
  const { t, v } = useLang();
  const tk = m.talks.find((q) => q.id === id); if (!tk) return null;
  return (
    <div data-testid="panel-talk" id="panel-talk"><h2>{tk.title}</h2><div className="muted"><code>{tk.id}</code>{tk.elapsed != null ? t('・{n} 日', { n: tk.elapsed }) : ''}</div>
      <p><span className={'pill ' + talkTone(tk.status)}>{v(tk.status)}</span></p>
      <h3>{t('関係する機能（{n}）', { n: tk.features.length })}</h3>
      {tk.features.length === 0 ? <p className="muted">{t('なし')}</p> : <ul className="plain">{tk.features.map((fid) => <Row key={fid} onClick={() => select('f', fid)}>{m.features.find((f) => f.id === fid)?.name ?? fid}</Row>)}</ul>}
      <h3>{t('止めているアイテム（{n}）', { n: tk.blocks.length })}</h3>
      {tk.blocks.length === 0 ? <p className="muted">{t('なし')}</p> : <ul className="plain">{tk.blocks.map((i) => <Row key={i} onClick={() => select('i', i)}><code>{i}</code></Row>)}</ul>}
      <p><button className="btn primary" onClick={() => go('discussions', tk.id)} data-action="open-talk" id="act-open-talk">{t('未決一覧で開いて、案を決める')}</button></p>
    </div>
  );
}
