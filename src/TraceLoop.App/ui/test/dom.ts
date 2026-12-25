// 画面の部品テストの土台（0.91A、spec 08 §8.2）: jsdom の上で本物の App を模擬の転送層につないで動かす。
// 依存は開発時の jsdom だけ。tsx は同梱の typescript で変換する（Vite は通さない）。画面の見た目・並び・フォーカスの挙動は確かめられない（StateScope と目視の役目）。
import { registerHooks } from 'node:module';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { JSDOM } from 'jsdom';
import ts from 'typescript';

registerHooks({
  load(url, context, next) {
    if (!url.endsWith('.tsx')) return next(url, context);
    const file = fileURLToPath(url);
    const source = ts.transpileModule(readFileSync(file, 'utf8'), { fileName: file, compilerOptions: { target: ts.ScriptTarget.ES2022, module: ts.ModuleKind.ESNext, jsx: ts.JsxEmit.ReactJSX, inlineSourceMap: true } }).outputText;
    return { format: 'module', source, shortCircuit: true };
  },
});

const dom = new JSDOM('<!doctype html><html lang="ja"><body></body></html>', { url: 'http://localhost/', pretendToBeVisual: true });
const g = globalThis as unknown as Record<string, unknown>;
for (const k of ['window', 'document', 'location', 'HTMLElement', 'HTMLInputElement', 'HTMLSelectElement', 'Element', 'Node', 'Event', 'MouseEvent', 'KeyboardEvent', 'localStorage', 'requestAnimationFrame', 'cancelAnimationFrame', 'getComputedStyle'])
  Object.defineProperty(g, k, { value: k === 'window' ? dom.window : (dom.window as unknown as Record<string, unknown>)[k], configurable: true, writable: true });
Object.defineProperty(g, 'navigator', { value: dom.window.navigator, configurable: true });
g.ResizeObserver ??= class { observe() {} unobserve() {} disconnect() {} };
g.IS_REACT_ACT_ENVIRONMENT = true;

const { act, createElement } = await import('react');
const { createRoot } = await import('react-dom/client');
const { App } = await import('../src/app.tsx');
const { BridgeClient } = await import('../src/client.ts');
const { mockTransport } = await import('../src/transport.ts');
const { mockHandlers } = await import('../src/mock.ts');

const pause = (ms: number) => act(async () => { await new Promise((r) => setTimeout(r, ms)); });

/** 画面を 1 つ開く。sent は送った要求（種類と中身）。操作は id で行い、id が無い・押せないときはその場で落とす（黙って進まない）。 */
export async function open(screen: string) {
  dom.reconfigure({ url: `http://localhost/?lang=ja&screen=${screen}` });
  g.location = dom.window.location;
  document.body.innerHTML = '<div id="root"></div>';
  const transport = mockTransport(mockHandlers(), { app: 'test' });
  const client = new BridgeClient(transport, { ui: 'test' });
  await client.hello();
  const root = createRoot(document.getElementById('root')!);
  await act(async () => { root.render(createElement(App, { client })); });
  const el = <T extends HTMLElement = HTMLInputElement>(id: string): T => (document.getElementById(id) as T | null) ?? (() => { throw new Error(`画面に #${id} がありません`); })();
  /** 条件が成り立つまで待つ（1 秒まで）。最後の値を返すので、assert の失敗に実際の値が出る */
  const until = async <V>(read: () => V, ok: (x: V) => boolean) => { for (let i = 0; i < 50 && !ok(read()); i++) await pause(20); return read(); };
  const set = async (id: string, value: string) => {
    const e = el(id);
    const proto = e.tagName === 'SELECT' ? dom.window.HTMLSelectElement.prototype : dom.window.HTMLInputElement.prototype;
    await act(async () => { Object.getOwnPropertyDescriptor(proto, 'value')!.set!.call(e, value); e.dispatchEvent(new dom.window.Event(e.tagName === 'SELECT' ? 'change' : 'input', { bubbles: true })); });
  };
  const click = async (id: string) => {
    const e = el(id);
    if (e.disabled) throw new Error(`#${id} は押せない状態です`);
    await act(async () => { e.click(); });
    await pause(20);
  };
  const ready = () => document.querySelector('main') !== null && !document.querySelector('main')!.textContent!.includes('読み込み中');
  if (!await until(ready, (x) => x)) throw new Error(`画面 ${screen} が開きません: ${document.body.textContent}`);
  return { el, set, click, until, text: (id: string) => document.getElementById(id)?.textContent ?? '', html: () => document.body.innerHTML,
    sent: () => (transport.received as { type: string; payload: unknown }[]), close: () => act(async () => root.unmount()) };
}
