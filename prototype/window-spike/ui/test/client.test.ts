// 契約 v1 のクライアントのテスト(R-09)。Node の組み込みテストランナーで動く: node --test test/client.test.ts
//   A. 適合: C# の本物の Bridge が出した JSON(transcript.json。`window-spike bridge-transcript` で作る)をクライアントが読めるか
//   B. 振る舞い: 時間切れ・無音の見張り・中断・再試行・切断・版(偽のサーバー)
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { BridgeClient, BridgeError } from '../src/client.ts';
import type { Transport } from '../src/client.ts';
import type { Incoming } from '../src/contract.generated.ts';

type Scene = { name: string; script: { when: string; emit: Incoming[] }[] };
const transcript: Scene[] = JSON.parse(readFileSync(new URL('./transcript.json', import.meta.url), 'utf-8'));
const scene = (name: string) => transcript.find((s) => s.name === name)!;

class FakeTransport implements Transport {
  sent: any[] = [];
  handler: (m: Incoming) => void = () => {};
  onSend: (m: any) => void = () => {};
  send(m: unknown) { this.sent.push(m); this.onSend(m); }
  onMessage(h: (m: Incoming) => void) { this.handler = h; }
  emit(m: Incoming) { this.handler(m); }
}
const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
const ids = () => { let n = 0; return () => String(++n); };

/** 記録の再生: クライアントが `when` の要求を送ったら、記録した出力を順に返す */
function replay(name: string) {
  const t = new FakeTransport(); const s = scene(name);
  t.onSend = (m) => {
    const hit = s.script.find((x) => x.when === 'send:' + m.id);
    if (hit) setTimeout(() => hit.emit.forEach((e) => t.emit(e)), 0);
  };
  return t;
}

// ---- A. 適合 ----
test('適合: hello(版・登録された種類・上限)', async () => {
  const t = replay('hello'); const c = new BridgeClient(t, { newId: ids() });
  const r = await c.hello();
  assert.equal(r.contract, '1.0'); assert.ok(r.types.includes('typed')); assert.equal(r.limits.maxMessageBytes, 16 * 1024 * 1024);
  assert.equal(t.sent[0].type, 'hello'); assert.equal(t.sent[0].payload.contract, '1.0');
});
test('適合: 型どおりの要求の結果', async () => {
  const c = new BridgeClient(replay('typed-ok'), { newId: ids() });
  assert.deepEqual(await c.call('typed', { name: 'A' }), { greeting: 'hi A' });
});
test('適合: E_INVALID_PAYLOAD は BridgeError(source=server・再試行なし)', async () => {
  const t = replay('typed-invalid'); const c = new BridgeClient(t, { newId: ids() });
  await assert.rejects(c.call('typed', { name: 'A' }), (e: any) => e instanceof BridgeError && e.code === 'E_INVALID_PAYLOAD' && e.source === 'server' && !e.retryable);
  assert.equal(t.sent.length, 1);
});
test('適合: 想定外の例外は E_INTERNAL（内容なし・ref あり）', async () => {
  const c = new BridgeClient(replay('internal'), { newId: ids() });
  await assert.rejects(c.call('boom', {}), (e: any) => e.code === 'E_INTERNAL' && e.message === 'internal error' && typeof (e.details as any).ref === 'string' && !JSON.stringify(e).includes('SECRET'));
});
test('適合: E_LEDGER_BUSY は自動で 3 回再試行（計 4 回送る）して、最後にエラー', async () => {
  const t = replay('ledger-busy'); const c = new BridgeClient(t, { newId: ids() });
  await assert.rejects(c.call('busy', {}, { retry: { backoffMs: 5 } }), (e: any) => e.code === 'E_LEDGER_BUSY' && e.retryable && (e.details as any).holder.host === 'PC1');
  assert.equal(t.sent.filter((m) => m.type === 'busy').length, 4);
});
test('適合: E_CONFLICT は再試行しない（変わった ID が details に）', async () => {
  const t = replay('conflict'); const c = new BridgeClient(t, { newId: ids() });
  await assert.rejects(c.call('conflict', {}), (e: any) => e.code === 'E_CONFLICT' && !e.retryable && (e.details as any).changed.length === 2);
  assert.equal(t.sent.length, 1);
});
test('適合: ジョブの進捗を受け取り、abort で cancel を送り、E_CANCELLED になる', async () => {
  const t = replay('job-cancel'); const c = new BridgeClient(t, { newId: ids() });
  const ac = new AbortController(); const prog: number[] = [];
  const p = c.call('slow', { steps: 100, stepMs: 15 }, { signal: ac.signal, onProgress: (x) => { prog.push(x.done); if (prog.length === 1) ac.abort(); } });
  await assert.rejects(p, (e: any) => e.code === 'E_CANCELLED' && e.source === 'server');
  assert.ok(prog.length >= 1 && prog[0] === 1);
  assert.deepEqual(t.sent.find((m) => m.type === 'cancel').payload, { target: '1' });
});
test('適合: コミット点を過ぎた書き込みは、abort しても成功の結果を返す', async () => {
  const t = replay('commit-no-cancel'); const c = new BridgeClient(t, { newId: ids() });
  const ac = new AbortController(); const p = c.call('commit', { ms: 200 }, { signal: ac.signal });
  await sleep(5); ac.abort();
  assert.deepEqual(await p, { written: 1 });
});
test('適合: 通知（event）', async () => {
  const t = replay('event'); const c = new BridgeClient(t, { newId: ids() }); const got: any[] = [];
  c.onEvent((n, p) => got.push([n, p]));
  t.emit(scene('event').script[0].emit[0]);
  assert.deepEqual(got, [['ledger.changed', { ids: ['F2611_001'] }]]);
});

// ---- B. 振る舞い ----
test('時間切れ: 応答が来なければ deadline + 猶予で E_TIMEOUT(source=ui) にして cancel を送る', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids(), graceMs: 20 });
  const t0 = Date.now();
  await assert.rejects(c.call('hang', {}, { deadlineMs: 30 }), (e: any) => e.code === 'E_TIMEOUT' && e.source === 'ui');
  assert.ok(Date.now() - t0 >= 45); assert.equal(t.sent[0].deadlineMs, 30);
  assert.ok(t.sent.some((m) => m.type === 'cancel' && m.payload.target === '1'));
  assert.equal(c.inflight, 0);
});
test('時間切れのあとに届いた応答は捨てる（例外にならない）', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids(), graceMs: 5 });
  await assert.rejects(c.call('echo', {}, { deadlineMs: 5 }), (e: any) => e.code === 'E_TIMEOUT');
  t.emit({ id: '1', ok: true, result: {} }); await sleep(5); assert.equal(c.inflight, 0);
});
test('ジョブの無音: 進捗が来なければ stallMs で E_TIMEOUT(stalled)', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids(), stallMs: 30 });
  await assert.rejects(c.call('slow', { steps: 1 }), (e: any) => e.code === 'E_TIMEOUT' && (e.details as any).stalled === true);
  assert.equal(t.sent[0].deadlineMs, undefined);   // ジョブに deadline は付けない
});
test('ジョブの無音: 進捗が来る間は延長される', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids(), stallMs: 50 });
  const p = c.call('slow', { steps: 5 });
  for (let i = 1; i <= 5; i++) { await sleep(25); t.emit({ type: 'progress', id: '1', payload: { phase: 'x', done: i, total: 5 } }); }
  t.emit({ id: '1', ok: true, result: { done: 5 } });
  assert.deepEqual(await p, { done: 5 });
});
test('abort に C# が答えない場合は cancelWaitMs で E_CANCELLED(source=ui)', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids(), cancelWaitMs: 20 });
  const ac = new AbortController(); const p = c.call('hang', {}, { signal: ac.signal });
  ac.abort();
  await assert.rejects(p, (e: any) => e.code === 'E_CANCELLED' && e.source === 'ui');
  assert.equal(t.sent.filter((m) => m.type === 'cancel').length, 2);   // abort の cancel + 打ち切り時の cancel（C# は冪等に扱う）
});
test('送る前に abort 済みなら要求を出さない', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids() });
  const ac = new AbortController(); ac.abort();
  await assert.rejects(c.call('echo', {}, { signal: ac.signal }), (e: any) => e.code === 'E_CANCELLED');
  assert.equal(t.sent.length, 0);
});
test('dispose: 待っている要求はすべて E_CANCELLED で終わる。以後の呼び出しも失敗', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids() });
  const ps = [c.call('hang', {}), c.call('read', {})].map((p) => assert.rejects(p, (e: any) => e.code === 'E_CANCELLED'));
  c.dispose(); await Promise.all(ps);
  assert.equal(c.inflight, 0);
  await assert.rejects(c.call('echo', {}), (e: any) => e.code === 'E_CANCELLED');
});
test('版: サーバーの major が違えば E_VERSION(source=ui)', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids() });
  t.onSend = (m) => setTimeout(() => t.emit({ id: m.id, ok: true, result: { contract: '2.0', app: 'x', ledgerSchema: '1', types: [], limits: { maxMessageBytes: 1, progressIntervalMs: 1, queryDeadlineMs: 1, commandDeadlineMs: 1 } } }), 0);
  await assert.rejects(c.hello(), (e: any) => e.code === 'E_VERSION' && e.source === 'ui');
});
test('E_BUSY（別のジョブが実行中）は自動で再試行しない（利用者の判断）', async () => {
  const t = new FakeTransport(); const c = new BridgeClient(t, { newId: ids() });
  t.onSend = (m) => setTimeout(() => t.emit({ id: m.id, ok: false, error: { code: 'E_BUSY', message: 'x', retryable: true, details: { running: { type: 'slow', id: '9' } } } }), 0);
  await assert.rejects(c.call('slow', { steps: 1 }), (e: any) => e.code === 'E_BUSY');
  assert.equal(t.sent.length, 1);
});
