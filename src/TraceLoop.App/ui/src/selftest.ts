// 窓の自己検査（`TraceLoop.App selftest`）: 本物の窓の中で画面を動かし、結果を C# に報告する。画面の DOM を直接操作する
//（OS のキー入力は使わない）。台帳は使い捨ての見本の複製で、確定・決定の書き込みも本物の経路で通す。
import type { BridgeClient } from './client.ts';

interface Step { name: string; ok: boolean; detail?: string }

export const sleep = (ms: number) => new Promise((r) => setTimeout(r, ms));
export async function until<T>(f: () => T | null | undefined | false, what: string, ms = 8000): Promise<T> {
  const t0 = Date.now();
  for (;;) {
    const v = f();
    if (v) return v as T;
    if (Date.now() - t0 > ms) throw new Error('待ちきれませんでした: ' + what);
    await sleep(40);
  }
}
export const $ = <E extends Element = HTMLElement>(sel: string) => document.querySelector<E>(sel);
export const $$ = <E extends Element = HTMLElement>(sel: string) => [...document.querySelectorAll<E>(sel)];
/** 文書の中で 2 回以上使われている HTML の id（UI Automation の AutomationId になるので重ねない） */
export function duplicateIds(): string[] {
  const n = new Map<string, number>();
  for (const e of document.querySelectorAll('[id]')) n.set(e.id, (n.get(e.id) ?? 0) + 1);
  return [...n].filter(([, c]) => c > 1).map(([id]) => id);
}
export function setInput(el: HTMLInputElement | HTMLTextAreaElement, value: string) {
  const proto = el instanceof HTMLTextAreaElement ? HTMLTextAreaElement.prototype : HTMLInputElement.prototype;
  const set = Object.getOwnPropertyDescriptor(proto, 'value')!.set!;
  set.call(el, value);
  el.dispatchEvent(new Event('input', { bubbles: true }));
}

export async function runSelfTest(client: BridgeClient): Promise<void> {
  const steps: Step[] = [];
  // 取り込んだ協議の ID は実行した月で変わる（Q2611_… / Q2612_…）。決め打ちせず、決定した手順から引き継ぐ（0.66A で直した日付依存）
  let decidedId = '';
  const step = async (name: string, f: () => Promise<string | void>) => {
    try { steps.push({ name, ok: true, detail: (await f()) ?? undefined }); }
    catch (e) { steps.push({ name, ok: false, detail: e instanceof Error ? e.message : String(e) }); throw e; }
  };
  try {
    await step('システムマップが出る（泡・データ・衛星）', async () => {
      await until(() => $('[data-testid=map]'), 'システムマップ');
      const bubbles = await until(() => { const b = $$('svg .bubble[data-node]'); return b.length ? b : null; }, '泡');
      const sats = $$('svg [data-sat]').length;
      (bubbles[0].querySelector('[role=button]') as HTMLElement).dispatchEvent(new MouseEvent('click', { bubbles: true }));
      const panel = await until(() => $('[data-testid=panel-feature]'), '機能の詳細パネル');
      // 0.73A: アイテムの一覧は未完了を先に。未完了の一覧（#items-open）か「未完了はありません」のどちらかが出て、完了・対象外は畳んである
      const openList = panel.querySelector('#items-open');
      if (panel.querySelector('li .pill') && !openList && !/未完了はありません|No open items/.test(panel.textContent ?? '')) throw new Error('未完了の一覧が出ていません');
      if (panel.querySelectorAll('details[open]').length) throw new Error('完了・対象外の一覧が開いたままです');
      return `泡 ${bubbles.length}・衛星 ${sats}・未完了の一覧 ${openList ? openList.querySelectorAll('li').length : 0}`;
    });
    await step('地図から未決一覧へ移り、戻るボタンで地図に戻る（選択は残る）', async () => {
      const proj = await until(() => $('[data-testid=project] .pname'), 'プロジェクト名');
      if (!proj.textContent || proj.textContent === '…') throw new Error('プロジェクト名が出ていません');
      const talk = await until(() => $('svg [data-sat^=Q]'), '協議の衛星');
      talk.dispatchEvent(new MouseEvent('click', { bubbles: true }));
      (await until(() => $<HTMLButtonElement>('[data-action=open-talk]'), '未決一覧で開くボタン')).click();
      await until(() => $('[data-testid=discussions]'), '未決一覧');
      const back = await until(() => $<HTMLButtonElement>('[data-action=back]'), '戻るボタン');
      if (!back.textContent?.includes('システムマップ')) throw new Error('戻るボタンの文言: ' + back.textContent);
      back.click();
      await until(() => $('[data-testid=map]'), '地図に戻る');
      await until(() => $('[data-testid=panel-talk]'), '戻っても協議の選択が残っている');
      return `プロジェクト名 ${proj.textContent}`;
    });
    await step('概要が出る', async () => {
      $('[data-nav=overview]')!.click();
      await until(() => $('[data-testid=overview]'), '概要');
      const cards = $$('.card .num').map((n) => Number(n.textContent));
      if (cards.length !== 4 || cards[3] < 1) throw new Error('件数が読めません: ' + cards.join(','));
      // 点検（見本の台帳の協議 53 件に、親子・結び付きの指摘が出る）。指摘の「未決一覧で開く」で、その協議の詳細へ移る
      const sum = await until(() => $('[data-testid=sweep-summary]'), '点検の要約');
      if (!/指摘 \d+ 件/.test(sum.textContent ?? '')) throw new Error('点検の指摘が出ていません: ' + sum.textContent);
      const group = await until(() => $('.sweepgroup[data-kind=S_PARENT_DONE]'), '親子の指摘の種類');
      group.setAttribute('open', '');
      const open = await until(() => group.querySelector<HTMLButtonElement>('[data-action=sweep-open]'), '未決一覧で開くボタン');
      const who = open.closest('li')!.getAttribute('data-subject')!;
      open.click();
      await until(() => $(`[data-testid=qa-detail][data-id="${who}"]`), '点検の指摘から協議の詳細へ移る');
      $('[data-nav=overview]')!.click();
      await until(() => $('[data-testid=sweep-summary]'), '概要に戻る');
      return `件数 ${cards.join('/')}・${sum.textContent!.trim().slice(0, 24)}`;
    });
    await step('機能候補が出る', async () => {
      $('[data-nav=features]')!.click();
      await until(() => $('[data-testid=features]'), '機能候補の画面');
      const rows = await until(() => { const r = $$('[aria-label=機能候補] .row[data-key]'); return r.length ? r : null; }, '候補の行');
      return `候補の行 ${rows.length}`;
    });
    await step('候補を選んで機能として確定する（本物の書き込み）', async () => {
      const boxes = $$<HTMLInputElement>('[aria-label=機能候補] .row[data-key] input[type=checkbox]:not(:disabled)');
      if (boxes.length < 1) throw new Error('選べる候補がありません');
      boxes[0].click();
      const name = await until(() => $<HTMLInputElement>('[aria-label=機能の名前]'), '名前の入力');
      await until(() => name.value !== '', '名前の初期案');
      setInput(name, '自己検査で確定した機能');
      await until(() => { const b = $<HTMLButtonElement>('[data-action=accept]'); return b && !b.disabled ? b : null; }, '確定ボタン').then((b) => b.click());
      await until(() => $$('[aria-label=確定済みの機能] tbody tr').some((tr) => tr.textContent?.includes('自己検査で確定した機能')), '確定済みの機能の表');
      const info = await client.call('app.info', {});
      if (info.counts.features < 3) throw new Error('台帳の機能が増えていません: ' + info.counts.features);
      return `機能 ${info.counts.features}`;
    });
    await step('未決一覧が出る', async () => {
      $('[data-nav=discussions]')!.click();
      await until(() => $('[data-testid=discussions]'), '未決一覧の画面');
      const rows = await until(() => { const r = $$('[aria-label=協議事項] .row[data-id]'); return r.length ? r : null; }, '協議事項の行');
      return `行 ${rows.length}`;
    });
    await step('案を選んで採用を決める（本物の書き込み）', async () => {
      const row = await until(() => $$('[aria-label=協議事項] .row[data-id]').find((r) => r.textContent?.includes('案提示・決定待ち')), '決定待ちの行');
      const id = row.getAttribute('data-id')!;
      row.querySelector<HTMLButtonElement>('.rowmain')!.click();
      await until(() => $(`[data-testid=qa-detail][data-id="${id}"]`), '詳細');
      (await until(() => $<HTMLButtonElement>('[data-pick=A]'), '案 A の選択')).click();
      (await until(() => $<HTMLButtonElement>('[data-action=decide]'), '決定ボタン')).click();
      // 書き込みのあとの再読込で、この協議が「決定待ち」の一覧から消える
      await until(() => !$$('[aria-label=協議事項] .row[data-id]').some((r) => r.getAttribute('data-id') === id), '決定待ちの一覧から消える');
      const q = (await client.call('qa.list', {})).items.find((x) => x.id === id);
      if (q?.status !== '決定' || q.decision?.alternative !== `${id}-A`) throw new Error('決定が台帳に書かれていません');
      decidedId = id;
      return `${id} → 決定`;
    });
    await step('関連する決定: 後から決まった同じ機能の協議が出て、確かめて記録でき、付随して解決できる。決定から新しい協議を起こせる（本物の書き込み）', async () => {
      $('[data-nav=discussions]')!.click();
      await until(() => $('[data-testid=discussions]'), '未決一覧');
      (await until(() => $<HTMLButtonElement>('[data-tab=open]'), '未決のタブ')).click();
      const row = await until(() => $$('[aria-label=協議事項] .row[data-id="Q2611_002"]')[0], '行 Q2611_002');
      row.querySelector<HTMLButtonElement>('.rowmain')!.click();
      await until(() => $('[data-testid=ripple][data-direction=open]'), '関連する決定の欄');
      const pairs = () => $$('[data-list=ripple] li[data-pair]');
      const before = await until(() => { const p = pairs(); return p.length >= 2 ? p.length : null; }, '関連する決定が 2 件以上');
      pairs()[0].querySelector<HTMLButtonElement>('[data-action=ripple-none]')!.click();
      await until(() => pairs().length === before - 1, '確かめた組は出なくなる');
      const q1 = (await client.call('qa.list', {})).items.find((x) => x.id === 'Q2611_002')!;
      if (q1.related.length !== 1 || q1.related[0].kind !== '関係なし') throw new Error('関連が台帳に書かれていません');
      pairs()[0].querySelector<HTMLButtonElement>('[data-action=ripple-resolve]')!.click();
      await until(() => !$$('[aria-label=協議事項] .row[data-id]').some((r) => r.getAttribute('data-id') === 'Q2611_002'), '付随解決した協議は未決の一覧から消える');
      const q2 = (await client.call('qa.list', {})).items.find((x) => x.id === 'Q2611_002')!;
      if (q2.status !== '回答済み（決定不要）' || q2.related.length !== 2) throw new Error('付随解決が台帳に書かれていません: ' + q2.status);
      // 決定の側: 新しい協議を起こす（派生として結び付く）
      (await until(() => $<HTMLButtonElement>('[data-tab=decided]'), '決定のタブ')).click();
      const dec = await until(() => $$('[aria-label=協議事項] .row[data-id="Q2611_001"]')[0], '行 Q2611_001');
      dec.querySelector<HTMLButtonElement>('.rowmain')!.click();
      await until(() => $('[data-testid=ripple][data-direction=concluded]'), 'この決定の波及先の欄');
      (await until(() => $<HTMLButtonElement>('[data-action=ripple-new]'), '新しい協議を起こすボタン')).click();
      setInput(await until(() => $<HTMLInputElement>('[data-field=new-q-title]'), '見出しの欄'), '自己検査: 決定から出た新しい事項 😀');
      (await until(() => { const b = $<HTMLButtonElement>('[data-action=new-q]'); return b && !b.disabled ? b : null; }, '起こすボタン')).click();
      await until(() => document.querySelector('[data-testid=qa-detail] .title')?.textContent?.includes('自己検査: 決定から出た新しい事項 😀') ? true : null, '新しい協議の詳細が開く');
      const items = (await client.call('qa.list', {})).items;
      const nq = items.find((x) => x.title.includes('自己検査: 決定から出た新しい事項'));
      if (!nq || nq.parent !== 'Q2611_001' || nq.status !== '未回答') throw new Error('新しい協議が台帳にありません');
      return `Q2611_002 を確かめて付随解決・${nq.id} を派生して起こした`;
    });
    await step('決定の反映: 反映アイテムを足し、決定を別の案に変えると付け替わる（本物の書き込み）', async () => {
      await client.call('qa.link', { cr: 'C2611_001', q: decidedId });   // 前の手順で決定した協議を、変更要求に結び付ける
      $('[data-nav=overview]')!.click();   // 別の画面を経由して、未決一覧を読み直させる
      await until(() => $('[data-testid=overview]'), '概要');
      $('[data-nav=discussions]')!.click();
      await until(() => $('[data-testid=discussions]'), '未決一覧');
      (await until(() => $<HTMLButtonElement>('[data-tab=decided]'), '決定のタブ')).click();
      const row = await until(() => $$(`[aria-label=協議事項] .row[data-id="${decidedId}"]`)[0], '行 ' + decidedId);
      row.querySelector<HTMLButtonElement>('.rowmain')!.click();
      await until(() => $('[data-testid=reflect]'), '決定の反映の欄');
      setInput(await until(() => $<HTMLInputElement>('[data-field=reflect-summary]'), '要約の欄'), '自己検査: 決定を反映する');
      (await until(() => $<HTMLButtonElement>('[data-action=reflect]'), '反映アイテムを足すボタン')).click();
      const reflected = await until(() => $('[data-testid=reflected]'), '反映するアイテムが出る');
      const item = (await client.call('qa.list', {})).items.find((x) => x.id === decidedId)!.reflectedBy[0];
      if (!item || !reflected.textContent?.includes(item)) throw new Error('反映アイテムが画面に出ていません');
      // 決定を別の案に変える（決め直し）と、アイテムの根拠が新しい案に付け替わる
      (await until(() => $<HTMLButtonElement>('[data-pick=B]'), '案 B の選択')).click();
      (await until(() => $<HTMLButtonElement>('[data-action=decide]'), '決定ボタン')).click();
      await until(() => $$('.toast').some((x) => x.textContent?.includes('付け替え')), '付け替えた旨の通知');
      const q = (await client.call('qa.list', {})).items.find((x) => x.id === decidedId)!;
      if (q.decision?.alternative !== `${decidedId}-B` || q.reflectedBy[0] !== item) throw new Error('決め直しで根拠が付け替わっていません');
      const sw = await client.call('sweep.run', {});
      if (!sw.findings.some((f) => f.code === 'S_DECISION_CHANGED' && f.subject === item)) throw new Error('点検に「決定が変わった」が出ていません');
      return `${item} を足して、決定を B に変えた（付け替え・点検に出る）`;
    });
    await step('案の無い協議: 追加回答なしで進める・回答を記録する・取り下げて再協議に戻す（本物の書き込み）', async () => {
      const noAlt = async () => (await client.call('qa.list', {})).items.filter((x) => x.status === '未回答' && x.alternatives.length === 0);
      const before = await noAlt();
      if (before.length < 3) throw new Error('案の無い未回答の協議が足りません: ' + before.length);
      const open = async (id: string) => {
        (await until(() => $<HTMLButtonElement>('[data-tab=open]'), '未決のタブ')).click();
        const row = await until(() => $$('[aria-label=協議事項] .row[data-id]').find((r) => r.getAttribute('data-id') === id), `行 ${id}`);
        row.querySelector<HTMLButtonElement>('.rowmain')!.click();
        await until(() => $(`[data-testid=qa-detail][data-id="${id}"]`), `詳細 ${id}`);
        await until(() => $('[data-testid=handle]'), '「この件の扱い」が案の無い協議にも出る');
      };
      const gone = (id: string) => until(() => !$$('[aria-label=協議事項] .row[data-id]').some((r) => r.getAttribute('data-id') === id), `未決の一覧から消える ${id}`);
      // 1) 追加回答なしで進める
      const a = before[0].id;
      await open(a);
      $<HTMLButtonElement>('[data-handle=proceed]')!.click();
      setInput(await until(() => $<HTMLInputElement>('[data-field=proceed-reason]'), '理由の欄'), '自己検査: 着手できる');
      (await until(() => $<HTMLButtonElement>('[data-action=proceed]'), '進めるボタン')).click();
      await gone(a);
      const qa = (await client.call('qa.list', {})).items.find((x) => x.id === a)!;
      if (qa.status !== '回答済み（決定不要）' || !qa.statusNote?.includes('自己検査: 着手できる')) throw new Error('追加回答なしの記録が台帳にありません');
      if (before[0].blockingItems.length > 0 && qa.blockingItems.length > 0) throw new Error('「待ちも解除する」が効いていません: ' + qa.blockingItems.join(','));
      // 2) 回答を記録する（日本語・英語・絵文字の混在）
      const b = before[1].id;
      await open(b);
      $<HTMLButtonElement>('[data-handle=answer]')!.click();
      const text = '90 日で足りる / 90 days is enough 😀';
      setInput(await until(() => $<HTMLTextAreaElement>('[data-field=answer-text]'), '回答の欄'), text);
      (await until(() => { const x = $<HTMLButtonElement>('[data-action=answer]'); return x && !x.disabled ? x : null; }, '記録ボタン')).click();
      await gone(b);
      const qb = (await client.call('qa.list', {})).items.find((x) => x.id === b)!;
      if (qb.status !== '回答済み（決定不要）' || qb.answer !== text) throw new Error('回答がそのまま台帳に保存されていません');
      // 3) 取り下げる（理由は必須: 空のままではボタンが押せない）
      const c = before[2].id;
      await open(c);
      $<HTMLButtonElement>('[data-handle=withdraw]')!.click();
      const wbtn = await until(() => $<HTMLButtonElement>('[data-action=withdraw]'), '取り下げボタン');
      if (!wbtn.disabled) throw new Error('理由が空でも取り下げられます');
      setInput(await until(() => $<HTMLInputElement>('[data-field=withdraw-reason]'), '理由の欄'), '自己検査: 不要');
      await until(() => !$<HTMLButtonElement>('[data-action=withdraw]')!.disabled, '理由を入れると押せる');
      $<HTMLButtonElement>('[data-action=withdraw]')!.click();
      await gone(c);
      const qc = (await client.call('qa.list', {})).items.find((x) => x.id === c)!;
      if (qc.status !== '取り下げ' || qc.withdrawnReason !== '自己検査: 不要') throw new Error('取り下げが台帳に書かれていません');
      // 4) 取り下げの個別リストに理由つきで出て、再協議に戻せる（理由は必須）
      (await until(() => $<HTMLButtonElement>('[data-tab=withdrawn]'), '取り下げのタブ')).click();
      const wrow = await until(() => $$('[aria-label=協議事項] .row[data-id]').find((r) => r.getAttribute('data-id') === c), '取り下げの個別リストに出る');
      if (!wrow.textContent?.includes('自己検査: 不要')) throw new Error('取り下げの理由が一覧に出ていません');
      wrow.querySelector<HTMLButtonElement>('.rowmain')!.click();
      await until(() => $(`[data-testid=qa-detail][data-id="${c}"]`), `詳細 ${c}`);
      $<HTMLButtonElement>('[data-handle=reopen]')!.click();
      const rbtn = await until(() => $<HTMLButtonElement>('[data-action=reopen]'), '再協議ボタン');
      if (!rbtn.disabled) throw new Error('理由が空でも再協議に戻せます');
      setInput(await until(() => $<HTMLInputElement>('[data-field=reopen-reason]'), '再協議の理由の欄'), '自己検査: やはり決める');
      await until(() => !$<HTMLButtonElement>('[data-action=reopen]')!.disabled, '理由を入れると押せる');
      $<HTMLButtonElement>('[data-action=reopen]')!.click();
      await gone(c);
      const qd = (await client.call('qa.list', {})).items.find((x) => x.id === c)!;
      if (qd.status !== '未回答' || qd.withdrawnReason) throw new Error('再協議に戻っていません');
      return `${a} 追加回答なし・${b} 回答・${c} 取り下げ→再協議`;
    });
    await step('画面の外から指す id が、どの画面でも重ならず、主なものがある（見本の台帳。spec 05 §5.10）', async () => {
      const seen: string[] = [];
      const check = async (what: string, must: string[]) => {
        await until(() => must.every((id) => document.getElementById(id)), what + ' の id: ' + must.join(','));
        const dup = duplicateIds();
        if (dup.length) throw new Error(what + ' で id が重なっています: ' + dup.join(','));
        seen.push(`${what} ${document.querySelectorAll('[id]').length}`);
      };
      const nav = (s: string) => $<HTMLButtonElement>('#nav-' + s)!.click();
      nav('map'); await check('地図', ['map', 'nav-map', 'project-counts', 'fld-map-cr', 'act-map-reload', 'lang-ja', 'lang-en']);
      nav('overview'); await check('概要', ['overview', 'card-features', 'card-discussions', 'go-features', 'act-sweep-again']);
      nav('features'); await check('機能候補', ['features', 'cand-counts', 'cand-selection', 'fld-feature-name', 'act-accept']);
      await until(() => $('input[id^="cand-"]') && $('[id^="rename-F"]'), '候補の行・機能の名前を直すボタンの id');
      nav('discussions'); await check('未決一覧', ['discussions', 'fld-talk-search', 'tab-open']);
      (await until(() => $<HTMLButtonElement>('[id^="q-"]'), '協議の行の id')).click();
      await check('協議の詳細', ['qa-detail']);
      nav('workflow'); await check('はじめる', ['workflow']);
      nav('changes'); await check('変更要求', ['changes', 'nav-changes']);
      (await until(() => $<HTMLButtonElement>('[id^="cr-C"]'), '変更要求の行の id')).click();
      await check('変更要求の詳細', ['cr-detail', 'tab-cr-items', 'tab-cr-triage', 'tab-cr-verify']);
      $<HTMLButtonElement>('#tab-cr-triage')!.click();
      await until(() => $('#tri-counts'), '振り分けのタブの id', 15000);
      await check('振り分け', ['triage', 'tri-counts']);
      $<HTMLButtonElement>('#tab-cr-verify')!.click();
      await until(() => $('#verify-setup') ?? $('#verify-result'), '動作確認のタブの id', 15000);
      await check('動作確認', ['cr-detail']);
      nav('map'); await until(() => $('#map'), '地図に戻る');
      return seen.join('・');
    });
    await step('変更要求: 一覧・開発アイテム・動作確認のタブが出る（見本の台帳は照合が未設定なので案内が出る）', async () => {
      $('[data-nav=changes]')!.click();
      await until(() => $('[data-testid=changes]'), '変更要求');
      const row = await until(() => $<HTMLButtonElement>('[data-list=changes] [data-action=select-cr]'), '変更要求の行');
      row.click();
      await until(() => $('[data-list=cr-items] .row'), '開発アイテムの一覧');
      $<HTMLButtonElement>('[data-tab=verify]')!.click();
      await until(() => $('[data-testid=verify-setup]') ?? $('[data-testid=verify-result]'), '動作確認のタブ', 15000);
      return $('[data-testid=verify-setup]') ? '照合は未設定（案内）' : '照合の結果';
    });
    await step('英語に切り替えて、英語で入力・保存・表示できる（翻訳しない記載事項は原文のまま）', async () => {
      (await until(() => $<HTMLButtonElement>('[data-lang=en]'), '言語の切り替え')).click();
      await until(() => document.querySelector('[data-nav=map]')?.textContent === 'System map', '英語のナビ');
      if ($('[data-testid=project] .plabel')?.textContent !== 'Project') throw new Error('帯の見出しが英語になっていません');
      if (localStorage.getItem('traceloop.lang') !== 'en') throw new Error('言語が保存されていません');
      if (document.documentElement.lang !== 'en') throw new Error('html の lang が en になっていません');
      $('[data-nav=features]')!.click();
      await until(() => $('[data-testid=features]'), 'Features');
      const boxes = await until(() => { const b = $$<HTMLInputElement>('[data-list=candidates] .row[data-key] input[type=checkbox]:not(:disabled)'); return b.length ? b : null; }, 'candidates');
      boxes[0].click();
      const name = await until(() => $<HTMLInputElement>('[data-field=feature-name]'), 'name field');
      const english = 'Memo management & Café 😀 / メモの管理';
      setInput(name, english);
      (await until(() => { const b = $<HTMLButtonElement>('[data-action=accept]'); return b && !b.disabled ? b : null; }, 'accept button')).click();
      await until(() => $$('[data-table=features] tbody tr').some((tr) => tr.textContent?.includes(english)), '英語と日本語の混在の機能名が表に出る');
      const saved = (await client.call('features.list', {})).items.some((f) => f.name === english);
      if (!saved) throw new Error('入力した機能名がそのまま台帳に保存されていません');
      if (!$$('.toast').some((x) => x.textContent?.includes('Confirmed'))) throw new Error('通知が英語になっていません');
      $('[data-nav=discussions]')!.click();
      await until(() => $('[data-testid=discussions]'), 'Discussions');
      const tab = await until(() => $('[data-tab=open]'), 'open tab');
      if (!tab.textContent?.includes('Open (unanswered')) throw new Error('タブが英語になっていません: ' + tab.textContent);
      await until(() => $$('[data-list=talks] .row .pill').some((p) => p.textContent === 'Unanswered' || p.textContent?.startsWith('Proposed')), '状態が英語で出る');
      (await until(() => $<HTMLButtonElement>('[data-lang=ja]'), 'ja button')).click();
      await until(() => document.querySelector('[data-nav=map]')?.textContent === 'システムマップ', '日本語に戻る');
      return '英語の機能名を保存・表示、状態は英語表示、日本語に戻せる';
    });
    await step('画面の外で台帳が変わったら、地図の「読み直す」と画面の移動で上の帯の件数が追いつく', async () => {
      const header = () => $('[data-testid=project-counts]')?.textContent ?? '';
      $('[data-nav=map]')!.click();
      await until(() => $('[data-testid=map]'), 'システムマップ');
      await until(() => header().length > 0, '帯の件数');
      const wait = () => sleep(300);
      await wait();
      // 画面の操作を通さずに書く（useCommand を通らないので、画面は台帳が変わったことを知らない。CLI で書いたのと同じ状態）
      const open = (await client.call('qa.list', {})).items.filter((x) => x.status === '未回答');
      if (open.length < 2) throw new Error('未回答の協議が足りません: ' + open.length);
      const before = header();
      await client.call('qa.withdraw', { id: open[0].id, reason: '自己検査: 画面の外の書き込み' });
      await wait();
      if (header() !== before) throw new Error('前提が崩れています（書き込みの通知なしで帯が変わりました）: ' + header());
      $<HTMLButtonElement>('#act-map-reload')!.click();
      await until(() => header() !== before, '「読み直す」のあとに帯の件数が変わる');
      const reloaded = header();
      await client.call('qa.withdraw', { id: open[1].id, reason: '自己検査: 画面の外の書き込み 2' });
      $('[data-nav=overview]')!.click();
      await until(() => header() !== reloaded, '画面を移ったあとに帯の件数が変わる');
      return `${before} → ${header()}`;
    });
    await step('変更要求の「完了・中止」の入力欄は、案内文が欠けない（日本語・English）', async () => {
      $('[data-nav=changes]')!.click();
      (await until(() => $<HTMLButtonElement>('[data-list=changes] [data-action=select-cr]'), '変更要求の行')).click();
      (await until(() => $<HTMLButtonElement>('#tab-cr-close'), '完了・中止のタブ')).click();
      const ctx = document.createElement('canvas').getContext('2d')!;
      const seen: string[] = [];
      for (const lang of ['en', 'ja']) {
        $<HTMLButtonElement>(`[data-lang=${lang}]`)!.click();
        await until(() => document.documentElement.lang === lang, '言語 ' + lang);
        const inputs = await until(() => { const l = $$<HTMLInputElement>('#cr-detail input[placeholder]'); return l.length >= 3 ? l : null; }, '理由の入力欄');
        for (const i of inputs) {
          const s = getComputedStyle(i);
          ctx.font = s.font;
          const need = Math.ceil(ctx.measureText(i.placeholder).width);
          const room = i.clientWidth - parseFloat(s.paddingLeft) - parseFloat(s.paddingRight);
          if (need > room) throw new Error(`案内文が欠けます（${lang}・${i.id}）: 必要 ${need}px・欄 ${Math.floor(room)}px`);
        }
        seen.push(`${lang} ${inputs.length} 欄`);
      }
      return seen.join('・');
    });
    await step('変更要求の「振り分け」: 候補を要調査・対象外（理由が要る）・対象（附番）に決め、附番は「開発アイテム」に出る。要調査は未決に戻せ、附番済みは戻せない。起点を足して洗い出すと実行が増え、変更要求の起点が置き換わる（本物の書き込み）', async () => {
      // 見本の C2611_001 には demo が 2 回目の洗い出し（起点の語 memo）を記録してある（0.81A: 起点も memo に置き換わる）。実行の番号・附番は変更要求の中の連番なので、実際の月に依らない
      const apply = () => until(() => { const b = $<HTMLButtonElement>('#act-tri-apply'); return b && !b.disabled ? b : null; }, '適用のボタンが押せる');
      const status = (rank: number) => $(`#tri-st-${rank}`)?.textContent ?? '';
      $('[data-nav=changes]')!.click();
      (await until(() => $<HTMLButtonElement>('#cr-C2611_001'), 'C2611_001 の行')).click();
      (await until(() => $<HTMLButtonElement>('#tab-cr-triage'), '振り分けのタブ')).click();
      const counts = await until(() => $('#tri-counts')?.textContent, '振り分けの件数', 15000);
      const m = /^実行 2: 候補 (\d+) 件のうち決定済み 0 件・未決 (\d+) 件$/.exec(counts);
      if (!m || Number(m[1]) < 3 || m[1] !== m[2]) throw new Error('振り分けの件数が見本の 2 回目の洗い出しと違います: ' + counts);
      (await until(() => $<HTMLInputElement>('#chk-tri-2'), '2 位のチェック')).click();
      $<HTMLButtonElement>('#act-tri-investigate')!.click();
      (await apply()).click();
      await until(() => status(2) === '要調査', '2 位が要調査になる');
      $<HTMLInputElement>('#chk-tri-3')!.click();
      $<HTMLButtonElement>('#act-tri-excluded')!.click();
      await until(() => $<HTMLButtonElement>('#act-tri-apply')?.disabled === true && $('#fld-tri-reason'), '理由が空の間は押せない');
      setInput($<HTMLInputElement>('#fld-tri-reason')!, '自己検査: 表示だけ');
      (await apply()).click();
      await until(() => status(3) === '対象外', '3 位が対象外になる');
      $<HTMLInputElement>('#chk-tri-1')!.click();
      $<HTMLButtonElement>('#act-tri-target')!.click();
      (await apply()).click();
      await until(() => status(1).startsWith('対象 C2611_001-'), '1 位が対象として附番される');
      const item = status(1).slice('対象 '.length);
      if (!$<HTMLInputElement>('#chk-tri-1')!.disabled) throw new Error('附番済みの候補がまだ選べます');
      const after = $('#tri-counts')?.textContent ?? '';
      if (!after.includes('決定済み 3 件')) throw new Error('決定のあとの件数: ' + after);
      // 0.81A: 取り消し。要調査は未決に戻せる。附番済みを含む選択ではボタンが押せない
      $<HTMLInputElement>('#chk-tri-2')!.click();
      await until(() => $<HTMLButtonElement>('#act-tri-undo')?.disabled === false, '未決に戻すが押せる');
      $<HTMLButtonElement>('#act-tri-undo')!.click();
      await until(() => status(2) === '未決', '2 位が未決に戻る');
      // 0.81A: 起点。畳んだ見出しに記録した起点（memo）、開いて語を足すと「この起点で洗い出す」になり、洗い出すと実行 3
      // 対象外だけを選べば押せる（附番済みの 1 位はチェック自体ができない）。選びは戻しておく
      $<HTMLInputElement>('#chk-tri-3')!.click();
      if ($<HTMLButtonElement>('#act-tri-undo')!.disabled) throw new Error('対象外だけを選んだのに未決に戻すが押せません');
      $<HTMLInputElement>('#chk-tri-3')!.click();
      const summary = await until(() => $('#act-starts-toggle')?.textContent, '起点の見出し');
      if (!summary.includes('memo')) throw new Error('記録した起点が memo になっていません（demo の 2 回目の洗い出しで置き換わるはず）: ' + summary);
      $<HTMLElement>('#act-starts-toggle')!.click();
      setInput(await until(() => $<HTMLInputElement>('#fld-start-word'), '起点の語の欄'), 'search');
      (await until(() => { const b = $<HTMLButtonElement>('#act-start-add-word'); return b && !b.disabled ? b : null; }, '語を足すが押せる')).click();
      const chip = await until(() => $('#start-1')?.textContent?.match(/関数 \d+ 件/) ? $('#start-1')!.textContent : null, '足した語の件数', 15000);
      const runLabel = $('#act-impact-run')?.textContent ?? '';
      if (runLabel !== 'この起点で洗い出す') throw new Error('起点を変えたのに洗い出しのボタンが「' + runLabel + '」');
      $<HTMLButtonElement>('#act-impact-run')!.click();
      const counts3 = await until(() => { const x = $('#tri-counts')?.textContent ?? ''; return x.startsWith('実行 3:') ? x : null; }, '実行 3 の候補', 30000);
      const recorded = (await client.call('screen.list', { cr: 'C2611_001' })).starts.map((x) => x.value).join(',');
      if (recorded !== 'memo,search') throw new Error('変更要求の起点が置き換わっていません: ' + recorded);
      $<HTMLButtonElement>('#tab-cr-items')!.click();
      await until(() => $(`#st-${item}`), `「開発アイテム」に ${item} が出る`);
      return `${counts} → ${after}・附番 ${item}・未決に戻す・起点 ${chip} → ${counts3}`;
    });
    await step('はじめる: 新しいプロジェクトを作る（フォルダを選ぶ → 名前 → 台帳を作る）と、そのまま指示の手順へ進む', async () => {
      $('[data-nav=workflow]')!.click();
      await until(() => $('[data-testid=workflow]'), 'はじめる');
      await until(() => $('[data-panel=prompt]'), '台帳があるときは、指示の手順から始まる');
      $<HTMLButtonElement>('[data-step=project] .stepbtn')!.click();
      await until(() => $('[data-testid=current-project]'), 'いまのプロジェクト（見本の台帳）');
      const before = (await client.call('wf.state', {})).ledger;
      $<HTMLButtonElement>('[data-action=toggle-more]')!.click();
      await until(() => $('[data-testid=create-form]'), '新しいプロジェクトの欄');
      const create = await until(() => $<HTMLButtonElement>('[data-action=wf-init]'), '台帳を作るボタン');
      if (!create.disabled) throw new Error('フォルダも名前も無いのに、台帳を作れます');
      $<HTMLButtonElement>('[data-action=pick-source]')!.click();
      await until(() => $('[data-testid=picked-source]')?.textContent?.includes('csharp-mini'), '選んだソースのフォルダ');
      const sys = await until(() => $<HTMLInputElement>('[data-field=system]'), 'プロジェクト名の欄');
      if (sys.value !== 'v1') throw new Error('フォルダ名が名前の初期案になっていません: ' + sys.value);
      setInput(sys, '自己検査プロジェクト');
      await until(() => !$<HTMLButtonElement>('[data-action=wf-init]')!.disabled, '名前を入れると押せる');
      $<HTMLButtonElement>('[data-action=wf-init]')!.click();
      await until(() => $('[data-panel=prompt]'), '台帳を作ると、指示の手順へ進む');
      await until(() => $('[data-testid=project] .pname')?.textContent === '自己検査プロジェクト', 'プロジェクトの帯が新しい台帳になる');
      const st = await client.call('wf.state', {});
      if (!st.ledger || st.ledger === before) throw new Error('台帳が切り替わっていません');
      if (st.system !== '自己検査プロジェクト' || st.features !== 0) throw new Error('作った台帳の状態が違います');
      return `台帳 ${st.system}・root ${st.roots[0].name}`;
    });
    await step('はじめる: 指示を作ってコピー・保存できる（資料の名前・観点が入る）', async () => {
      const text = () => $<HTMLTextAreaElement>('[data-testid=prompt-text]')?.value ?? '';
      await until(() => text().includes('自己検査プロジェクト'), '作成の指示（プロジェクト名入り）');
      $<HTMLButtonElement>('[data-action=add-manual]')!.click();
      await until(() => $('[data-testid=manual-files]')?.textContent?.includes('開発タスク.md'), '追加した資料のファイル名');
      setInput($<HTMLTextAreaElement>('[data-field=viewpoints]')!, '自己検査の観点');
      await until(() => text().includes('開発タスク.md') && text().includes('自己検査の観点'), '資料と観点が指示に入る');
      if (text().includes('{{')) throw new Error('差し込みの穴が残っています');
      $<HTMLButtonElement>('[data-action=copy-prompt]')!.click();
      await until(() => $('[data-action=copy-prompt]')?.textContent?.includes('✓'), 'コピーした印');
      $<HTMLButtonElement>('[data-action=save-prompt]')!.click();
      await until(() => $$('.toast').some((x) => x.textContent?.includes('prompt-generate.txt')), '保存した通知');
      $<HTMLButtonElement>('[data-kind=check]')!.click();
      await until(() => text().includes('点検の指示'), '点検の指示に切り替わる');
      return '作成・点検の指示を表示、コピー・保存';
    });
    await step('はじめる: 取り込みファイルを検査して、取り込む（台帳に反映される）', async () => {
      $<HTMLButtonElement>('[data-action=to-check]')!.click();
      await until(() => $('[data-panel=check]'), '検査の手順');
      $<HTMLButtonElement>('[data-action=pick-package]')!.click();
      const res = await until(() => $('[data-testid=check-result]'), '検査の結果');
      if (res.getAttribute('data-importable') !== '1') throw new Error('取り込めない判定です: ' + res.textContent);
      if ((await client.call('wf.state', {})).features !== 0) throw new Error('検査で台帳に書き込まれています');
      if (!$$('.diags .row').some((r) => r.textContent?.includes('I_IMPORT_COVERAGE'))) throw new Error('ソースとの照合（網羅）が出ていません');
      $<HTMLButtonElement>('[data-action=to-import]')!.click();
      await until(() => $('[data-testid=step-import]'), '取り込みの手順');
      const rows = $$('[aria-label=取り込みの予行] tbody tr').map((r) => r.textContent ?? '');
      if (rows.length !== 4 || !rows[0].includes('3')) throw new Error('予行の件数: ' + rows.join('/'));
      $<HTMLButtonElement>('[data-action=wf-import]')!.click();
      await until(() => $('[data-testid=step-done]'), '確かめるの手順');
      const st = await client.call('wf.state', {});
      if (st.imported.features !== 3 || st.imported.changes !== 2 || st.imported.items !== 5 || st.imported.questions !== 1) throw new Error('取り込みの件数: ' + JSON.stringify(st.imported));
      // 上の帯の件数も、同じ台帳のまま取り込んだあとに読み直される（0.65B で直した不具合: 0 のまま残っていた）
      await until(() => $('[data-testid=project-counts]')?.textContent?.includes('3'), '上の帯の件数が取り込み後の値になる');
      $<HTMLButtonElement>('[data-action=done-overview]')!.click();
      const nums = await until(() => { const n = $$('.card .num').map((x) => Number(x.textContent)); return n.length === 4 && n[0] === 3 ? n : null; }, '概要に取り込んだ機能の件数');
      return `取り込み 機能 3・変更要求 2・アイテム 5・協議 1（概要 ${nums.join('/')}）`;
    });
    await finish(client, steps);
  } catch {
    await finish(client, steps);
  }
}

async function finish(client: BridgeClient, steps: Step[]) {
  const passed = steps.length >= 15 && steps.every((s) => s.ok);
  const report = { passed, steps, ua: navigator.userAgent };
  try { await (client as unknown as { call(t: string, p: unknown): Promise<unknown> }).call('selftest.report', report); } catch { /* 報告できなければホストが時間切れにする */ }
}
