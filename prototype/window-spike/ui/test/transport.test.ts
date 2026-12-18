// 模擬の転送層(R-11)のテスト。本物と同じ契約の形で応答し、画面のコード(client.ts)が同じ道を通ることを確かめる。
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { BridgeClient } from '../src/client.ts';
import { mockTransport, MockError } from '../src/transport.ts';

const mk = () => new BridgeClient(mockTransport({
  typed: (p: { name: string }) => ({ greeting: 'hi ' + p.name }),
  conflict: () => { throw new MockError('E_CONFLICT', 'changed', { changed: ['C2611_001'] }); },
  boom: () => { throw new Error('SECRET'); },
  slow: async (p: { steps: number }, ctx: any) => { for (let i = 1; i <= p.steps; i++) { await new Promise((r) => setTimeout(r, 10)); if (ctx.cancelled()) break; ctx.progress({ phase: 'x', done: i, total: p.steps }); } return { done: p.steps }; },
}, { app: 'mock-test' }));

test('模擬: hello は本物と同じ形（版・登録された種類・上限）', async () => {
  const r = await mk().hello();
  assert.equal(r.contract, '1.0'); assert.equal(r.app, 'mock-test'); assert.deepEqual(r.types, ['boom', 'conflict', 'slow', 'typed']);
});
test('模擬: 結果・BridgeError（code と details）・未知の type', async () => {
  const c = mk(); await c.hello();
  assert.deepEqual(await c.call('typed', { name: 'A' }), { greeting: 'hi A' });
  await assert.rejects(c.call('conflict', {}), (e: any) => e.code === 'E_CONFLICT' && !e.retryable && (e.details as any).changed[0] === 'C2611_001');
  await assert.rejects(c.call('echo', {}), (e: any) => e.code === 'E_UNKNOWN_TYPE');
});
test('模擬: 想定外の例外は E_INTERNAL（内容は出ない）', async () => {
  const c = mk(); await c.hello();
  await assert.rejects(c.call('boom', {}), (e: any) => e.code === 'E_INTERNAL' && !JSON.stringify(e).includes('SECRET'));
});
test('模擬: 進捗と中断（E_CANCELLED）', async () => {
  const c = mk(); await c.hello(); const prog: number[] = []; const ac = new AbortController();
  await assert.rejects(c.call('slow', { steps: 50 }, { signal: ac.signal, onProgress: (p) => { prog.push(p.done); if (prog.length === 2) ac.abort(); } }), (e: any) => e.code === 'E_CANCELLED');
  assert.ok(prog.length >= 2 && prog.length < 50);
});
test('開発用の調査口 debugState: 実行中・直近（種類・結果・コード・所要だけ）', async () => {
  const c = mk(); await c.hello(); await c.call('typed', { name: 'A' }); await c.call('conflict', {}).catch(() => {});
  const p = c.call('slow', { steps: 3 }); const s = c.debugState();
  assert.equal(s.contract, '1.0'); assert.equal(s.inflight.length, 1); assert.equal(s.inflight[0].type, 'slow');
  await p;
  const d = c.debugState();
  assert.deepEqual(d.recent.map((r) => [r.type, r.outcome, r.code]), [['hello', 'ok', undefined], ['typed', 'ok', undefined], ['conflict', 'error', 'E_CONFLICT'], ['slow', 'ok', undefined]]);
  assert.ok(d.recent.every((r) => Object.keys(r).every((k) => ['type', 'outcome', 'code', 'ms'].includes(k))));   // payload・結果の中身は持たない
});
