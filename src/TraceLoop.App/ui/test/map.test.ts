import { test } from 'node:test';
import assert from 'node:assert/strict';
import { boundsOf, bubbleR, dataAxisLayout, fitViewBox, forceLayout } from '../src/layout.ts';
import { SAT_MAX, scopeHeading, SCOPE_REASON, unlinkedItems,attentionList, crFocus, crProgress, groupItems, lit, orbitItems, metrics, neighbors, openFocus } from '../src/mapmodel.ts';
import type { MapResult } from '../src/contract.generated.ts';
import { mockMap } from '../src/mock.ts';

const m = mockMap();

test('自由配置は決定的で、全ノードに位置があり、重なりが小さい', () => {
  const a = forceLayout(m.features, m.data, m.edges);
  const b = forceLayout([...m.features].reverse(), [...m.data].reverse(), [...m.edges].reverse());
  assert.deepEqual(a, b);                                                       // 入力の順に依らない
  assert.equal(Object.keys(a).length, m.features.length + m.data.length);
  for (let i = 0; i < m.features.length; i++) for (let j = i + 1; j < m.features.length; j++) {
    const p = a[m.features[i].id], q = a[m.features[j].id];
    const d = Math.hypot(p.x - q.x, p.y - q.y);
    assert.ok(d > (bubbleR(m.features[i]) + bubbleR(m.features[j])) * 0.8, `泡が重なっている: ${m.features[i].id} ${m.features[j].id} ${d}`);
  }
  assert.ok(Object.values(a).every((p) => Number.isFinite(p.x) && Number.isFinite(p.y)));
});

test('つながる機能とデータは、つながらないものより近くに置かれる', () => {
  const p = forceLayout(m.features, m.data, m.edges);
  const dist = (x: string, y: string) => Math.hypot(p[x].x - p[y].x, p[x].y - p[y].y);
  assert.ok(dist('F2611_003', 'F:N.MemoStore.Items') < dist('F2611_003', 'F:N.ReturnPanel.Reason'));
});

test('データ軸は主に触るデータごとの列で、機能が多い列が先、データなしは最後', () => {
  const { pos, lanes } = dataAxisLayout(m.features, m.data);
  assert.deepEqual(lanes.map((l) => l.key).slice(0, 1), ['F:N.WorkState.Current']);   // 2 機能が主に触る
  assert.equal(Object.keys(pos).length, m.features.length + m.data.length);
  assert.ok(Math.abs(pos['F2611_002'].x - pos['F2611_005'].x) < 300);   // 同じデータを主に触る機能は同じ列にまとまる
  // 列のデータの六角は、その列の機能より下（土台）
  assert.ok(pos['F:N.WorkState.Current'].y > pos['F2611_002'].y);
});

test('表示領域への収め方は縦横比を保ち、内容より広い', () => {
  const b = boundsOf({ a: { x: 0, y: 0 }, b: { x: 400, y: 100 } }, 10);
  const vb = fitViewBox(b, 800, 400);
  assert.ok(Math.abs(vb.w / vb.h - 2) < 1e-9);
  assert.ok(vb.x <= b.x0 && vb.x + vb.w >= b.x1 && vb.y <= b.y0 && vb.y + vb.h >= b.y1);
});

test('選択の近傍: 機能は自分のデータ・アイテム・協議、アイテムは機能と止める協議', () => {
  const f = neighbors(m, { kind: 'f', id: 'F2611_001' })!;
  assert.ok(f.has('F:N.ReturnPanel.Reason') && f.has('C2611_001-02') && f.has('Q2611_002') && f.has('Q2611_003'));
  assert.ok(!f.has('F2611_003'));
  const i = neighbors(m, { kind: 'i', id: 'C2611_001-02' })!;
  assert.ok(i.has('F2611_001') && i.has('Q2611_002'));
  const d = neighbors(m, { kind: 'd', id: 'F:N.WorkState.Current' })!;
  assert.deepEqual([...d].filter((x) => x.startsWith('F2')).sort(), ['F2611_001', 'F2611_002', 'F2611_005']);
  assert.equal(neighbors(m, null), null);
});

test('変更要求での絞り込みと「未完了だけ」', () => {
  const c = crFocus(m, 'C2611_002')!;
  assert.ok(c.has('F2611_002') && c.has('C2611_002-01') && !c.has('F2611_001'));
  const o = openFocus(m);
  assert.ok(o.has('F2611_001') && o.has('F2611_005') && !o.has('F2611_003') && !o.has('F2611_004'));
  assert.equal(lit('F2611_001', c, o), false);       // 複数の絞り込みは、すべてを満たすものだけ明るい
  assert.equal(lit('F2611_002', c, o), true);
  assert.equal(lit('x', null, null), true);
});

test('指標と要注意（重い順）', () => {
  const k = metrics(m);
  assert.deepEqual([k.features, k.need, k.check, k.ok], [5, 1, 2, 2]);
  assert.equal(k.openItems, 4); assert.equal(k.items, 4); assert.equal(k.openTalks, 2);
  assert.deepEqual(attentionList(m).map((f) => f.id), ['F2611_001', 'F2611_002', 'F2611_005']);   // 要対応 → 要確認（未了の多い順）
  assert.equal(crProgress(1, 3), 33); assert.equal(crProgress(0, 0), 0);
});

test('衛星は未完了を先に、対象外は出さず、10 を超えたら残りを数える（未完了が 1 件でもあれば必ず見える）', () => {
  const mk = (n: number, status: string) => Array.from({ length: n }, (_, i) => ({ id: `${status}${i}`, status }));
  // 古い完了・対象外が多く、新しい未完了が少ない機能（ID の若い順だと未完了が 10 個の外に出る）
  const items = [...mk(40, '確認済み'), ...mk(20, '対象外'), ...mk(5, '未着手')];
  const o = orbitItems(items);
  assert.equal(o.shown.length, SAT_MAX);
  assert.deepEqual(o.shown.slice(0, 5).map((i) => i.status), Array(5).fill('未着手'));
  assert.ok(o.shown.every((i) => i.status !== '対象外'));
  assert.equal(o.more, 45 - SAT_MAX);                                    // 対象外は数えない
  // 少ない機能は全部出て「ほか」は 0。未完了が 11 件あれば未完了だけで埋まる
  assert.deepEqual(orbitItems(mk(3, '実装済み')).more, 0);
  const many = orbitItems(mk(12, '協議待ち'));
  assert.equal(many.shown.length, SAT_MAX); assert.equal(many.more, 2);
  const g = groupItems(items);
  assert.deepEqual([g.open.length, g.done.length, g.excluded.length], [5, 40, 20]);
});

test('機能に紐づかないアイテム: 件数と未完了の先出し（G）', () => {
  const mk = (id: string, status: string, feature?: string) => ({ id, cr: 'C1', summary: id, status, kind: '変更箇所', feature });
  const m = { items: [mk('a', '確認済み'), mk('b', '未着手'), mk('c', '実装済み', 'F1'), mk('d', '対象外')] } as unknown as MapResult;
  const u = unlinkedItems(m);
  assert.deepEqual([u.total, u.open, u.more], [3, 1, 0]);
  assert.equal(u.shown[0].id, 'b');                                  // 未完了が先
  assert.ok(u.shown.every((i) => i.status !== '対象外'));               // 対象外は一覧に出さない（件数には数える）
  assert.equal(unlinkedItems({ items: [] } as unknown as MapResult).total, 0);
  assert.equal(unlinkedItems(m, 1).more, 1);                         // 未完了 1 + 完了 1 のうち 1 件だけ表示 → 残り 1
});

test('範囲の食い違いの見出し: 関数が当たっている機能では「当たる関数が無い」と言わない', () => {
  const note = [{ label: 'src/Gone/', reason: 'missing' }];
  assert.equal(scopeHeading({ functions: 3, scopeNotes: [] }), null);
  assert.equal(scopeHeading({ functions: 0, scopeNotes: note }), '範囲の指定に当たる C# の関数がありません');
  assert.equal(scopeHeading({ functions: 3, scopeNotes: note }), '関数に当たらない指定があります');
  assert.equal(scopeHeading({ functions: 0, scopeNotAnalysed: true, scopeNotes: note }), 'C# 以外のファイルだけの範囲です（解析の対象外）');
  // C# 側が出す理由はすべて語がある
  for (const r of ['notAnalysed', 'missing', 'noHit', 'excluded', 'entryMissing', 'entryNoHit', 'noScope']) assert.ok(SCOPE_REASON[r], r);
});
