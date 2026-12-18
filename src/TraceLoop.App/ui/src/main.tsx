import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { BridgeClient } from './client.ts';
import { mockTransport, webviewTransport } from './transport.ts';
import { mockHandlers } from './mock.ts';
import { App } from './app.tsx';
import { runSelfTest } from './selftest.ts';
import { runShots } from './shots.ts';
import './styles.css';

// 本物の窓（WebView2）の中では chrome.webview、窓の外（Vite の開発サーバー・ブラウザ）では模擬の転送層。画面のコードは同じ道を通る
const wv = (window as unknown as { chrome?: { webview?: Parameters<typeof webviewTransport>[0] } }).chrome?.webview;
const params = new URLSearchParams(location.search);
const useMock = !wv || params.has('mock');
const client = new BridgeClient(useMock ? mockTransport(mockHandlers(), { app: 'mock' }) : webviewTransport(wv!), { ui: 'traceloop-ui' });

async function boot() {
  const root = document.getElementById('root')!;
  try {
    await client.hello();
  } catch (e) {
    root.textContent = '契約の版が合わないか、本体と通信できません: ' + (e instanceof Error ? e.message : String(e));
    return;
  }
  createRoot(root).render(<StrictMode><App client={client} /></StrictMode>);
  if (params.has('selftest') && wv) void runSelfTest(client);
  if (params.has('shots') && wv) void runShots(client);   // 手順書の画像の作成（TraceLoop.exe shots）
}
void boot();
