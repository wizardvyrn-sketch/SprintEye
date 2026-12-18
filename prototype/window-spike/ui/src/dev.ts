// 画面だけの開発ページ(R-11)。Vite の開発サーバーで開く: npm run dev → http://localhost:5173/dev.html
// 窓の中なら本物の転送層、ブラウザなら模擬。window.__traceDebug は開発用の調査口(CDP プローブ dbg.py が読む)。
import { BridgeClient } from './client.ts';
import { autoTransport, MockError } from './transport.ts';

const errors: string[] = [];
addEventListener('error', (e) => errors.push(`error: ${e.message}`));
addEventListener('unhandledrejection', (e) => errors.push(`rejection: ${(e.reason && e.reason.code) || e.reason}`));

const { transport, mock } = autoTransport({
  typed: (p: { name: string }) => ({ greeting: 'hi ' + p.name }),
  conflict: () => { throw new MockError('E_CONFLICT', 'changed since read', { changed: ['C2611_001'] }); },
  slow: async (p: { steps: number }, ctx) => { for (let i = 1; i <= p.steps; i++) { await new Promise((r) => setTimeout(r, 30)); if (ctx.cancelled()) break; ctx.progress({ phase: 'scan', done: i, total: p.steps }); } return { done: p.steps }; },
});
const client = new BridgeClient(transport, { ui: 'dev' });
(window as any).__traceDebug = { client, mock, errors, state: () => ({ ...client.debugState(), mock, errors }) };

const out = document.getElementById('out')!;
const log = (s: string) => { out.textContent += '\n' + s; };
(async () => {
  out.textContent = `transport: ${mock ? 'mock' : 'webview'}`;
  const h = await client.hello(); log(`hello ok: contract ${h.contract}, types ${h.types.join(',')}`);
  log('typed: ' + JSON.stringify(await client.call('typed', { name: 'dev' })));
  try { await client.call('conflict', {}); } catch (e: any) { log(`conflict: ${e.code} retryable=${e.retryable}`); }
  const prog: number[] = [];
  log('slow: ' + JSON.stringify(await client.call('slow', { steps: 3 }, { onProgress: (p) => prog.push(p.done) })) + ' progress=' + prog.join(','));
  log('DONE');
})().catch((e) => { log('FAILED ' + e); });
