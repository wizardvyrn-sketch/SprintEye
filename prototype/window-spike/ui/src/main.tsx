import { StrictMode, useEffect, useRef, useState } from 'react';
import { createRoot } from 'react-dom/client';
import cytoscape from 'cytoscape';
import elk from 'cytoscape-elk';
import ELK from 'elkjs/lib/elk-api.js';
import workerUrl from 'elkjs/lib/elk-worker.min.js?url';

cytoscape.use(elk);

// ---- 橋渡し(window-spike と同じ契約) ----
const wv = (window as any).chrome?.webview;
let seq = 0;
const pending = new Map<string, { resolve: (v: any) => void; reject: (e: any) => void }>();
wv?.addEventListener('message', (e: any) => {
  const m = e.data;
  if (m.ok === undefined) return;
  const p = pending.get(m.id);
  if (p) { pending.delete(m.id); m.ok ? p.resolve(m.result) : p.reject(new Error(m.error.message)); }
});
const call = (type: string, payload?: unknown) => new Promise<any>((resolve, reject) => {
  const id = String(++seq);
  pending.set(id, { resolve, reject });
  wv.postMessage({ id, type, payload });
});

// ---- 架空のグラフ: 機能(親)の下に関数を置く。規模の確認用 ----
function graph(n: number) {
  const groups = Math.max(3, Math.round(n / 12));
  const els: cytoscape.ElementDefinition[] = [];
  for (let g = 0; g < groups; g++) els.push({ data: { id: 'g' + g, label: 'F' + g } });
  for (let i = 0; i < n; i++) els.push({ data: { id: 'n' + i, label: 'fn' + i, parent: 'g' + (i % groups) } });
  for (let i = 1; i < n; i++) {
    els.push({ data: { id: 'e' + i, source: 'n' + ((i * 7) % i), target: 'n' + i } });
    if (i % 3 === 0) els.push({ data: { id: 'x' + i, source: 'n' + ((i * 13 + 5) % n), target: 'n' + i } });
  }
  return els.filter((e) => e.data.source === undefined || e.data.source !== e.data.target);
}

const style: any = [
  { selector: 'node', style: { label: 'data(label)', 'font-size': 8, color: '#cfe3ff', 'background-color': '#3aa0ff', width: 18, height: 18 } },
  { selector: ':parent', style: { 'background-color': '#14233f', 'border-color': '#3aa0ff', 'border-width': 1 } },
  { selector: 'edge', style: { width: 1, 'line-color': '#4a6a94', 'curve-style': 'straight', 'target-arrow-shape': 'triangle', 'arrow-scale': 0.6, 'target-arrow-color': '#4a6a94' } },
  { selector: 'node:selected', style: { 'background-color': '#ffb020' } },
];

async function layout(cy: cytoscape.Core, algorithm: string) {
  const t0 = performance.now();
  const l = cy.layout({ name: 'elk', elk: { algorithm, 'elk.direction': 'RIGHT', 'elk.hierarchyHandling': 'INCLUDE_CHILDREN' }, animate: false, fit: true } as any);
  const done = l.promiseOn('layoutstop');
  l.run();
  await done;
  return performance.now() - t0;
}

const inked = (root: HTMLElement) => [...root.querySelectorAll('canvas')].some((c) => {
  const d = c.getContext('2d')?.getImageData(0, 0, c.width, c.height).data;
  if (!d) return false;
  for (let i = 3; i < d.length; i += 4) if (d[i] !== 0) return true;
  return false;
});
const frame = () => new Promise((r) => requestAnimationFrame(() => setTimeout(r, 50)));
// 遅い実行機では配置の直後の 1 フレームにまだ何も描かれていないことがある: 描かれるまで最大 3 秒待つ（描かれなければ次の assert が落ちる）
const drawn = async (root: HTMLElement) => { for (const until = performance.now() + 3000; !inked(root) && performance.now() < until;) await frame(); };
const ranOnce = { value: false };

function App() {
  const box = useRef<HTMLDivElement>(null);
  const [selected, setSelected] = useState('');
  const [lines, setLines] = useState<string[]>([]);
  const latest = useRef('');
  latest.current = selected;

  useEffect(() => {
    if (ranOnce.value) return; // StrictMode の二重実行を避ける
    ranOnce.value = true;
    (async () => {
      const results: { name: string; ok: boolean; detail?: string }[] = [];
      const t = async (name: string, fn: () => Promise<string | void>) => {
        try {
          const detail = (await fn()) ?? undefined;
          results.push({ name, ok: true, detail });
          setLines((l) => [...l, `OK ${name} ${detail ?? ''}`]);
        } catch (e: any) {
          results.push({ name, ok: false, detail: String(e?.message ?? e) });
          setLines((l) => [...l, `NG ${name} ${e?.message ?? e}`]);
        }
      };
      const assert = (c: unknown, m: string) => { if (!c) throw new Error(m); };

      await t('React が描画された', async () => { assert(document.querySelector('#title')?.textContent === 'window-spike-react', 'title'); });
      await t('橋渡しの往復', async () => {
        assert(wv, 'chrome.webview なし');
        const r = await call('ping', { s: 'こんにちは' });
        assert(r.echo.s === 'こんにちは', 'echo');
      });

      let cy: cytoscape.Core | undefined;
      for (const n of [50, 200, 500, 1000]) {
        await t(`ELK layered ${n} 関数`, async () => {
          cy?.destroy();
          const t0 = performance.now();
          cy = cytoscape({ container: box.current!, elements: graph(n), style });
          const initMs = performance.now() - t0;
          const ms = await layout(cy, 'layered');
          await frame();
          await drawn(box.current!);
          assert(inked(box.current!), 'canvas is blank');
          return `辺 ${cy.edges().length}、作成 ${initMs.toFixed(0)}ms、配置 ${ms.toFixed(0)}ms`;
        });
      }
      await t('ELK stress 200 関数', async () => {
        cy?.destroy();
        cy = cytoscape({ container: box.current!, elements: graph(200), style });
        return (await layout(cy, 'stress')).toFixed(0) + 'ms';
      });
      await t('ELK を Web Worker で実行(1000 関数)', async () => {
        const els = graph(1000);
        const nodes = els.filter((e) => e.data.parent).map((e) => ({ id: e.data.id!, width: 18, height: 18 }));
        const edges = els.filter((e) => e.data.source).map((e) => ({ id: e.data.id!, sources: [e.data.source!], targets: [e.data.target!] }));
        const api = new ELK({ workerUrl });
        // 配置の間に主スレッドが止まらないことを、タイマーの最大の遅れで測る
        let last = performance.now(), maxGap = 0;
        const timer = setInterval(() => { const n = performance.now(); maxGap = Math.max(maxGap, n - last); last = n; }, 10);
        const t0 = performance.now();
        const r = await api.layout({ id: 'root', layoutOptions: { 'elk.algorithm': 'layered' }, children: nodes, edges });
        clearInterval(timer);
        assert(r.children?.length === 1000, 'children');
        assert(maxGap < 200, 'main thread blocked ' + maxGap.toFixed(0) + 'ms');
        return `配置 ${(performance.now() - t0).toFixed(0)}ms、主スレッドの最大の遅れ ${maxGap.toFixed(0)}ms`;
      });
      await t('選択が React の状態に届く', async () => {
        cy!.on('select', 'node', (e) => setSelected(e.target.id()));
        cy!.$id('n3').select();
        await frame();
        assert(latest.current === 'n3', 'selected=' + latest.current);
      });
      await t('拡大の 60 回の再描画', async () => {
        const t0 = performance.now();
        for (let i = 0; i < 60; i++) {
          cy!.zoom(cy!.zoom() * (i % 2 ? 1.02 : 0.98));
          await new Promise((r) => requestAnimationFrame(r));
        }
        return `平均 ${((performance.now() - t0) / 60).toFixed(1)}ms/回`;
      });
      const passed = results.every((r) => r.ok);
      if (wv) await call('selftest.report', { passed, results, ua: navigator.userAgent });
    })();
  }, []);

  return (
    <div style={{ font: '13px system-ui', color: '#cfe3ff', background: '#0b1220', height: '100vh', display: 'grid', gridTemplateRows: 'auto 1fr auto' }}>
      <h1 id="title" style={{ margin: 8, fontSize: 16 }}>window-spike-react</h1>
      <div ref={box} style={{ minHeight: 0 }} />
      <pre style={{ margin: 8, maxHeight: 180, overflow: 'auto' }}>{`選択: ${selected}\n${lines.join('\n')}`}</pre>
    </div>
  );
}

createRoot(document.getElementById('root')!).render(<StrictMode><App /></StrictMode>);
