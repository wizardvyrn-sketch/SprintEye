// 画面の部品テスト（0.91A）: 本物の App と模擬の転送層を jsdom の上でつなぎ、操作のあとの表示を確かめる。
// 狙いは、計算（model.ts）のテストでは見えない「書き込みのあとの後始末」: 一覧・件数の読み直し、選択と入力欄の片づけ、押せる条件。
// 同じことは StateScope のシナリオ（statescope/）も本物の Bridge で見る。こちらは 2 秒で流せる網。
import { test } from 'node:test';
import assert from 'node:assert/strict';
import { open } from './dom.ts';

const has = (id: string) => document.getElementById(id) !== null;
const sentOf = (u: Awaited<ReturnType<typeof open>>, type: string) => u.sent().filter((m) => m.type === type).map((m) => m.payload as Record<string, unknown>);

test('機能の確定: 名前が空なら押せない。確定すると上の帯の機能の件数が増え、選択と名前が空に戻る', async () => {
  const u = await open('features');
  assert.match(await u.until(() => u.text('project-counts'), (x) => x !== ''), /^機能 \d+・/);
  const count = () => Number(/機能 (\d+)/.exec(u.text('project-counts'))![1]);
  const before = count();
  assert.equal(u.el('act-accept').disabled, true);                       // まだ選んでいない
  await u.click('cand-T:N.TaskStore');
  assert.notEqual(u.el('fld-feature-name').value, '');                    // 名前の初期案が入る
  assert.equal(u.el('act-accept').disabled, false);
  await u.set('fld-feature-name', '  ');
  assert.equal(u.el('act-accept').disabled, true);                       // 名前が空
  assert.equal(sentOf(u, 'features.accept').length, 0);
  await u.set('fld-feature-name', 'タスクの保存');
  await u.click('act-accept');
  assert.equal(await u.until(count, (n) => n !== before), before + 1);    // 帯は書き込みのたびに読み直す（0.65B）
  assert.equal(u.el('fld-feature-name').value, '');
  assert.equal(u.el('act-accept').disabled, true);
  assert.deepEqual(sentOf(u, 'features.accept').map((p) => p.name), ['タスクの保存']);
  await u.close();
});

test('アイテムの状態: 適用すると表示が変わり、選択と理由が空に戻る', async () => {
  const u = await open('changes');
  await u.click('chk-C2611_001-03');
  assert.match(u.text('items-picked'), /1 件/);
  await u.set('fld-item-to', '対象外');
  assert.equal(u.el('act-item-apply').disabled, true);                   // 対象外は理由が必須
  await u.set('fld-item-reason', '別の版で');
  await u.click('act-item-apply');
  assert.equal(await u.until(() => u.text('st-C2611_001-03'), (x) => x === '対象外'), '対象外');
  assert.match(u.text('items-picked'), /0 件/);
  assert.equal(u.el('chk-C2611_001-03').checked, false);
  assert.equal(u.el('fld-item-reason').value, '');
  await u.close();
});

test('振り分け: 決めると一覧が変わり、理由は次の振り分けに残らない。未決に戻すと選択も外れる', async () => {
  const u = await open('changes');
  await u.click('tab-cr-triage');
  await u.until(() => has('chk-tri-2'), (x) => x);
  assert.match(u.text('tri-counts'), /決定済み 0 件/);
  await u.click('chk-tri-2');
  await u.click('act-tri-excluded');
  assert.equal(u.el('act-tri-apply').disabled, true);                    // 対象外は理由が必須
  await u.set('fld-tri-reason', '表示だけ');
  await u.click('act-tri-apply');
  assert.equal(await u.until(() => u.text('tri-st-2'), (x) => x === '対象外'), '対象外');
  assert.match(u.text('tri-counts'), /決定済み 1 件/);
  assert.equal(u.el('fld-tri-reason').value, '');
  assert.equal(u.el('chk-tri-2').checked, false);
  await u.click('chk-tri-2');
  await u.click('act-tri-undo');
  assert.equal(await u.until(() => u.text('tri-st-2'), (x) => x === '未決'), '未決');
  assert.match(u.text('tri-picked'), /^0 件/);
  assert.equal(u.el('chk-tri-2').checked, false);
  await u.close();
});

test('変更要求を閉じる・開き直す: 詳細と一覧がその場で変わり、入力欄が空に戻る', async () => {
  const u = await open('changes');
  await u.click('tab-cr-close');
  await u.set('fld-cr-force-reason', '次の版で');
  await u.click('act-cr-force');
  assert.match(await u.until(() => u.text('cr-closed-state'), (x) => x !== ''), /強制して閉じました/);
  assert.match(document.querySelector('[data-list="changes"] [data-id="C2611_001"]')!.textContent!, /完了/);
  await u.set('fld-cr-reopen-reason', '残りがある');
  await u.click('act-cr-reopen');
  assert.equal(await u.until(() => has('cr-close'), (x) => x), true);
  assert.equal(u.el('fld-cr-force-reason').value, '');
  await u.close();
});

test('起点: 広すぎる語には代わりの語を出し、押すと入れ替わる（自動では入れ替えない。0.91A）', async () => {
  const u = await open('changes');
  await u.click('tab-cr-triage');
  await u.until(() => has('fld-start-word'), (x) => x);
  await u.set('fld-start-word', 'get');
  await u.click('act-start-add-word');
  assert.match(await u.until(() => u.text('start-warn'), (x) => x.includes('広すぎる')), /get/);
  assert.equal(await u.until(() => has('act-start-narrow-CardStore'), (x) => x), true);
  await u.click('act-start-narrow-CardStore');
  assert.equal(await u.until(() => has('act-start-narrow-CardStore'), (x) => !x), false);
  await u.click('act-impact-run');
  const words = (await u.until(() => sentOf(u, 'impact.run'), (x) => x.length > 0))[0].starts as { value: string }[];
  assert.equal(words.some((s) => s.value === 'get'), false);
  assert.equal(words.some((s) => s.value === 'CardStore'), true);
  await u.close();
});

test('通知: 続けて 2 つ出ると、id・role・aria-label は新しいほうだけが持つ（古いほうは文だけ残る。0.91C）', async () => {
  const u = await open('changes');
  for (const to of ['実装済み', 'テスト済み']) {
    await u.click('chk-C2611_001-03');
    await u.set('fld-item-to', to);
    await u.click('act-item-apply');
    assert.equal(await u.until(() => u.text('st-C2611_001-03'), (x) => x === to), to);
  }
  const all = [...document.querySelectorAll('.toast')];
  assert.equal(all.length, 2);
  assert.deepEqual(all.map((x) => [x.id, x.getAttribute('role'), x.getAttribute('aria-label')]),
    [['', null, null], ['toast-ok', 'note', all[1].textContent]]);
  assert.notEqual(all[0].textContent, '');
  await u.close();
});

test('どの画面も開く（読み込み中のまま・描画のエラーにならない）', async () => {
  for (const s of ['workflow', 'map', 'overview', 'features', 'changes', 'discussions']) {
    const u = await open(s);
    assert.equal(document.querySelector('main')!.getAttribute('data-screen'), s);
    assert.equal(has(s), true, s);
    await u.close();
  }
});
