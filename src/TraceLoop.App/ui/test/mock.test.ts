import { test } from 'node:test';
import assert from 'node:assert/strict';
import { BridgeClient, BridgeError } from '../src/client.ts';
import { mockTransport } from '../src/transport.ts';
import { mockHandlers } from '../src/mock.ts';

function rig() {
  const client = new BridgeClient(mockTransport(mockHandlers(), { app: 'test' }));
  return client;
}

test('模擬の転送層でも契約どおり hello → 要求が通る（画面と同じ道）', async () => {
  const c = rig();
  const h = await c.hello();
  assert.ok(h.types.includes('features.candidates') && h.types.includes('qa.decide'));
  const info = await c.call('app.info', {});
  assert.equal(info.counts.discussions, 4);
});

test('確定すると候補が確定済みになり、同じ候補は二重に確定できない', async () => {
  const c = rig(); await c.hello();
  const before = await c.call('features.candidates', {});
  const keys = [before.items[1].key];
  const r = await c.call('features.accept', { keys, name: '再開カード' });
  assert.match(r.id, /^F2611_\d{3}$/);
  const after = await c.call('features.candidates', {});
  assert.equal(after.accepted, before.accepted + 1);
  await assert.rejects(() => c.call('features.accept', { keys, name: '別名' }), (e: unknown) => e instanceof BridgeError && e.code === 'E_BAD_REQUEST');
});

test('採用を決めると状態が決定になり、存在しない案は拒否される', async () => {
  const c = rig(); await c.hello();
  await assert.rejects(() => c.call('qa.decide', { id: 'Q2611_003', alt: 'Z' }), (e: unknown) => e instanceof BridgeError && /案/.test(e.message));
  await c.call('qa.decide', { id: 'Q2611_003', alt: 'A', by: '利用者代表' });
  const l = await c.call('qa.list', {});
  const q = l.items.find((x) => x.id === 'Q2611_003')!;
  assert.equal(q.status, '決定');
  assert.equal(q.decision?.alternative, 'Q2611_003-A');
  assert.deepEqual(q.alternatives.map((a) => a.outcome), ['採用', '不採用']);
  assert.equal(l.counts['決定'], 2);
});

test('案の無い協議: 回答・追加回答なし・保留・取り下げ・案の追加ができ、案があると追加回答なしは拒否される', async () => {
  const c = rig(); await c.hello();
  const get = async (id: string) => (await c.call('qa.list', {})).items.find((x) => x.id === id)!;
  await assert.rejects(() => c.call('qa.answer', { id: 'Q2611_006', answer: '  ' }), (e: unknown) => e instanceof BridgeError && /回答/.test(e.message));
  const r = await c.call('qa.answer', { id: 'Q2611_006', answer: '90 日', by: '利用者代表' });
  assert.equal(r.status, '回答済み（決定不要）');
  assert.equal((await get('Q2611_006')).answer, '90 日');
  await assert.rejects(() => c.call('qa.proceed', { id: 'Q2611_003' }), (e: unknown) => e instanceof BridgeError && /案/.test(e.message));   // 案がある
  await c.call('qa.defer', { id: 'Q2611_003', reason: '来月決める', until: '2026-12-01' });
  assert.equal((await get('Q2611_003')).deferredUntil, '2026-12-01');
  await assert.rejects(() => c.call('qa.withdraw', { id: 'Q2611_001', reason: 'x' }), (e: unknown) => e instanceof BridgeError);                 // 決定済みは取り下げない
  const a = await c.call('qa.alt_add', { id: 'Q2611_003', summary: '週次で見直す' });
  assert.equal(a.letter, 'C');
  assert.equal((await get('Q2611_003')).status, '案提示・決定待ち');
});

test('結論が出た協議は、止めていたアイテムの待ちを解除できる（待ちの無い協議や未決のものは解除できない）', async () => {
  const c = rig(); await c.hello();
  await c.call('qa.wait', { item: 'C2611_001-03', q: 'Q2611_006' });
  await assert.rejects(() => c.call('qa.release', { q: 'Q2611_006' }), (e: unknown) => e instanceof BridgeError);   // まだ未回答
  await c.call('qa.proceed', { id: 'Q2611_006', reason: '決めることは無い' });
  const done = await c.call('qa.release', { q: 'Q2611_006' });
  assert.deepEqual(done.released, ['C2611_001-03']);
  assert.deepEqual((await c.call('qa.list', {})).items.find((x) => x.id === 'Q2611_006')!.blockingItems, []);
});

test('関連する決定: 同じ機能の協議が出て、確かめると出なくなる。付随解決は案が無い協議だけ。新しい協議を起こせる', async () => {
  const c = rig(); await c.hello();
  const open = await c.call('ripple.get', { id: 'Q2611_003' });
  assert.equal(open.direction, 'open');
  assert.deepEqual(open.pairs.map((p) => p.source), ['Q2611_001']);
  await assert.rejects(() => c.call('qa.relate', { id: 'Q2611_003', to: 'Q2611_001', kind: '付随解決' }), (e: unknown) => e instanceof BridgeError && /案があります/.test(e.message));
  await c.call('qa.relate', { id: 'Q2611_003', to: 'Q2611_001', kind: '関係なし' });
  assert.deepEqual((await c.call('ripple.get', { id: 'Q2611_003' })).pairs, []);
  const down = await c.call('ripple.get', { id: 'Q2611_001' });
  assert.equal(down.direction, 'concluded');
  const made = await c.call('qa.add', { title: '決定から出た事項', parent: 'Q2611_001', refs: ['F2611_001'] });
  assert.match(made.id, /^Q2611_\d{3}$/);
  await assert.rejects(() => c.call('qa.add', { title: ' ' }), (e: unknown) => e instanceof BridgeError);
});

test('決定の反映: 決定済みで変更要求に結び付いた協議にだけ、反映アイテムを足せる', async () => {
  const c = rig(); await c.hello();
  await assert.rejects(() => c.call('qa.reflect', { id: 'Q2611_003' }), (e: unknown) => e instanceof BridgeError && /決定済み/.test(e.message));
  const r = await c.call('qa.reflect', { id: 'Q2611_001' });
  assert.match(r.item, /^C2611_001-\d{2}$/);
  assert.deepEqual((await c.call('qa.list', {})).items.find((x) => x.id === 'Q2611_001')!.reflectedBy, [r.item]);
  await assert.rejects(() => c.call('qa.reflect', { id: 'Q2611_001' }), (e: unknown) => e instanceof BridgeError && /すでに/.test(e.message));
});

test('点検は契約どおりの形で返る（模擬）', async () => {
  const c = rig(); await c.hello();
  const r = await c.call('sweep.run', {});
  assert.equal(r.findings.length, r.warnings + r.infos);
  assert.ok(r.findings.every((f) => f.code.startsWith('S_') && f.label.length > 0 && f.subject.length > 0));
});

test('取り下げた協議・保留の協議は再協議に戻せる（理由が要る。取り下げ・保留以外は戻せない）', async () => {
  const c = rig(); await c.hello();
  const get = async (id: string) => (await c.call('qa.list', {})).items.find((x) => x.id === id)!;
  await c.call('qa.withdraw', { id: 'Q2611_006', reason: '不要になった' });
  assert.equal((await get('Q2611_006')).withdrawnReason, '不要になった');
  await assert.rejects(() => c.call('qa.reopen', { id: 'Q2611_006', reason: ' ' }), (e: unknown) => e instanceof BridgeError && /理由/.test(e.message));
  await assert.rejects(() => c.call('qa.reopen', { id: 'Q2611_003', reason: 'x' }), (e: unknown) => e instanceof BridgeError && /戻せません/.test(e.message));   // 決定待ちは対象外
  assert.equal((await c.call('qa.reopen', { id: 'Q2611_006', reason: 'やはり決める' })).status, '未回答');   // 案が無い → 未回答
  assert.equal((await get('Q2611_006')).withdrawnReason, undefined);
  assert.equal((await c.call('qa.reopen', { id: 'Q2611_009', reason: '決める時期になった' })).status, '案提示・決定待ち');   // 保留で案がある → 決定待ち
});

test('動作確認: 照合の結果と、足りない確認を開発アイテムにする（2 回目は足さない）', async () => {
  const c = rig(); await c.hello();
  const r = await c.call('verify.check', { cr: 'C2611_001' });
  assert.deepEqual(r.plan, ['resume-after-pause', 'resume-reason']);
  assert.equal(r.proposals.length, 3);
  assert.match(r.command ?? '', /--scenario resume-after-pause,resume-reason$/);
  const a = await c.call('verify.apply', { cr: 'C2611_001' });
  assert.equal(a.added.length, 3);
  const again = await c.call('verify.check', { cr: 'C2611_001' });
  assert.equal(again.proposals.length, 0);
  const list = await c.call('cr.list', {});
  assert.equal(list.items[0].items.length, 6);
  const none = await c.call('verify.check', { cr: 'C2611_002' });
  assert.equal(none.problem, 'no_targets');
  await assert.rejects(() => c.call('verify.check', { cr: 'C2699_999' }), (e: unknown) => e instanceof BridgeError && e.code === 'E_NOT_FOUND');
});

test('振り分け（0.80A）: 候補の一覧 → まとめて決める → 附番は決め直せない → やり直すと未決で前回の印', async () => {
  const c = rig(); await c.hello();
  const l = await c.call('screen.list', { cr: 'C2611_001' });
  assert.equal(l.run, 2);
  assert.equal(l.decided, 0);
  await assert.rejects(c.call('screen.decide', { cr: 'C2611_001', run: 2, ranks: [2], decision: '対象外' }), (e: unknown) => e instanceof BridgeError && e.code === 'E_BAD_REQUEST');
  const d = await c.call('screen.decide', { cr: 'C2611_001', run: 2, ranks: [1, 2], decision: '対象' });
  assert.deepEqual(d.outcomes.map((o) => o.item), ['C2611_001-04', 'C2611_001-05']);
  await assert.rejects(c.call('screen.decide', { cr: 'C2611_001', run: 2, ranks: [1], decision: '要調査' }), (e: unknown) => e instanceof BridgeError && e.code === 'E_BAD_REQUEST');
  assert.equal((await c.call('screen.list', { cr: 'C2611_001' })).decided, 2);
  assert.equal((await c.call('cr.list', {})).items[0].items.length, 5);       // 「開発アイテム」タブにも出る
  const r = await c.call('impact.run', { cr: 'C2611_001' });
  assert.equal(r.run, 3);
  const again = await c.call('screen.list', { cr: 'C2611_001' });
  assert.equal(again.decided, 0);
  assert.equal(again.candidates[0].prev, '対象');
  assert.equal(again.candidates[0].prevItem, 'C2611_001-04');
  const none = await c.call('screen.list', { cr: 'C2611_002' });
  assert.equal(none.problem, 'no_runs');
  assert.ok(none.hint?.includes('trace impact --cr C2611_002'));
  await assert.rejects(c.call('impact.run', { cr: 'C2611_002' }), (e: unknown) => e instanceof BridgeError && e.code === 'E_BAD_REQUEST');
});

test('起点（0.81A）: 起点の無い変更要求も起点を指定して洗い出せ、起点が置き換わる。決定は未決に戻せる', async () => {
  const c = rig(); await c.hello();
  await assert.rejects(c.call('impact.run', { cr: 'C2611_002', starts: [] }), (e: unknown) => e instanceof BridgeError && e.code === 'E_BAD_REQUEST');
  await assert.rejects(c.call('impact.run', { cr: 'C2611_002', starts: [{ kind: 'キーワード', value: 'zzzq', label: 'zzzq' }] }), (e: unknown) => e instanceof BridgeError && e.code === 'E_NOT_FOUND');
  const r = await c.call('impact.run', { cr: 'C2611_002', starts: [{ kind: 'キーワード', value: 'purge', label: 'purge' }] });
  assert.equal(r.run, 1);
  const l = await c.call('screen.list', { cr: 'C2611_002' });
  assert.equal(l.starts[0].value, 'purge');
  assert.equal(l.canRun, true);
  await c.call('screen.decide', { cr: 'C2611_002', run: 1, ranks: [2], decision: '要調査' });
  await assert.rejects(c.call('screen.undo', { cr: 'C2611_002', run: 1, ranks: [1, 2] }), (e: unknown) => e instanceof BridgeError && e.code === 'E_BAD_REQUEST');   // 未決を含む
  assert.equal((await c.call('screen.undo', { cr: 'C2611_002', run: 1, ranks: [2] })).count, 1);
  assert.equal((await c.call('screen.list', { cr: 'C2611_002' })).decided, 0);
  const h = await c.call('impact.hits', { words: ['get', 'zzz'], features: ['F2611_001'] });
  assert.deepEqual(h.words.map((w) => w.tooBroad), [true, false]);
  assert.ok((await c.call('impact.suggest', { text: 'purge the task log' })).words.some((w) => w.word === 'purge'));
});
