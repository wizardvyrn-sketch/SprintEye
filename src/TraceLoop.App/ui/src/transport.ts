// 転送層(R-11、spec 08 §8.4)。本物(WebView2 の postMessage)と、画面だけの開発用の模擬(`chrome.webview` が無いとき)。
// 模擬は「type → ハンドラ」で応答する。契約(hello・cancel・進捗・エラー)は本物と同じ形で返すので、
// 画面のコード(client.ts を通る部分)は本物と模擬で同じ道を通る。Vite の開発サーバーで画面を単独で開発できる。
import type { Incoming, Progress } from './contract.generated.ts';
import { CONTRACT_VERSION, MAX_MESSAGE_BYTES, PROGRESS_INTERVAL_MS, DEFAULT_DEADLINE_MS } from './contract.generated.ts';
import type { Transport } from './client.ts';

/** 本物: WebView2 の窓の中。`window.chrome.webview` */
export function webviewTransport(wv: { postMessage(m: unknown): void; addEventListener(t: 'message', h: (e: { data: Incoming }) => void): void }): Transport {
  return {
    send: (m) => wv.postMessage(m),
    onMessage: (h) => wv.addEventListener('message', (e) => h(e.data)),
  };
}

export interface MockCtx { id: string; progress(p: Progress): void; cancelled(): boolean }
export type MockHandler = (payload: any, ctx: MockCtx) => unknown | Promise<unknown>;
/** ハンドラから投げると、本物と同じ形のエラー応答になる */
export class MockError extends Error {
  code: string; details?: unknown;
  constructor(code: string, message: string, details?: unknown) { super(message); this.code = code; this.details = details; }
}

export interface MockOptions {
  app?: string;
  /** 応答の遅れ(ms)。時間切れ・進捗の見え方を画面で確かめるとき */
  latencyMs?: number;
  /** 送受信の記録(開発者ツール・テスト用)。内容を含むので開発専用 */
  trace?: (dir: 'send' | 'recv', m: unknown) => void;
}

export function mockTransport(handlers: Record<string, MockHandler>, opts: MockOptions = {}): Transport & { received: unknown[] } {
  let on: (m: Incoming) => void = () => {};
  const cancelled = new Set<string>();
  const received: unknown[] = [];
  const emit = (m: Incoming) => { opts.trace?.('recv', m); setTimeout(() => on(m), 0); };
  const fail = (id: string, code: string, message: string, details?: unknown) =>
    emit({ id, ok: false, error: { code: code as never, message, retryable: code === 'E_BUSY' || code === 'E_LEDGER_BUSY', details } });
  return {
    received,
    onMessage: (h) => { on = h; },
    send(raw) {
      const m = raw as { id: string; type: string; payload?: any };
      received.push(m); opts.trace?.('send', m);
      void (async () => {
        if (opts.latencyMs) await new Promise((r) => setTimeout(r, opts.latencyMs));
        if (m.type === 'hello') {
          if (String(m.payload?.contract).split('.')[0] !== CONTRACT_VERSION.split('.')[0]) return fail(m.id, 'E_VERSION', 'contract major version differs', { server: CONTRACT_VERSION, client: m.payload?.contract });
          return emit({ id: m.id, ok: true, result: { contract: CONTRACT_VERSION, app: opts.app ?? 'mock', ledgerSchema: '1', types: Object.keys(handlers).sort(),
            limits: { maxMessageBytes: MAX_MESSAGE_BYTES, progressIntervalMs: PROGRESS_INTERVAL_MS, queryDeadlineMs: DEFAULT_DEADLINE_MS.query, commandDeadlineMs: DEFAULT_DEADLINE_MS.command } } });
        }
        if (m.type === 'cancel') {
          const t = m.payload?.target as string;
          cancelled.add(t);
          return emit({ id: m.id, ok: true, result: { cancelled: true } });
        }
        const h = handlers[m.type];
        if (!h) return fail(m.id, 'E_UNKNOWN_TYPE', `unknown type: ${m.type}`);
        try {
          const result = await h(m.payload, { id: m.id, progress: (p) => emit({ type: 'progress', id: m.id, payload: p }), cancelled: () => cancelled.has(m.id) });
          if (cancelled.has(m.id)) return fail(m.id, 'E_CANCELLED', 'cancelled');
          // 本物は JSON で渡るので、模擬も写しを渡す（実体を渡すと、画面が読み直さなくても表示が変わり、読み直し忘れを見逃す。0.91A）
          emit({ id: m.id, ok: true, result: result === undefined ? result : JSON.parse(JSON.stringify(result)) });
        } catch (e) {
          if (e instanceof MockError) fail(m.id, e.code, e.message, e.details);
          else fail(m.id, 'E_INTERNAL', 'internal error', { ref: 'mock' });
        }
      })();
    },
  };
}

/** 窓の中なら本物、なければ模擬(開発サーバー) */
export function autoTransport(handlers: Record<string, MockHandler>, opts?: MockOptions): { transport: Transport; mock: boolean } {
  const wv = (globalThis as any).chrome?.webview;
  // ?mock=1 は窓の中でも模擬を使う(窓の中の画面の見た目だけを確かめるとき)
  const forceMock = typeof location !== 'undefined' && new URLSearchParams(location.search).get('mock') === '1';
  return wv && !forceMock ? { transport: webviewTransport(wv), mock: false } : { transport: mockTransport(handlers, opts), mock: true };
}
