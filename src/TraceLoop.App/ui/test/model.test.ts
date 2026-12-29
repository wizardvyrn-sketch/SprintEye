import { test } from 'node:test';
import assert from 'node:assert/strict';
import { addStart, canDecide, canTriage, canUndo, sameStarts, startWarnings, swapStart, triageCounts, triagePickable, triageShown, elapsedLabel, errorLine, filterCandidates, filterQa, groupFindings, inTab, itemProgress, latestToast, selectionSummary, sortQa, suggestName, tabCounts, toastAttrs } from '../src/model.ts';
import { mockState } from '../src/mock.ts';
import { makeT } from '../src/i18n.ts';
const t = makeT('ja');

const s = mockState();

test('候補の絞り込み: 確定済みは既定で隠し、大きさと文字で絞る', () => {
  assert.equal(filterCandidates(s.candidates, { min: 0, showAccepted: false, text: '' }).length, 4);
  assert.equal(filterCandidates(s.candidates, { min: 0, showAccepted: true, text: '' }).length, 5);
  assert.deepEqual(filterCandidates(s.candidates, { min: 10, showAccepted: false, text: '' }).map((c) => c.name), ['MainWindow: Begin_Click', 'ReturnPanel']);
  assert.equal(filterCandidates(s.candidates, { min: 0, showAccepted: true, text: 'RETURNPANEL' }).length, 1);   // 大文字小文字を区別しない
});

test('選択の集計と名前の初期案', () => {
  const sel = new Set([s.candidates[0].key, s.candidates[1].key]);
  assert.deepEqual(selectionSummary(s.candidates, sel), { count: 2, functions: 38, entries: 2 });
  assert.equal(suggestName(s.candidates, new Set([s.candidates[1].key]), t), 'ReturnPanel');
  assert.equal(suggestName(s.candidates, sel, t), 'MainWindow: Begin_Click ほか 1 件');
  assert.equal(suggestName(s.candidates, new Set(), t), '');
});

test('未決の分類: 未回答と決定待ちを分け、タブの件数が合う', () => {
  const c = tabCounts(s.qa);
  assert.equal(c.open, 2); assert.equal(c.unanswered, 1); assert.equal(c.proposed, 1); assert.equal(c.decided, 1); assert.equal(c.deferred, 1); assert.equal(c.all, 4);
  assert.equal(inTab(s.qa[1], 'open'), true);
  assert.equal(inTab(s.qa[0], 'open'), false);
});

test('並びは経過日数の長い順（不明は最後）。絞り込みは ID・見出し・質問', () => {
  const ids = sortQa(s.qa).map((q) => q.id);
  assert.equal(ids[0], 'Q2611_003');        // 19 日
  assert.equal(ids[ids.length - 1], 'Q2611_009');   // 日付なし
  assert.deepEqual(filterQa(s.qa, 'all', '保存期間').map((q) => q.id), ['Q2611_006']);
  assert.deepEqual(filterQa(s.qa, 'open', '').map((q) => q.id), ['Q2611_003', 'Q2611_006']);
});

test('経過日数の表示と採用の可否', () => {
  assert.equal(elapsedLabel(s.qa[1], t), '長期（19 日）');
  assert.equal(elapsedLabel(s.qa[2], t), '6 日');
  assert.equal(elapsedLabel(s.qa[3], t), '日付なし');
  assert.deepEqual(canDecide(s.qa[1]), { ok: true, redo: false });
  assert.deepEqual(canDecide(s.qa[0]), { ok: true, redo: true });         // 決定済みは決め直し
  assert.deepEqual(canDecide(s.qa[2]), { ok: false, redo: false });       // 案が無い
});

test('エラーは人が読む 1 行', () => {
  assert.equal(errorLine({ code: 'E_BAD_REQUEST', message: '名前を付けてください' }, t), '名前を付けてください');
  assert.match(errorLine({ code: 'E_LEDGER_BUSY', message: 'x' }, t), /少し待って/);
  assert.equal(errorLine(null, t), '不明なエラー');
});

test('この件の扱い: 案が無ければ「追加回答なしで進める」も選べ、決定済み・取り下げ済みには出さない', async () => {
  const { handlings, concludes, noteText, QA_TABS } = await import('../src/model.ts');
  const q = (status: string, alts: number) => ({ ...s.qa[2], status, alternatives: s.qa[1].alternatives.slice(0, alts) });
  assert.deepEqual(handlings(q('未回答', 0)), ['answer', 'proceed', 'defer', 'withdraw', 'alt']);
  assert.deepEqual(handlings(q('案提示・決定待ち', 2)), ['answer', 'defer', 'withdraw', 'alt']);   // 案があれば追加回答なしは無い
  assert.deepEqual(handlings(q('回答済み（決定不要）', 0)), ['answer', 'defer', 'withdraw', 'alt']);
  assert.deepEqual(handlings(q('決定', 2)), []);
  assert.deepEqual(handlings(q('取り下げ', 0)), ['reopen']);                                       // 取り下げた協議は再協議に戻すだけ
  assert.deepEqual(handlings(q('保留', 1)), ['reopen', 'answer', 'defer', 'withdraw', 'alt']);       // 保留も再協議に戻せる
  assert.equal(concludes(q('未回答', 0), 'answer'), true);
  assert.equal(concludes(q('案提示・決定待ち', 2), 'answer'), false);   // 案のある協議の回答は結論ではない
  assert.equal(concludes(q('未回答', 0), 'defer'), false);
  assert.equal(noteText('追加回答なしで進める', t), '追加回答なしで進める');
  assert.equal(noteText('追加回答なしで進める: 着手できる', t), '追加回答なしで進める: 着手できる');
  assert.equal(noteText('保留: 来月', t), '保留: 来月');
  assert.ok(QA_TABS.some((x) => x.id === 'withdrawn') && QA_TABS.some((x) => x.id === 'answered'));
});

test('通知の id は種類ごとに最新の 1 件だけ（0 件・1 件・複数・種類が混ざる）', () => {
  assert.equal(latestToast([], 'ok'), undefined);
  assert.equal(latestToast([{ id: 1, tone: 'ok' }], 'ok'), 1);
  assert.equal(latestToast([{ id: 1, tone: 'ok' }], 'error'), undefined);
  const ts = [{ id: 1, tone: 'ok' }, { id: 2, tone: 'error' }, { id: 3, tone: 'ok' }, { id: 4, tone: 'error' }, { id: 5, tone: 'ok' }];
  assert.equal(latestToast(ts, 'ok'), 5);
  assert.equal(latestToast(ts, 'error'), 4);
  // 最新でない通知は、id だけでなく role と aria-label も持たない（WebView2 は id だけの変更を外へ伝えない。0.91C）
  const at = (id: number, tone: string) => toastAttrs(ts, { id, tone, text: '文' });
  assert.deepEqual([1, 3].map((id) => at(id, 'ok')), [{}, {}]);
  assert.deepEqual(at(2, 'error'), {});
  assert.deepEqual(at(5, 'ok'), { id: 'toast-ok', role: 'note', 'aria-label': '文' });
  assert.deepEqual(at(4, 'error'), { id: 'toast-error', role: 'note', 'aria-label': '文' });
});

test('変更要求: アイテムの済み（確認済み・対象外）と、照合の指摘の並び', () => {
  const it = (status: string) => ({ id: 'x', summary: 's', status, kind: '変更箇所' });
  assert.deepEqual(itemProgress([it('確認済み'), it('対象外'), it('テスト済み'), it('未着手')]), { done: 2, total: 4, cleaned: 0 });
  assert.equal(itemProgress([{ ...it('確認済み'), method: '整理' }, it('確認済み')]).cleaned, 1);
  const g = groupFindings([
    { kind: '実行の記録なし', scenario: 'b', detail: 'd' }, { kind: '新しい種類', detail: 'd' }, { kind: 'シナリオなし', point: 'p', detail: 'd' },
    { kind: '実行の記録なし', scenario: 'a', detail: 'd' },
  ]);
  assert.deepEqual(g.map((x) => [x.kind, x.tone, x.items.length]), [['シナリオなし', 'warn', 1], ['実行の記録なし', 'info', 2], ['新しい種類', 'info', 1]]);
});

test('振り分けの件数・選べる候補・決定の入力・表示する候補（0.80A）', () => {
  const cands = s.screen.C2611_001.candidates.map((x) => ({ ...x }));
  assert.deepEqual(triageCounts(cands), { budget: 3, decided: 0, open: 3, outside: 2 });
  cands[0].decision = '対象'; cands[0].item = 'C2611_001-04'; cands[3].decision = '要調査';
  assert.deepEqual(triageCounts(cands), { budget: 3, decided: 1, open: 2, outside: 2 });   // 予算の外の決定は数えない
  assert.equal(triagePickable(cands[0]), false);
  assert.equal(triagePickable(cands[3]), true);
  assert.equal(canTriage(0, '要調査', ''), false);
  assert.equal(canTriage(2, '対象外', ' '), false);
  assert.equal(canTriage(2, '対象外', '表示だけ'), true);
  assert.equal(canTriage(1, '対象', ''), true);
  assert.equal(triageShown(cands, false).length, 3);
  assert.equal(triageShown(cands, true).length, 5);
});

test('起点の比較・足し方・注意・未決に戻せるか（0.81A）', () => {
  const kw = (v: string) => ({ kind: 'キーワード', value: v, label: v });
  const fe = { kind: '機能', value: 'F2611_001', label: '再開カード（F2611_001）' };
  assert.equal(sameStarts([kw('Memo'), fe], [kw('memo'), fe]), true);       // 語は大文字小文字を区別しない
  assert.equal(sameStarts([kw('memo')], [kw('memo'), fe]), false);
  assert.equal(sameStarts([fe, kw('memo')], [kw('memo'), fe]), false);      // 順も見る（本体の記録の順）
  assert.equal(addStart([kw('memo')], kw(' m ')), null);                      // 2 文字未満
  assert.equal(addStart([kw('memo')], kw('MEMO')), null);                     // 重なり
  assert.deepEqual(addStart([kw('memo')], kw(' search '))?.map((s) => s.value), ['memo', 'search']);
  const hits = { words: [{ word: 'memo', total: 3, name: 3, body: 0, samples: [], tooBroad: false, narrower: [] }, { word: 'get', total: 31, name: 31, body: 0, samples: [], tooBroad: true, narrower: [] }, { word: 'zzz', total: 0, name: 0, body: 0, samples: [], tooBroad: false, narrower: [] }],
    features: [{ id: 'F2611_001', name: 'x', functions: 0 }], tooBroadAt: 25, warnAt: 13, recommendedMax: 8 };
  assert.deepEqual(startWarnings([kw('memo')], hits), { noMatch: ['zzz'], tooBroad: ['get'], emptyFeatures: ['F2611_001'], tooMany: false });
  assert.equal(startWarnings(Array.from({ length: 13 }, (_, i) => kw('w' + i)), undefined).tooMany, true);
  // 0.91A: 広すぎる語の入れ替え（場所はそのまま・機能は触らない・もうある語は増やさない）
  assert.deepEqual(swapStart([kw('Get'), fe, kw('memo')], 'get', 'CardStore').map((s) => s.value), ['CardStore', 'F2611_001', 'memo']);
  assert.deepEqual(swapStart([kw('get'), kw('cardstore')], 'get', 'CardStore').map((s) => s.value), ['cardstore']);
  const cands = s.screen.C2611_001.candidates.map((x) => ({ ...x }));
  cands[0].decision = '対象'; cands[0].item = 'C2611_001-04'; cands[1].decision = '要調査'; cands[2].decision = '対象外';
  assert.equal(canUndo(cands, [2, 3]), true);
  assert.equal(canUndo(cands, [1, 2]), false);     // 附番済みを含む
  assert.equal(canUndo(cands, [2, 4]), false);     // 未決を含む
  assert.equal(canUndo(cands, [99]), false);       // 無い順位
  assert.equal(canUndo(cands, []), false);
});
