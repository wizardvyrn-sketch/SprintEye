'use strict';
/* TraceLoop UI モック（使い捨て）。状態は S に集約し、操作のたびに全体を描き直す。 */

// ---------- 小道具 ----------
const $ = (s, r = document) => r.querySelector(s);
const $$ = (s, r = document) => [...r.querySelectorAll(s)];
const e = s => String(s ?? '').replace(/[&<>"]/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]));
const pad2 = n => String(n).padStart(2, '0');
const days = (a, b) => Math.round((Date.parse(b) - Date.parse(a)) / 86400000);
const pill = st => `<span class="pill st-${ST_CLASS[st] || 'todo'}"><span class="ic" aria-hidden="true">${ST_ICON[st] || '·'}</span>${e(st)}</span>`;
const badgeCert = c => `<span class="badge ${c === '推定' ? 'infer' : 'sure'}" title="${c === '推定' ? '静的に追えない。推定' : '静的に追えた'}">${e(c)}</span>`;
const idl = id => `<a class="id ${findAny(id) ? '' : 'ghost'}" data-act="open" data-id="${e(id)}" title="${findAny(id) ? '' : '台帳にない ID'}">${e(id)}</a>`;
const store = { get(k, d) { try { return localStorage.getItem(k) ?? d; } catch { return d; } }, set(k, v) { try { localStorage.setItem(k, v); } catch { /* 無視 */ } } };

// ---------- 状態 ----------
const D = structuredClone({ FEATURES, TESTS, QS, CRS });   // 操作で書き換わる台帳の写し
const S = {
  view: 'hud', crId: 'C2611_001', crTab: 'items',
  theme: store.get('tl.theme', 'dark'), density: store.get('tl.density', 'normal'), fs: +store.get('tl.fs', 14), w: store.get('tl.w', 'fit'),
  tri: { sel: 0, dist: 4, dec: 'all', chk: new Set(), pend: null, err: '', undo: [] },
  cd: { sel: 'MainWindow.Window_Closing', depth: 0, hub: 0, excl: new Set(), chk: new Set(), names: {}, conf: {} },
  qa: { open: null, stale: 10, filter: 'open' },
  mx: { gaps: false },
  gr: { infer: true, fns: true, focus: null, kinds: new Set(DATA_NODES.map(d => d.kind)) },
  imp: { style: 'branch', enc: '自動判定', merged: true, map: ['No', '日付', '質問者', '質問', '回答者', '回答', '状態', '関連ID'], states: { '決定': '決定', '未回答': '未回答', '案提示・決定待ち': '案提示・決定待ち', '保留': '保留', '回答済': '回答済み（決定不要）', '要確認': '' } },
  set: { send: { ledger: false, git: false, pr: false, ai: false, write: false }, mode: '単独' },
  drawer: null, pal: null, help: false, confirm: null, sim: { item: 'C2611_001-01' },
};
const FS_MIN = 11, FS_MAX = 20;

// ---------- 参照・導出 ----------
const F = id => D.FEATURES.find(x => x.id === id);
const T = id => D.TESTS.find(x => x.id === id);
const Q = id => D.QS.find(x => x.id === id);
const CR = id => D.CRS.find(x => x.id === id);
const ITEMS = () => D.CRS.flatMap(c => c.items.map(i => ({ cr: c, item: i })));
const itemById = id => ITEMS().find(x => x.item.id === id);
const altById = id => D.QS.flatMap(q => q.alts.map(a => ({ q, a }))).find(x => x.a.id === id);
function findAny(id) { return F(id) || T(id) || Q(id) || CR(id) || itemById(id) || altById(id) || DATA_NODES.find(d => d.id === id) || null; }
const isOpenQ = q => q.status === '未回答' || q.status === '案提示・決定待ち';
const qAge = q => days(q.asked, TODAY);
const blockedBy = q => ITEMS().filter(x => x.item.waiting.includes(q.id));

function completion(cr) {
  const items = cr.items;
  const notDone = items.filter(i => !['確認済み', '対象外'].includes(i.status));
  const review = items.filter(i => i.status === '要確認');
  const openQs = cr.qs.map(Q).filter(q => q && isOpenQ(q));
  const noReason = cr.screening.filter(s => s.d === '対象外' && !s.reason);
  const undecidedScreen = cr.id === 'C2611_002' ? CANDS.filter(c => !cr.screening.find(s => s.t === c.k && s.d)).length : 0;
  const list = [
    { ok: items.length > 0 && notDone.length === 0, text: `すべての開発アイテムが「確認済み」か「対象外」（${items.length - notDone.length} / ${items.length}）`, ids: notDone.map(i => i.id) },
    { ok: review.length === 0, text: `「要確認」のアイテムがない（${review.length} 件）`, ids: review.map(i => i.id) },
    { ok: openQs.length === 0, text: `紐づく協議事項がすべて決定・回答済み・取り下げ（未決 ${openQs.length} 件）`, ids: openQs.map(q => q.id) },
    { ok: noReason.length === 0, text: `洗い出しの「対象外」すべてに理由がある（理由なし ${noReason.length} 件）`, ids: [] },
  ];
  if (cr.id === 'C2611_002') list.unshift({ ok: undecidedScreen === 0, text: `洗い出しの候補をすべて振り分けた（未判定 ${undecidedScreen} 件）`, ids: [] });
  return { ok: list.every(x => x.ok), list };
}

function featureRow(f) {
  const ts = D.TESTS.filter(t => t.f === f.id);
  const ex = ts.filter(t => t.existing);
  const pass = ts.filter(t => t.result === '合格').length, fail = ts.filter(t => t.result === '不合格').length, notRun = ts.filter(t => t.existing && (t.result === '未実施' || t.result == null)).length;
  const ver = ts.filter(t => t.verif).length;
  const oq = D.QS.filter(q => isOpenQ(q) && q.refs.includes(f.id));
  const items = ITEMS().filter(x => x.item.f === f.id);
  return { f, ts, ex, pass, fail, notRun, ver, oq, items };
}

function checks() {
  const g = [];
  g.push({ key: 'notest', title: 'テストのない機能', why: '機能に対応する検査事項がない、または既存テストと結び付いていない', rows: D.FEATURES.map(featureRow).filter(r => r.ts.length === 0).map(r => ({ id: r.f.id, text: `${r.f.name}：検査事項がありません` })).concat(
    D.FEATURES.map(featureRow).filter(r => r.ts.length > 0 && r.ex.length === 0).map(r => ({ id: r.f.id, text: `${r.f.name}：検査事項はあるが既存テストと未連携` }))) });
  const ghost = [];
  D.QS.forEach(q => q.refs.forEach(r => { if (!findAny(r)) ghost.push({ id: q.id, text: `${q.id} が存在しない ID「${r}」を参照しています` }); }));
  g.push({ key: 'ghost', title: '存在しない ID', why: '参照されているが台帳にない ID。元の表の書き間違いか、廃止した ID', rows: ghost });
  const drift = D.FEATURES.filter(f => f.drift).map(f => ({ id: f.id, text: `${f.name}：入口のハッシュがずれています（${f.drift} 件）` }))
    .concat(ITEMS().filter(x => x.item.status === '要確認').map(x => ({ id: x.item.id, text: `${x.item.summary}：確認後に変更箇所が変わりました` })));
  g.push({ key: 'drift', title: 'ずれた紐づけ（要確認）', why: '台帳に記録した anchor のハッシュとソースの現状が合わない', rows: drift });
  g.push({ key: 'undone', title: '決定済みだが未着手', why: '協議で案が決まったのに、紐づく開発アイテムが未着手', rows: ITEMS().filter(x => x.item.decidedBy && x.item.status === '未着手').map(x => ({ id: x.item.id, text: `${x.item.summary}（採用: ${x.item.decidedBy}）` })) });
  g.push({ key: 'blocked', title: '未決が止めている', why: '協議事項が未決のため、開発アイテムが協議待ち', rows: ITEMS().filter(x => x.item.status === '協議待ち').map(x => ({ id: x.item.id, text: `${x.item.summary}（待ち: ${x.item.waiting.join(', ')}）` })) });
  g.push({ key: 'notverified', title: '「テストがある」≠「確かめた」', why: 'テストの有無と、最新の合否・実機確認は別。落ちている・未実施のものを表示', rows: D.TESTS.filter(t => t.existing && t.result !== '合格' && !t.verif).map(t => ({ id: t.id, text: `${t.stmt}（最新: ${t.result}）` })) });
  return g;
}
const countChecks = () => checks().reduce((n, g) => n + g.rows.length, 0);
const countReview = () => checks().find(g => g.key === 'drift').rows.length;
const countOpenQ = () => D.QS.filter(isOpenQ).length;

// ---------- 取り消し・通知 ----------
let toastTimer = null;
function toast(msg, undoLabel, undoFn) {
  const t = $('#toast');
  t.innerHTML = `<span>${msg}</span>${undoLabel ? `<button class="btn sm" id="toast-undo">${e(undoLabel)}</button>` : ''}`;
  t.classList.add('show');
  if (undoFn) $('#toast-undo').onclick = () => { undoFn(); t.classList.remove('show'); };
  clearTimeout(toastTimer); toastTimer = setTimeout(() => t.classList.remove('show'), 5200);
}

// ---------- ドメイン操作 ----------
function advanceItem(id) {
  const x = itemById(id); if (!x) return;
  const it = x.item, order = ['未着手', '実装済み', 'テスト済み', '確認済み'];
  if (it.status === '協議待ち') { toast(`「協議待ち」は進められません。<b>${it.waiting.join(', ')}</b> を決定すると解除されます。`); return; }
  if (it.status === '要確認') { it.status = '実装済み'; it.drift = null; it.hist.push([TODAY + ' 10:00', '実装済み', '手動（要確認を解消）']); toast(`${it.id} の要確認を解消しました。`); return; }
  const n = order.indexOf(it.status); if (n < 0 || n === order.length - 1) return;
  it.status = order[n + 1];
  if (it.status === '確認済み') it.verified = `sample-user / ${TODAY} / 実機`;
  it.hist.push([TODAY + ' 10:00', it.status, it.status === '確認済み' ? '手動（実機）' : '手動']);
  toast(`${it.id} を「${it.status}」にしました。`);
}
function decideQ(qid, altId) {
  const q = Q(qid); const alt = q.alts.find(a => a.id === altId); q.hist = q.hist || hudQBase(q);
  q.alts.forEach(a => { a.outcome = a.id === altId ? '採用' : '不採用'; if (a.id !== altId) a.why = a.why || '採用案のほうが適切と判断'; });
  q.status = '決定'; q.decision = altId; q.hist.push([TODAY + ' 10:00', '決定', `${altId} を採用`]);
  const freed = [];
  ITEMS().forEach(({ item }) => {
    if (item.waiting.includes(qid)) {
      item.waiting = item.waiting.filter(w => w !== qid); item.decidedBy = altId;
      if (!item.waiting.length && item.status === '協議待ち') { item.status = '未着手'; item.hist.push([TODAY + ' 10:00', '未着手', `協議事項 ${qid} が決定（${altId}）`]); freed.push(item.id); }
    }
  });
  toast(`<b>${qid}</b> を ${altId} で決定。${freed.length ? `止まっていた <b>${freed.join(', ')}</b> の協議待ちを解除し「未着手」にしました（決定済みだが未着手として検査に出ます）。` : ''}`);
}
function recordAnswer(qid) { const q = Q(qid); q.hist = q.hist || hudQBase(q); q.hist.push([TODAY + ' 10:00', '案提示・決定待ち', `案 ${q.pendingAlts.length} 件の回答を記録`]); q.alts = q.pendingAlts.map(a => ({ ...a, outcome: '未決' })); q.status = '案提示・決定待ち'; toast(`${qid} に回答（案 ${q.alts.length} 件）を記録。状態は「案提示・決定待ち」で、まだ未決に数えます。`); }
function simulateDrift(id) {
  const x = itemById(id); if (!x) return; const it = x.item;
  if (!it.anchor || !['実装済み', 'テスト済み', '確認済み'].includes(it.status)) { toast('このアイテムは対象外です（anchor があり、実装済み以降のもの）。'); return; }
  it.prev = it.status; it.status = '要確認'; it.drift = { from: it.hash, to: 'v1:' + Math.random().toString(16).slice(2, 14) };
  it.hist.push([TODAY + ' 10:00', '要確認', 'スキャン（ハッシュがずれた）']);
  toast(`${id} の変更箇所のハッシュがずれました → 「要確認」。完了判定にも反映されます。`);
}

// 振り分け
const CR2 = () => CR('C2611_002');
const sc = k => CR2().screening.find(s => s.t === k);
const decOf = k => sc(k)?.d || null;
const CAND_NODE = { k05: 'D4', k06: 'D2' };   // 候補（設定キー・ファイル）が指すデータ要素
const kindOf = c => ({ 機能: '変更箇所', 関数: '変更箇所', 検査事項: '影響確認', 文書: '文書更新', 設定キー: '影響確認', ファイル: '影響確認' }[c.kind] || '変更箇所');
const triSnap = () => S.tri.undo.push(JSON.stringify({ s: CR2().screening, i: CR2().items, st: CR2().status }));
function triUndo() { const p = S.tri.undo.pop(); if (!p) { toast('取り消せる操作がありません。'); return; } const o = JSON.parse(p); const c = CR2(); c.screening = o.s; c.items = o.i; c.status = o.st; toast('直前の振り分けを取り消しました。'); }
function decideCand(k, dec, reason) {
  const c = CANDS.find(x => x.k === k); const cr = CR2(); triSnap();
  let s = sc(k); if (!s) { s = { t: k, d: null, why: c.why }; cr.screening.push(s); }
  let it = cr.items.find(i => i.id === s.item);
  if (dec === '対象') {
    s.d = '対象'; s.reason = '';
    if (!it) { it = { id: `${cr.id}-${pad2(cr.items.length + 1)}`, kind: kindOf(c), summary: `${c.name} を確認・変更する`, f: c.kind === '機能' ? c.sym.replace('機能 ', '') : 'F2611_006', status: '未着手', waiting: [], decidedBy: null, ev: '', d: CAND_NODE[k], hist: [[TODAY + ' 10:00', '未着手', '洗い出しで附番']] }; cr.items.push(it); s.item = it.id; }
    else if (it.status === '対象外') { it.status = '未着手'; delete it.reason; it.hist.push([TODAY + ' 10:00', '未着手', '振り分けを「対象」に戻した']); }
  } else {
    s.d = dec; s.reason = dec === '対象外' ? reason : '';
    if (it) { it.status = '対象外'; it.reason = dec === '対象外' ? reason : '要調査に戻した'; it.hist.push([TODAY + ' 10:00', '対象外', `振り分けを「${dec}」に変更`]); }
  }
  if (cr.status === '起票') cr.status = '洗い出し中';
}
const triVisible = () => CANDS.filter(c => c.d <= S.tri.dist && (S.tri.dec === 'all' || (S.tri.dec === '未判定' ? !decOf(c.k) : decOf(c.k) === S.tri.dec))).sort((a, b) => a.d - b.d || a.k.localeCompare(b.k));

// 機能候補（到達範囲）
const INDEG = (() => { const m = {}; Object.keys(CALLS).forEach(k => m[k] = m[k] || 0); Object.values(CALLS).forEach(a => a.forEach(n => m[n] = (m[n] || 0) + 1)); return m; })();
function reach(fn, depth, hub, excl) {
  const seen = new Map([[fn, 0]]), cut = new Map(), q = [fn];
  while (q.length) {
    const cur = q.shift(), d = seen.get(cur);
    for (const n of CALLS[cur] || []) {
      if (seen.has(n) || cut.has(n)) continue;
      if ((hub > 0 && INDEG[n] >= hub) || excl.has(n)) { cut.set(n, d + 1); continue; }
      if (depth > 0 && d + 1 > depth) continue;
      seen.set(n, d + 1); q.push(n);
    }
  }
  return { members: [...seen].map(([f, d]) => ({ fn: f, d })), cut: [...cut].map(([f, d]) => ({ fn: f, d })) };
}
const fidOf = en => S.cd.conf[en.fn] || en.fid;
function confirmFeature(fns) {
  const ens = fns.map(f => ENTRIES.find(x => x.fn === f));
  const name = (S.cd.names[fns[0]] ?? ens[0].guess).trim(); if (!name) { toast('機能名を入力してください。'); return; }
  const id = `F2611_${String(D.FEATURES.length + 1).padStart(3, '0')}`;
  D.FEATURES.push({ id, name, doc: '未確認', origin: '逆解析', entry: fns.join(' + '), drift: 0 });
  fns.forEach(f => S.cd.conf[f] = id); S.cd.chk.clear();
  toast(`機能 <b>${id}</b>「${e(name)}」を確定して附番しました（入口 ${fns.length} 件）。以後 ID は変わりません。`);
}

// ---------- 画面: 変更要求 ----------
function vCR() {
  const cr = CR(S.crId), cp = completion(cr);
  const steps = ['起票', '洗い出し中', '対応中', '完了'];
  const idx = steps.indexOf(cr.status);
  const tabs = [['items', `開発アイテム（${cr.items.length}）`], ['screen', `洗い出し結果（${cr.screening.length}）`], ['qa', `協議（${cr.qs.length}）`]];
  let body = '';
  if (S.crTab === 'items') {
    body = cr.items.length ? `<div class="tbl-wrap"><table class="tbl"><thead><tr><th>ID</th><th>種類</th><th>内容</th><th>機能</th><th>状態</th><th>止めている協議</th><th>根拠・確認</th><th></th></tr></thead><tbody>${cr.items.map(it => `
      <tr class="click ${it.status === '対象外' ? 'dim' : ''}" data-act="open" data-id="${it.id}">
        <td>${idl(it.id)}</td><td><span class="badge kind">${e(it.kind)}</span></td><td>${e(it.summary)}${it.status === '対象外' ? `<div class="sm muted">理由: ${e(it.reason)}</div>` : ''}${it.drift ? `<div class="sm" style="color:var(--warn)">ハッシュずれ ${e(it.drift.from)} → ${e(it.drift.to)}</div>` : ''}</td>
        <td>${it.f ? idl(it.f) : '<span class="muted">—</span>'}</td><td>${pill(it.status)}</td>
        <td>${it.waiting.map(w => idl(w) + (isOpenQ(Q(w)) ? ` <span class="sm muted">${qAge(Q(w))}日</span>` : '')).join('<br>') || (it.decidedBy ? `<span class="sm muted">採用: </span>${idl(it.decidedBy)}` : '<span class="muted">—</span>')}</td>
        <td class="sm">${e(it.verified ? '確認: ' + it.verified : it.ev || '')}</td>
        <td>${advBtn(it)}</td></tr>`).join('')}</tbody></table></div>`
      : `<div class="note">開発アイテムはまだありません。<button class="btn primary sm" data-act="nav" data-v="triage">洗い出しの振り分けへ</button></div>`;
  } else if (S.crTab === 'screen') {
    body = cr.id === 'C2611_002' ? `<div class="note">この変更要求の洗い出しは「振り分け」画面で行います。<button class="btn sm" data-act="nav" data-v="triage">振り分けを開く</button>（${cr.screening.filter(s => s.d).length} / ${CANDS.length} 件）</div>` : '' +
      `<table class="tbl"><thead><tr><th>候補</th><th>判定</th><th>なぜ候補か</th><th>理由・附番</th></tr></thead><tbody>${cr.screening.map(s => `<tr><td>${idl(s.t)}</td><td>${pill(s.d === '対象' ? '確認済み' : s.d === '対象外' ? '対象外' : '要確認').replace(/確認済み|要確認|対象外/, s.d)}</td><td>${e(s.why)}</td><td>${s.d === '対象' ? idl(s.item) : e(s.reason || '')}</td></tr>`).join('')}</tbody></table>`;
  } else {
    body = cr.qs.length ? `<table class="tbl"><thead><tr><th>ID</th><th>題名</th><th>状態</th><th>相手</th><th>経過</th></tr></thead><tbody>${cr.qs.map(Q).map(q => `<tr class="click" data-act="open" data-id="${q.id}"><td>${idl(q.id)}</td><td>${e(q.title)}</td><td>${pill(q.status)}</td><td>${e(q.who)}</td><td>${isOpenQ(q) ? qAge(q) + ' 日' : '—'}</td></tr>`).join('')}</tbody></table>` : '<div class="muted">関係する協議事項はありません。</div>';
  }
  const simItems = ITEMS().filter(x => x.item.anchor);
  return `
  <div class="row" style="justify-content:space-between"><h1>変更要求</h1>
    <div class="seg" role="group" aria-label="変更要求の切り替え">${D.CRS.map(c => `<button aria-pressed="${c.id === S.crId}" data-act="crsel" data-id="${c.id}">${c.id}</button>`).join('')}</div></div>
  <p class="lead">機能拡張 1 件ごとに、開発アイテムの状態・協議・洗い出し結果をまとめて追い、完了判定を満たしたら閉じる。</p>
  <div class="card">
    <div class="row"><span class="id" style="font-size:1.1em">${cr.id}</span><b style="font-size:1.1em">${e(cr.title)}</b>${cr.ext.map(x => `<span class="badge">${e(x)}</span>`).join('')}</div>
    <div class="stepper" aria-label="状態">${steps.map((s, i) => `<span class="s ${i < idx ? 'past' : i === idx ? 'now' : ''}">${i < idx ? '✔ ' : ''}${s}</span>`).join('')}</div>
    <div class="sm muted">起点: ${cr.starts.map(e).join(' / ')}</div>
  </div>
  <div class="card"><h2>完了判定</h2>
    <div class="verdict ${cp.ok ? 'ok' : 'ng'}">${cp.ok ? '✔ 完了できます' : `✖ 完了できません（未了 ${cp.list.filter(x => !x.ok).length} 項目）`}</div>
    <ul class="chk">${cp.list.map(x => `<li><span class="mk ${x.ok ? 'okm' : 'ngm'}">${x.ok ? '✔' : '✖'}</span><span>${e(x.text)}${!x.ok && x.ids.length ? `<div class="sm idlist">${x.ids.map(idl).join('')}</div>` : ''}</span></li>`).join('')}</ul>
    <div class="row" style="margin-top:8px"><button class="btn primary" ${cp.ok ? '' : 'disabled'} data-act="close-cr">完了にする</button><button class="btn" data-act="force-cr" ${cp.ok ? 'disabled' : ''} title="判定を満たさないまま閉じる。理由が必須で、台帳に「強制」と記録される">強制して閉じる…</button></div>
  </div>
  <div class="card" style="padding-top:8px"><div class="seg" role="tablist" style="margin-bottom:10px">${tabs.map(([k, l]) => `<button role="tab" aria-pressed="${S.crTab === k}" data-act="crtab" data-k="${k}">${l}</button>`).join('')}</div>${body}</div>
  <details class="sim" ${S.simOpen ? 'open' : ''}><summary>モック用の操作（実際の動きを試す）</summary>
    <div class="row" style="margin-top:8px"><span>ソースが変わったことにする：</span>
      <select data-bind="sim.item">${simItems.map(x => `<option value="${x.item.id}" ${S.sim.item === x.item.id ? 'selected' : ''}>${x.item.id} ${e(x.item.summary)}</option>`).join('')}</select>
      <button class="btn" data-act="sim-drift">ハッシュをずらす</button><span class="sm muted">→ 「要確認」になり、完了判定と検査に反映される</span></div></details>
  <div class="hint">操作: 行をクリックで詳細。状態は右端のボタンで 1 段ずつ進める（協議待ちは進められず、協議事項を決定すると解除される → 「未決一覧」で試せる）。</div>`;
}
function advBtn(it) {
  const m = { 未着手: '実装済みにする', 実装済み: 'テスト済みにする', テスト済み: '確認済みにする', 要確認: '確認し直した', 協議待ち: '待ち中' };
  if (!m[it.status]) return '';
  return `<button class="btn sm" data-act="advance" data-id="${it.id}" data-stop="1" ${it.status === '協議待ち' ? 'title="協議事項を決定すると解除されます"' : ''}>${m[it.status]}</button>`;
}

// ---------- 画面: 振り分け ----------
function vTriage() {
  const cr = CR2(), vis = triVisible();
  if (S.tri.sel >= vis.length) S.tri.sel = Math.max(0, vis.length - 1);
  const cur = vis[S.tri.sel];
  const cnt = d => CANDS.filter(c => decOf(c.k) === d).length, undec = CANDS.filter(c => !decOf(c.k)).length;
  const row = c => {
    const i = vis.indexOf(c), d = decOf(c.k), s = sc(c.k), pend = S.tri.pend && S.tri.pend.k === c.k;
    return `<tr class="click ${i === S.tri.sel ? 'sel' : ''}" data-act="trisel" data-k="${c.k}" id="row-${c.k}">
      <td><input type="checkbox" aria-label="選択" data-act="trichk" data-k="${c.k}" ${S.tri.chk.has(c.k) ? 'checked' : ''}></td>
      <td class="num">${c.d}</td>
      <td><span class="badge kind">${e(c.kind)}</span> <b>${e(c.name)}</b>${c.hub ? ` <span class="badge tag-hub" title="${e(c.hub)}">共有</span>` : ''}${s?.item ? ` <span class="id sm">→ ${s.item}</span>` : ''}</td>
      <td class="sm">${e(c.why)}</td><td>${badgeCert(c.cert)}</td>
      <td class="nw">${decBtns(c.k, d)}${d === '対象外' && s.reason ? `<div class="sm muted">理由: ${e(s.reason)}</div>` : ''}</td></tr>
      ${pend ? `<tr class="sel"><td></td><td colspan="5"><div class="row"><b>対象外の理由（必須・1 行）</b><input type="text" id="reason" style="flex:1;min-width:200px" placeholder="例: 表示だけの変更で、この機能の処理には影響しない" data-bind="tri.reason" autocomplete="off"><button class="btn primary sm" data-act="reason-ok">決定 <span class="kbd">Enter</span></button><button class="btn sm" data-act="reason-cancel">やめる <span class="kbd">Esc</span></button></div>${S.tri.err ? `<div class="sm" style="color:var(--bad)">${e(S.tri.err)}</div>` : ''}</td></tr>` : ''}`;
  };
  const w = n => `${(n / CANDS.length) * 100}%`;
  return `
  <div class="row" style="justify-content:space-between"><h1>洗い出しの振り分け</h1><div class="row"><button class="btn" data-act="tri-undo" ${S.tri.undo.length ? '' : 'disabled'}>取り消し <span class="kbd">u</span></button></div></div>
  <p class="lead"><span class="id">${cr.id}</span> ${e(cr.title)}　起点: ${cr.starts.map(e).join(' / ')}。候補を「対象・対象外・要調査」に振り分ける。<b>対象外には理由が必須</b>。</p>
  <div class="card">
    <div class="row"><div class="bar" style="flex:1;min-width:200px" aria-label="進み具合"><i class="y" style="width:${w(cnt('対象'))}"></i><i class="n" style="width:${w(cnt('対象外'))}"></i><i class="c" style="width:${w(cnt('要調査'))}"></i></div>
      <b>${CANDS.length - undec} / ${CANDS.length} 件 振り分け済み</b></div>
    <div class="row sm" style="margin-top:4px"><span style="color:var(--ok)">対象 ${cnt('対象')}</span><span class="muted">対象外 ${cnt('対象外')}</span><span style="color:var(--warn)">要調査 ${cnt('要調査')}</span><span>未判定 ${undec}</span>${cnt('対象') ? `<span class="muted">→ 開発アイテム ${cr.items.length} 件を附番（${cr.items.map(i => i.id.slice(-2)).join(', ')}）</span>` : ''}</div>
  </div>
  <div class="row" style="margin:10px 0">
    <span class="sm muted">表示する距離:</span>
    <div class="seg" role="group">${[1, 2, 3, 4].map(n => `<button aria-pressed="${S.tri.dist === n}" data-act="tridist" data-n="${n}">${n === 4 ? 'すべて' : '〜' + n}</button>`).join('')}</div>
    <span class="sm muted">判定:</span>
    <div class="seg" role="group">${['all', '未判定', '対象', '対象外', '要調査'].map(k => `<button aria-pressed="${S.tri.dec === k}" data-act="tridec" data-k="${k}">${k === 'all' ? 'すべて' : k}</button>`).join('')}</div>
    <span class="spacer"></span>
    ${S.tri.chk.size ? `<span class="sm">選択 ${S.tri.chk.size} 件を一括:</span><div class="dec"><button data-act="tribulk" data-d="対象">対象</button><button data-act="tribulk" data-d="対象外">対象外…</button><button data-act="tribulk" data-d="要調査">要調査</button></div>` : '<span class="sm muted">Space で複数選択 → 一括</span>'}
  </div>
  <div class="grid2"><div class="tbl-wrap"><table class="tbl"><thead><tr><th></th><th>距離</th><th>候補</th><th>なぜ候補か</th><th>確実度</th><th>判定</th></tr></thead><tbody>${vis.map(row).join('') || '<tr><td colspan="6" class="muted">該当する候補はありません</td></tr>'}</tbody></table></div>
  ${cur ? triDetail(cur) : ''}</div>
  <div class="hint"><span class="kbd">j</span>/<span class="kbd">k</span> または <span class="kbd">↑</span><span class="kbd">↓</span> 移動　<span class="kbd">1</span> 対象　<span class="kbd">2</span> 対象外（理由入力）　<span class="kbd">3</span> 要調査　<span class="kbd">Space</span> 選択　<span class="kbd">a</span> 表示中を全選択　<span class="kbd">u</span> 取り消し　<span class="kbd">Enter</span> 詳細</div>`;
}
function decBtns(k, d) {
  return `<span class="dec" role="group" aria-label="判定"><button class="${d === '対象' ? 'on-yes' : ''}" data-act="tridecide" data-k="${k}" data-d="対象" data-stop="1"><span class="k">1</span>対象</button><button class="${d === '対象外' ? 'on-no' : ''}" data-act="tridecide" data-k="${k}" data-d="対象外" data-stop="1"><span class="k">2</span>対象外</button><button class="${d === '要調査' ? 'on-chk' : ''}" data-act="tridecide" data-k="${k}" data-d="要調査" data-stop="1"><span class="k">3</span>要調査</button></span>`;
}
function triDetail(c) {
  const d = decOf(c.k), s = sc(c.k);
  return `<aside class="card" style="position:sticky;top:0"><h2>${e(c.name)}</h2>
    <div class="row sm"><span class="badge kind">${e(c.kind)}</span>${badgeCert(c.cert)}<span class="muted">距離 ${c.d}</span></div>
    <h2 style="margin-top:12px;font-size:.95rem">なぜ候補か（たどった道）</h2>
    <div class="diff">${c.chain.map((x, i) => `<div>${i ? '&nbsp;&nbsp;'.repeat(i) + '└ ' : ''}${e(x)}</div>`).join('')}</div>
    ${c.cert === '推定' ? '<div class="note" style="border-color:var(--infer);background:var(--infer-soft)">静的に追えないつながり（<b>推定</b>）。見落としを避けるため候補には出すが、根拠が弱い。</div>' : ''}
    ${c.hub ? `<div class="note warn">${e(c.hub)}。候補が膨らむ原因になりやすい。多くは「対象外（共有ヘルパー）」でよい。</div>` : ''}
    <dl class="dl"><dt>記号</dt><dd class="mono sm" style="word-break:break-all">${e(c.sym)}</dd><dt>ファイル</dt><dd class="mono sm" style="word-break:break-all">${e(c.file)}</dd>${c.note ? `<dt>メモ</dt><dd>${e(c.note)}</dd>` : ''}<dt>判定</dt><dd>${d ? pill(d === '対象' ? '確認済み' : d === '対象外' ? '対象外' : '要確認').replace(/確認済み|要確認|対象外/, d) : '<span class="muted">未判定</span>'}${s?.item ? ` → ${idl(s.item)}` : ''}</dd></dl>
    ${decBtns(c.k, d)}</aside>`;
}

// ---------- 画面: 機能候補 ----------
function vCand() {
  const hubs = Object.entries(INDEG).filter(([f, c]) => c >= 3).sort((a, b) => b[1] - a[1]).slice(0, 8);
  return `
  <h1>機能候補の確定</h1>
  <p class="lead">入口から届く処理のまとまりを「機能候補」にして、名前を付けて確定すると機能 ID（F）が付く。<b>下書きまでが自動、確定は人</b>。</p>
  <div class="note warn">モックは小さな合成グラフ（${Object.keys(CALLS).length} 関数）。実際の FocusCoach では入口から届く範囲が最大で全体の約 1/3〜1/2（165〜207 / 456）になった（U-04-3）。下の 2 つのつまみで、<b>候補の大きさがどう変わるか</b>を確かめる。</div>
  <div class="card" id="cd-rules"><div class="row"><b>到達範囲の規則</b>
    <label class="row">距離の上限 <input type="range" min="0" max="6" value="${S.cd.depth}" data-bind="cd.depth" style="width:120px"><b id="cd-depth-l" style="min-width:3.2em">${S.cd.depth || '無制限'}</b></label>
    <label class="row">共有関数の除外 <input type="range" min="0" max="12" value="${S.cd.hub}" data-bind="cd.hub" style="width:120px"><b id="cd-hub-l" style="min-width:8em">${S.cd.hub ? `被呼び出し ${S.cd.hub} 以上` : '除外しない'}</b></label>
    <button class="btn sm" data-act="cd-reset">規則をリセット</button></div>
    <div class="sm muted" style="margin-top:4px">被呼び出しの多い関数: ${hubs.map(([f, c]) => `<span class="badge tag-hub">${e(f)} ×${c}</span>`).join(' ')}</div></div>
  <div id="cd-main" style="margin-top:12px">${candMain()}</div>
  <div class="hint">人の判断は台帳の <code>scope.include / exclude</code> に残り、再解析しても上書きされない。</div>`;
}
function candMain() {
  const en = ENTRIES.find(x => x.fn === S.cd.sel) || ENTRIES[0];
  const r = reach(en.fn, S.cd.depth, S.cd.hub, S.cd.excl);
  const total = Object.keys(CALLS).length, n = r.members.length;
  const band = n <= 12 ? ['ok', '振り分けやすい大きさ'] : n <= 20 ? ['', '大きめ。結合・分割を検討'] : ['big', '大きすぎる。共有関数の除外か距離の上限を'];
  const fid = fidOf(en);
  const sizeOf = x => reach(x.fn, S.cd.depth, S.cd.hub, S.cd.excl).members.length;
  const nm = S.cd.names[en.fn] ?? en.guess;
  return `
  <div class="grid2">
    <div class="tbl-wrap"><table class="tbl"><thead><tr><th></th><th>入口</th><th>種別</th><th>大きさ</th><th>状態</th></tr></thead><tbody>${ENTRIES.map(x => {
      const sz = sizeOf(x), f2 = fidOf(x);
      return `<tr class="click ${x.fn === en.fn ? 'sel' : ''}" data-act="cdsel" data-fn="${x.fn}"><td><input type="checkbox" aria-label="結合する" data-act="cdchk" data-fn="${x.fn}" ${S.cd.chk.has(x.fn) ? 'checked' : ''} ${f2 ? 'disabled' : ''}></td>
      <td><b>${e(x.fn)}</b><div class="sm muted">${e(x.guess)}</div></td><td><span class="badge kind">${e(x.kind)}</span> ${badgeCert(x.cert)}</td>
      <td style="min-width:120px"><div class="row" style="flex-wrap:nowrap"><div class="meter ${sz > 20 ? 'big' : sz <= 12 ? 'ok' : ''}" style="flex:1"><i style="width:${Math.min(100, sz / total * 100 * 1.6)}%"></i></div><b class="num" style="min-width:2em;text-align:right">${sz}</b></div></td>
      <td>${f2 ? `${idl(f2)} <span class="pill st-done"><span class="ic">✔</span>確定済み</span>` : '<span class="pill st-todo">未確定</span>'}</td></tr>`;
    }).join('')}</tbody></table>
    ${S.cd.chk.size >= 2 ? `<div class="row" style="margin-top:8px"><button class="btn primary" data-act="cd-merge">選んだ ${S.cd.chk.size} 件を 1 つの機能にまとめて確定</button><span class="sm muted">結合: 入口が複数でも 1 機能にできる</span></div>` : '<div class="sm muted" style="margin-top:6px">チェックを 2 つ以上入れると 1 つの機能にまとめられる（結合）。</div>'}</div>
    <aside class="card" style="position:sticky;top:0"><h2>${e(en.fn)}</h2>
      <div class="row sm"><span class="badge kind">${e(en.kind)}</span>${badgeCert(en.cert)}</div>
      <div class="verdict ${band[0] === 'ok' ? 'ok' : band[0] === 'big' ? 'ng' : ''}" style="margin-top:8px;${band[0] === '' ? 'background:var(--warn-soft);color:var(--warn)' : ''}">届く関数 ${n} 件（全体 ${total}）— ${band[1]}</div>
      ${fid ? `<div class="note">機能 ${idl(fid)} として確定済みです。</div>` : `
      <label class="sm muted" for="fname">機能名（人が付ける）</label>
      <input type="text" id="fname" style="width:100%" value="${e(nm)}" data-bind="cd.name" autocomplete="off">
      <div class="row" style="margin-top:8px"><button class="btn primary" data-act="cd-confirm">確定して附番</button><span class="sm muted">次の ID: F2611_${String(D.FEATURES.length + 1).padStart(3, '0')}</span></div>`}
      <h2 style="margin-top:14px;font-size:.95rem">この機能に含まれる関数</h2>
      <div style="max-height:260px;overflow:auto"><table class="tbl"><tbody>${r.members.map(m => `<tr><td class="num sm muted" style="width:2em">${m.d}</td><td class="mono sm">${e(m.fn)}${INDEG[m.fn] >= 3 && m.d ? ` <span class="badge tag-hub">×${INDEG[m.fn]}</span>` : ''}</td><td class="num">${m.d ? `<button class="btn sm" data-act="cd-excl" data-fn="${m.fn}" title="この関数を機能から外す（exclude）">外す</button>` : ''}</td></tr>`).join('')}</tbody></table></div>
      ${r.cut.length ? `<h2 style="margin-top:12px;font-size:.95rem">除外された共有関数（${r.cut.length}）</h2><div class="sm">${r.cut.map(m => `<span class="badge ${S.cd.excl.has(m.fn) ? '' : 'tag-hub'}">${e(m.fn)}${S.cd.excl.has(m.fn) ? `<a style="cursor:pointer" data-act="cd-incl" data-fn="${m.fn}" title="戻す"> ↩</a>` : ''}</span>`).join(' ')}</div>` : ''}
    </aside></div>`;
}

// ---------- 画面: 対応表 ----------
function matrixCells(r) {
  const n = r.ts.length;
  const impl = r.f.drift ? ['ng', `⚠ ずれ ${r.f.drift}`] : ['ok', '✔ 一致'];
  const insp = n === 0 ? ['ng', '✖ なし'] : r.ex.length < n ? ['part', `${n} 件 / 既存 ${r.ex.length}`] : ['ok', `✔ ${n} 件`];
  const res = r.ex.length === 0 ? ['none', '— 未連携'] : r.fail ? ['ng', `✖ 不合格 ${r.fail}`] : r.notRun ? ['part', `○ 未実施 ${r.notRun}`] : ['ok', `✔ 合格 ${r.pass}`];
  const ver = n === 0 ? ['none', '—'] : r.ver === 0 ? ['none', `0 / ${n}`] : r.ver < n ? ['part', `${r.ver} / ${n}`] : ['ok', `✔ ${r.ver} / ${n}`];
  const q = r.oq.length ? ['ng', `⚖ 未決 ${r.oq.length}`] : ['ok', '✔ なし'];
  return [impl, insp, res, ver, q];
 }

function vMatrix() {
  const rows = D.FEATURES.map(featureRow);
  const crItems = new Set(CR(S.crId).items.map(i => i.f));
  const cells = matrixCells;
  const data = rows.map(r => ({ r, c: cells(r) })).filter(x => !S.mx.gaps || x.c.some(c => c[0] === 'ng' || c[0] === 'part'));
  const gapN = rows.filter(r => cells(r).some(c => c[0] === 'ng' || c[0] === 'part')).length;
  return `
  <div class="row" style="justify-content:space-between"><h1>対応表</h1><label class="switch"><input type="checkbox" data-bind="mx.gaps" ${S.mx.gaps ? 'checked' : ''}><span>抜けのある機能だけ（${gapN} / ${rows.length}）</span></label></div>
  <p class="lead">機能 ×（実装・検査事項・テスト結果・人の確認・協議）。<b>「テストがある」と「確かめた」は別の列</b>。セルをクリックで詳細。</p>
  <div class="tbl-wrap"><table class="tbl"><thead><tr><th>機能</th><th>実装（anchor）</th><th>検査事項</th><th>テスト結果</th><th>人の確認</th><th>協議</th><th>変更要求</th></tr></thead><tbody>${data.map(({ r, c }) => `
    <tr class="${crItems.has(r.f.id) ? 'hl' : ''}"><td><a class="id" data-act="open" data-id="${r.f.id}">${r.f.id}</a><div>${e(r.f.name)}</div><div class="sm muted">文書: ${e(r.f.doc)}</div></td>
    ${c.map(([k, t]) => `<td><button class="cell ${k}" data-act="open" data-id="${r.f.id}">${e(t)}</button></td>`).join('')}
    <td class="sm">${r.items.length ? `${idl(r.items[0].cr.id)}<br>アイテム ${r.items.length}（未了 ${r.items.filter(x => !['確認済み', '対象外'].includes(x.item.status)).length}）` : '<span class="muted">—</span>'}</td></tr>`).join('')}</tbody></table></div>
  <div class="legend sm" style="margin-top:10px"><span class="cell ok" style="display:inline-block;width:auto;min-width:0">✔ 満たしている</span><span class="cell part" style="display:inline-block;width:auto;min-width:0">一部</span><span class="cell ng" style="display:inline-block;width:auto;min-width:0">✖ 抜け・不合格</span><span class="cell none" style="display:inline-block;width:auto;min-width:0">— 未連携</span><span class="muted">青い帯 = 表示中の変更要求 ${S.crId} に関係する機能</span></div>
  <div class="hint">色だけに頼らず、記号と文字を併記している。</div>`;
}

// ---------- 画面: 関係図 ----------
function vGraph() {
  const fs = D.FEATURES, X1 = 96, X2 = 640, FW = 270, DW = 230;
  const fy = i => 34 + i * 66, dy = i => 40 + i * 78;
  const dn = DATA_NODES.filter(d => S.gr.kinds.has(d.kind));
  const pos = {}; fs.forEach((f, i) => pos[f.id] = { x: X1, y: fy(i), w: FW, h: 42 }); dn.forEach((d, i) => pos[d.id] = { x: X2, y: dy(i), w: DW, h: 38 });
  const edges = EDGES.filter(([a, b, , c]) => pos[a] && pos[b] && (S.gr.infer || c !== '推定') && (S.gr.fns || !b.startsWith('F')));
  const foc = S.gr.focus; const near = new Set(foc ? [foc] : []); if (foc) edges.forEach(([a, b]) => { if (a === foc || b === foc) { near.add(a); near.add(b); } });
  const H = Math.max(fy(fs.length), dy(dn.length)) + 20;
  const path = ([a, b, t, c], i) => {
    const A = pos[a], B = pos[b];
    if (b.startsWith('F')) { const y1 = A.y + 21, y2 = B.y + 21, off = 38 + (i % 3) * 8; return { d: `M ${A.x} ${y1} C ${A.x - off} ${y1}, ${A.x - off} ${y2}, ${B.x} ${y2}`, lx: A.x - off + 2, ly: (y1 + y2) / 2 }; }
    const read = t === '読む', sx = read ? B.x : A.x + A.w, sy = read ? B.y + B.h / 2 : A.y + 21, ex = read ? A.x + A.w : B.x, ey = read ? A.y + 21 : B.y + B.h / 2;
    const m = (sx + ex) / 2; return { d: `M ${sx} ${sy} C ${m} ${sy}, ${m} ${ey}, ${ex} ${ey}`, lx: m, ly: (sy + ey) / 2 };
  };
  const svg = `<svg viewBox="0 0 920 ${H}" role="img" aria-label="機能とデータの関係図">
    <defs><marker id="ar" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0 L10 5 L0 10 z" fill="var(--muted)"/></marker>
    <marker id="ar2" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto-start-reverse"><path d="M0 0 L10 5 L0 10 z" fill="var(--infer)"/></marker></defs>
    <text x="${X1}" y="18" class="gl">機能（F）</text><text x="${X2}" y="18" class="gl">データ</text>
    ${edges.map((ed, i) => { const p = path(ed, i), [a, b, t, c] = ed, dim = foc && !(a === foc || b === foc);
      return `<g class="${dim ? 'dimmed' : ''}"><path d="${p.d}" class="ge ${c === '推定' ? 'infer' : c === '確認済み' ? 'confirmed' : ''} ${t === '書く' ? 'write' : ''}" ${t === 'データ共有' ? '' : `marker-end="url(#${c === '推定' ? 'ar2' : 'ar'})"`}/><text x="${p.lx}" y="${p.ly - 3}" class="gl" text-anchor="middle">${t}${c === '推定' ? '？' : ''}</text></g>`; }).join('')}
    ${fs.map(f => `<g class="gn f ${foc === f.id ? 'focus' : ''} ${foc && !near.has(f.id) ? 'dimmed' : ''}" data-act="gfocus" data-id="${f.id}" tabindex="0"><rect x="${pos[f.id].x}" y="${pos[f.id].y}" width="${FW}" height="42" rx="6"/><text x="${pos[f.id].x + 10}" y="${pos[f.id].y + 17}">${e(f.name.length > 19 ? f.name.slice(0, 19) + '…' : f.name)}</text><text class="sub" x="${pos[f.id].x + 10}" y="${pos[f.id].y + 33}">${f.id}</text></g>`).join('')}
    ${dn.map(d => `<g class="gn d ${foc === d.id ? 'focus' : ''} ${foc && !near.has(d.id) ? 'dimmed' : ''}" data-act="gfocus" data-id="${d.id}" tabindex="0"><rect x="${pos[d.id].x}" y="${pos[d.id].y}" width="${DW}" height="38"/><text x="${pos[d.id].x + 12}" y="${pos[d.id].y + 16}">${e(d.name)}</text><text class="sub" x="${pos[d.id].x + 12}" y="${pos[d.id].y + 31}">${e(d.kind)}</text></g>`).join('')}</svg>`;
  return `
  <h1>関係図</h1>
  <p class="lead">機能 ↔ データ（読む・書く）、機能 ↔ 機能（呼び出し・データ共有）。ノードをクリックで関連だけを強調。<b>推定</b>のつながりは<b>紫の破線＋「？」</b>で区別する。</p>
  <div class="card"><div class="row">
    <label class="switch"><input type="checkbox" data-bind="gr.infer" ${S.gr.infer ? 'checked' : ''}><span>推定のつながりを表示</span></label>
    <label class="switch"><input type="checkbox" data-bind="gr.fns" ${S.gr.fns ? 'checked' : ''}><span>機能どうしのつながり</span></label>
    <span class="sm muted">データの種類:</span>${[...new Set(DATA_NODES.map(d => d.kind))].map(k => `<label class="row sm"><input type="checkbox" data-act="gkind" data-k="${k}" ${S.gr.kinds.has(k) ? 'checked' : ''}>${e(k)}</label>`).join('')}
    ${foc ? '<button class="btn sm" data-act="gfocus" data-id="">強調を解除</button>' : ''}</div></div>
  <div class="gwrap" style="margin-top:10px">${svg}</div>
  <div class="legend sm" style="margin-top:10px"><span><svg><line x1="0" y1="5" x2="44" y2="5" stroke="var(--muted)" stroke-width="2"/></svg> 確実</span><span><svg><line x1="0" y1="5" x2="44" y2="5" stroke="var(--ok)" stroke-width="2.4"/></svg> 確認済み（人が確かめた）</span><span><svg><line x1="0" y1="5" x2="44" y2="5" stroke="var(--infer)" stroke-width="1.6" stroke-dasharray="5 4"/></svg> 推定</span><span class="muted">矢印: 書く = 機能→データ / 読む = データ→機能</span></div>
  ${foc ? graphInfo(foc, edges) : '<div class="sm muted" style="margin-top:10px">ノードをクリックすると、つながりを強調して下に詳細を出す。</div>'}
  <div class="note" style="margin-top:10px">図は手書きの簡易描画。実装候補の Cytoscape.js + ELK での自動配置・大量ノードの見え方は、別の試作で比べる（plan.md の [仮案-03]）。</div>`;
}

function graphInfo(foc, edges) {
  const f = F(foc), dn = DATA_NODES.find(d => d.id === foc);
  const lines = edges.filter(([a, b]) => a === foc || b === foc).map(([a, b, t, c]) => {
    const other = a === foc ? b : a, nm = F(other)?.name || DATA_NODES.find(d => d.id === other)?.name || other;
    const dir = a === foc ? `${t} →` : `← ${t}`;
    return `<tr><td class="sm muted" style="width:6.5em">${dir}</td><td>${F(other) ? idl(other) + ' ' : ''}${e(nm)}</td><td>${badgeCert(c === '推定' ? '推定' : '確実')}${c === '確認済み' ? ' <span class="badge sure">人が確認</span>' : ''}</td></tr>`; });
  return `<div class="card" style="margin-top:10px"><div class="row" style="justify-content:space-between"><h2 style="margin:0">${f ? idl(f.id) + ' ' + e(f.name) : e(dn.name) + ' <span class="badge kind">' + e(dn.kind) + '</span>'}</h2><button class="btn sm" data-act="open" data-id="${foc}">詳細を開く</button></div>
    <table class="tbl"><tbody>${lines.join('') || '<tr><td class="muted">表示中のつながりはありません</td></tr>'}</tbody></table></div>`;
}

// ---------- 画面: 未決一覧 ----------
function vQA() {
  const f = S.qa.filter;
  const open = D.QS.filter(isOpenQ);
  const list = D.QS.filter(q => f === 'open' ? isOpenQ(q) : f === 'hold' ? q.status === '保留' : f === 'closed' ? !isOpenQ(q) && q.status !== '保留' : true).sort((a, b) => qAge(b) - qAge(a));
  const stale = S.qa.stale;
  const c = s => D.QS.filter(q => q.status === s).length;
  const rows = list.map(q => {
    const b = blockedBy(q), age = qAge(q), op = S.qa.open === q.id;
    return `<tr class="click ${op ? 'sel' : ''}" data-act="qaopen" data-id="${q.id}"><td>${idl(q.id)}</td>
      <td>${q.parent ? `<span class="sm muted">↳ ${q.parent} から派生</span><br>` : ''}${e(q.title)}</td><td>${pill(q.status)}</td><td>${e(q.who)}</td>
      <td class="num">${isOpenQ(q) ? `<span style="${age >= stale ? 'color:var(--warn);font-weight:700' : ''}">${age >= stale ? '⚠ ' : ''}${age} 日</span>` : q.status === '保留' ? `<span class="sm muted">〜${q.until}</span>` : '<span class="muted">—</span>'}</td>
      <td>${b.map(x => `${idl(x.item.id)}`).join(' ') || '<span class="muted">—</span>'}</td><td>${q.refs.map(idl).join(' ')}</td></tr>
      ${op ? `<tr class="sel"><td></td><td colspan="6">${qaDetail(q)}</td></tr>` : ''}`;
  }).join('');
  return `
  <h1>未決一覧</h1>
  <p class="lead">未回答と「案提示・決定待ち」を<b>分けて数える</b>。どの開発アイテムを止めているかと、経過日数を見る。行をクリックで案の比較と決定。</p>
  <div class="row" style="margin-bottom:10px">
    <div class="card" style="min-width:150px"><div class="sm muted">未回答</div><div style="font-size:1.6rem;font-weight:700;color:var(--bad)">${c('未回答')}</div></div>
    <div class="card" style="min-width:150px;margin:0"><div class="sm muted">案提示・決定待ち</div><div style="font-size:1.6rem;font-weight:700;color:var(--warn)">${c('案提示・決定待ち')}</div></div>
    <div class="card" style="min-width:150px;margin:0"><div class="sm muted">保留（別に数える）</div><div style="font-size:1.6rem;font-weight:700;color:var(--muted)">${c('保留')}</div></div>
    <div class="card" style="min-width:150px;margin:0"><div class="sm muted">止まっているアイテム</div><div style="font-size:1.6rem;font-weight:700">${ITEMS().filter(x => x.item.status === '協議待ち').length}</div></div>
  </div>
  <div class="row" style="margin-bottom:8px"><div class="seg" role="group">${[['open', `未決（${open.length}）`], ['hold', '保留'], ['closed', '決定・回答済み・取り下げ'], ['all', 'すべて']].map(([k, l]) => `<button aria-pressed="${f === k}" data-act="qafilter" data-k="${k}">${l}</button>`).join('')}</div>
    <label class="row sm">⚠ にする経過日数 <input type="text" inputmode="numeric" style="width:3.2em;text-align:right" value="${stale}" data-bind="qa.stale"> 日以上（U-04-4 の既定値を探る）</label></div>
  <div class="tbl-wrap"><table class="tbl"><thead><tr><th>ID</th><th>題名</th><th>状態</th><th>相手</th><th>経過</th><th>止めているアイテム</th><th>関連</th></tr></thead><tbody>${rows || '<tr><td colspan="7" class="muted">該当なし</td></tr>'}</tbody></table></div>`;
}
function qaDetail(q) {
  const b = blockedBy(q);
  let h = `<div class="sm muted">出典: ${e(q.src)}</div>`;
  if (q.alts.length) {
    h += `<div class="alts">${q.alts.map(a => `<div class="alt ${a.outcome === '採用' ? 'adopt' : a.outcome === '不採用' ? 'rej' : ''}"><h4><span class="id">${a.id.slice(-1)}</span> ${e(a.summary)} ${a.outcome === '採用' ? '<span class="pill st-done"><span class="ic">✔</span>採用</span>' : a.outcome === '不採用' ? '<span class="pill st-skip">不採用</span>' : ''}</h4>
      <div class="pro sm">＋ ${e(a.pros)}</div><div class="con sm">− ${e(a.cons)}</div>${a.why ? `<div class="sm muted">理由: ${e(a.why)}</div>` : ''}
      ${q.status === '案提示・決定待ち' ? `<button class="btn primary sm" style="margin-top:6px" data-act="qadecide" data-q="${q.id}" data-a="${a.id}" data-stop="1">この案で決定</button>` : ''}</div>`).join('')}</div>`;
    if (q.status === '案提示・決定待ち' && b.length) h += `<div class="note warn" style="margin-top:8px">決定すると、止まっている <b>${b.map(x => x.item.id).join(', ')}</b> の「協議待ち」が解除され「未着手」になります。</div>`;
  } else if (q.status === '未回答') {
    h += `<div class="note" style="margin-top:8px">まだ回答がありません。${q.pendingAlts ? `<button class="btn sm" data-act="qaanswer" data-q="${q.id}" data-stop="1">回答（案 ${q.pendingAlts.length} 件）が届いたことにする</button>` : ''}</div>`;
  } else if (q.status === '保留') h += `<div class="note">${e(q.until)} に改めて決める。</div>`;
  if (b.length) h += `<div class="sm" style="margin-top:6px">止めているアイテム: ${b.map(x => `${idl(x.item.id)} ${e(x.item.summary)}`).join(' / ')}</div>`;
  return h;
}

// ---------- 画面: Q&A 取り込み ----------
const FIELDS = ['No', '日付', '質問者', '質問', '回答者', '回答', '状態', '関連ID', '無視'];
function parseSheet() {
  const m = S.imp.map, ci = f => m.indexOf(f), warn = [], out = []; let q = 0, a = 0, dv = 0;
  SHEET.rows.forEach((r, ri) => {
    const no = String(r[ci('No')] ?? '').trim(); const row = ri + 4;
    if (/^\d+$/.test(no)) { q++; out.push({ kind: 'Q', no, row, text: r[ci('質問')], st: r[ci('状態')], rel: r[ci('関連ID')] }); }
    else if (/^\d+-\d+$/.test(no)) { dv++; out.push({ kind: '派生', no, row, text: r[ci('質問')], st: r[ci('状態')], rel: r[ci('関連ID')], parent: no.split('-')[0] }); }
    else if (/^\d+-[A-Z]$/.test(no)) {
      if (S.imp.style === 'branch') { a++; out.push({ kind: '案', no, row, text: r[ci('質問')], parent: no.split('-')[0] }); }
      else { q++; out.push({ kind: 'Q', no, row, text: r[ci('質問')], st: '', rel: '', odd: true }); warn.push(`行 ${row}: No「${no}」は英字の枝番。案の書き方が「枝番の行」でないため質問として読まれます（案が質問になる）`); }
    } else warn.push(`行 ${row}: No「${no}」を解釈できません`);
  });
  const sts = [...new Set(SHEET.rows.map(r => r[ci('状態')]).filter(Boolean))];
  sts.forEach(s => { if (!S.imp.states[s]) warn.push(`状態「${s}」が台帳の状態に割り当てられていません（未割り当ては「未回答」になる）`); });
  SHEET.rows.forEach((r, ri) => String(r[ci('関連ID')] || '').split(/[,、\s]+/).filter(Boolean).forEach(id => { if (!F(id)) warn.push(`行 ${ri + 4}: 関連 ID「${id}」は台帳にありません`); }));
  if (ci('No') < 0) warn.unshift('「No」列が割り当てられていません');
  return { out, warn, q, a, dv, sts };
}
function vImport() {
  const p = parseSheet();
  return `
  <h1>Q&A 表の取り込み</h1>
  <p class="lead">元の Excel は<b>読むだけ</b>。列の対応と案の書き方を設定して、台帳の Q・案に取り込む。実物の表の形はまだ分からないので、設定で変えられるようにしておく（D-13）。</p>
  <div class="grid2"><div>
    <div class="card"><h2>1. 列の対応 <span class="sm muted">（サンプル: FC_QA_sample.xlsx「Q&A」）</span></h2>
      <div class="tbl-wrap"><table class="tbl"><thead><tr><th></th>${SHEET.cols.map((c, i) => `<th>${c}<br><select data-bind="imp.map.${i}" aria-label="列 ${c} の項目">${FIELDS.map(f => `<option ${S.imp.map[i] === f ? 'selected' : ''}>${f}</option>`).join('')}</select></th>`).join('')}</tr></thead>
      <tbody>${SHEET.rows.map((r, ri) => `<tr><td class="muted sm">${ri + 4}</td>${r.map(c => `<td class="sm">${e(c)}</td>`).join('')}</tr>`).join('')}</tbody></table></div></div>
    <div class="card"><h2>2. 案の書き方</h2>
      <div class="row">${[['branch', '枝番の行（No 2-A、2-B）'], ['cols', '同じ行の複数列（案A・案B の列）'], ['sheet', '別シート（案シート）']].map(([k, l]) => `<label class="row"><input type="radio" name="style" data-act="impstyle" data-k="${k}" ${S.imp.style === k ? 'checked' : ''}>${l}</label>`).join('')}</div>
      <div class="note">枝番の規則: <b>数字の枝番（1-1）= 派生した質問</b>、<b>英字の枝番（2-A）= 案</b>。区別が曖昧な表では、ここで確認が要る。</div></div>
    <div class="card"><h2>3. 状態の対応</h2>
      <table class="tbl"><thead><tr><th>表の「状態」</th><th>→ 台帳の状態</th></tr></thead><tbody>${Object.keys(S.imp.states).map(k => `<tr><td>${e(k)}</td><td><select data-bind="imp.states.${k}"><option value="">（未割り当て）</option>${['未回答', '案提示・決定待ち', '決定', '回答済み（決定不要）', '保留', '取り下げ'].map(s => `<option ${S.imp.states[k] === s ? 'selected' : ''}>${s}</option>`).join('')}</select> ${S.imp.states[k] ? '' : '<span class="pill st-warn"><span class="ic">⚠</span>未割り当て</span>'}</td></tr>`).join('')}</tbody></table></div>
    <div class="card"><h2>4. 読み取りの設定</h2>
      <div class="row"><label>文字コード（CSV）<select data-bind="imp.enc">${['自動判定', 'UTF-8', 'Shift_JIS'].map(x => `<option ${S.imp.enc === x ? 'selected' : ''}>${x}</option>`).join('')}</select></label>
      <label class="switch"><input type="checkbox" data-bind="imp.merged" ${S.imp.merged ? 'checked' : ''}><span>結合セルを範囲全体に展開する</span></label></div>
      <div class="sm muted" style="margin-top:6px">Excel で開いたままでも読める。元のファイルは変更しない。</div></div>
  </div>
  <aside class="card" style="position:sticky;top:0"><h2>取り込みの確認（プレビュー）</h2>
    <div class="row"><b>質問 ${p.q}</b><b>案 ${p.a}</b><b>派生 ${p.dv}</b><b style="${p.warn.length ? 'color:var(--warn)' : 'color:var(--ok)'}">警告 ${p.warn.length}</b></div>
    ${p.warn.length ? `<ul class="chk">${p.warn.map(w => `<li><span class="mk ngm">⚠</span><span class="sm">${e(w)}</span></li>`).join('')}</ul>` : '<div class="note">警告なし。</div>'}
    <table class="tbl" style="margin-top:8px"><thead><tr><th>行</th><th>種類</th><th>内容</th></tr></thead><tbody>${p.out.map(o => `<tr class="${o.odd ? 'sel' : ''}"><td class="num muted sm">${o.row}</td><td><span class="badge kind">${o.kind}${o.parent ? '←' + o.parent : ''}</span></td><td class="sm">${e(o.text)}</td></tr>`).join('')}</tbody></table>
    <div class="row" style="margin-top:10px"><button class="btn primary" data-act="imp-go">取り込む</button><button class="btn" data-act="imp-save">この設定をひな形として保存</button></div></aside></div>`;
}

// ---------- 画面: 検査 ----------
function vCheck() {
  const g = checks(); const total = g.reduce((n, x) => n + x.rows.length, 0);
  return `
  <h1>検査（trace check）</h1>
  <p class="lead">台帳の整合性と、抜け・ずれの一覧。<b>${total} 件</b>。行をクリックで詳細。</p>
  ${g.map(x => `<div class="card"><div class="row"><h2 style="margin:0">${e(x.title)}</h2><span class="pill ${x.rows.length ? 'st-warn' : 'st-done'}"><span class="ic">${x.rows.length ? '⚠' : '✔'}</span>${x.rows.length} 件</span></div><div class="sm muted">${e(x.why)}</div>
    ${x.rows.length ? `<table class="tbl" style="margin-top:6px"><tbody>${x.rows.map(r => `<tr class="click" data-act="open" data-id="${r.id}"><td style="width:11em">${idl(r.id)}</td><td>${e(r.text)}</td></tr>`).join('')}</tbody></table>` : ''}</div>`).join('')}`;
}

// ---------- 画面: 設定 ----------
function vSettings() {
  const on = Object.values(S.set.send).filter(Boolean).length;
  const sw = (k, t, d) => `<tr><td><label class="switch"><input type="checkbox" data-act="sendtoggle" data-k="${k}" ${S.set.send[k] ? 'checked' : ''}><span><b>${t}</b></span></label><div class="sm muted" style="margin-left:46px">${d}</div></td><td>${S.set.send[k] ? '<span class="pill st-warn"><span class="ic">⚠</span>ON</span>' : '<span class="pill st-done"><span class="ic">✔</span>OFF</span>'}</td></tr>`;
  return `
  <h1>設定</h1>
  <p class="lead">何も設定しなければ何も外に出ない（既定はすべて OFF）。<b>ON にするものと、ON の数が常に見える</b>ようにする。</p>
  <div class="card"><div class="verdict ${on ? 'ng' : 'ok'}" style="${on ? 'background:var(--warn-soft);color:var(--warn)' : ''}">${on ? `⚠ 外へ出る設定が ${on} 件 ON です` : '✔ 外へ出る設定は 0 件（すべて OFF）'}</div>
    <table class="tbl"><tbody>
      ${sw('ledger', '台帳を作業フォルダ内に置く', '既定は作業フォルダの外。ON のとき構成管理の除外設定を自動で付ける')}
      ${sw('git', '台帳を Git / SVN に登録する', '指定したフォルダだけが対象。チームで共有するときに使う')}
      ${sw('pr', 'PR・Issue に書き込む', '指定したリポジトリだけ')}
      ${sw('ai', 'AI 補助（Claude）を使う', '送る範囲を指定し、送った内容の記録を残す。社内承認が前提')}
      ${sw('write', '元の Excel・文書へ書き戻す', '事前に控えを取る。「状態」「関連 ID」列だけ')}</tbody></table>
    <div class="sm muted" style="margin-top:6px">利用状況の送信は<b>常になし</b>（切り替えもない）。</div></div>
  <div class="card"><h2>台帳と root</h2>
    <div class="row"><span>台帳の種類:</span><div class="seg" role="group">${['単独', '共有'].map(m => `<button aria-pressed="${S.set.mode === m}" data-act="setmode" data-k="${m}">${m}</button>`).join('')}</div><span class="sm muted">${S.set.mode === '共有' ? '共有: 作成時は仮 ID（F2611_t3a9）、共有へ反映するとき正式な通番' : '単独: 作成と同時に正式な ID'}</span></div>
    <table class="tbl" style="margin-top:8px"><thead><tr><th>root 名</th><th>構成管理</th><th>言語</th><th>この PC のパス（local.yml）</th><th>除外</th></tr></thead><tbody>
      <tr><td><b>app</b></td><td><select><option selected>git</option><option>svn（拡張 2）</option><option>なし（フォルダ比較）</option></select></td><td>C#</td><td class="mono sm">C:\\src\\FocusCoach</td><td class="mono sm">**/bin/**, **/obj/**</td></tr></tbody></table>
    <div class="sm muted" style="margin-top:6px">PC ごとに違うパスは共有する設定（ledger.yml）に入れない。</div></div>
  <div class="card"><h2>表示（視認性の確認用）</h2><p class="sm muted" style="margin:0">画面上部のテーマ・密度・文字サイズ・窓幅の切り替えは、実装後は設定として残す。</p></div>`;
}

// ---------- 詳細ドロワー ----------
function drawerHTML(id) {
  const f = F(id), t = T(id), q = Q(id), x = itemById(id), cr = CR(id), a = altById(id), d = DATA_NODES.find(n => n.id === id);
  const close = '<button class="btn sm" data-act="closedrawer" aria-label="閉じる">✕ 閉じる <span class="kbd">Esc</span></button>';
  if (f) { const r = featureRow(f); return `<div class="row" style="justify-content:space-between"><h2><span class="id">${f.id}</span></h2>${close}</div><h2>${e(f.name)}</h2>
    <dl class="dl"><dt>由来</dt><dd>${e(f.origin)}</dd><dt>入口</dt><dd class="mono sm">${e(f.entry)}</dd><dt>文書</dt><dd>${e(f.doc)}</dd><dt>anchor</dt><dd>${f.drift ? `<span class="pill st-warn"><span class="ic">⚠</span>ずれ ${f.drift}</span>` : '<span class="pill st-done"><span class="ic">✔</span>一致</span>'}</dd></dl>
    <h2 style="font-size:.95rem">検査事項（${r.ts.length}）</h2>${r.ts.length ? `<table class="tbl"><tbody>${r.ts.map(t2 => `<tr class="click" data-act="open" data-id="${t2.id}"><td>${idl(t2.id)}</td><td class="sm"><span class="badge kind">${e(t2.aspect)}</span> ${e(t2.stmt)}</td><td>${t2.result ? pill(t2.result) : t2.verif ? pill('確認済み') : '<span class="muted sm">—</span>'}</td></tr>`).join('')}</tbody></table>` : '<div class="note bad">この機能には検査事項がありません。</div>'}
    <h2 style="font-size:.95rem;margin-top:12px">協議（関連）</h2>${D.QS.filter(q2 => q2.refs.includes(f.id)).map(q2 => `<div>${idl(q2.id)} ${pill(q2.status)} <span class="sm">${e(q2.title)}</span></div>`).join('') || '<span class="muted sm">なし</span>'}
    <h2 style="font-size:.95rem;margin-top:12px">開発アイテム</h2>${r.items.map(i => `<div>${idl(i.item.id)} ${pill(i.item.status)} <span class="sm">${e(i.item.summary)}</span></div>`).join('') || '<span class="muted sm">なし</span>'}`; }
  if (t) return `<div class="row" style="justify-content:space-between"><h2><span class="id">${t.id}</span></h2>${close}</div><p>${e(t.stmt)}</p>
    <dl class="dl"><dt>機能</dt><dd>${idl(t.f)} ${e(F(t.f)?.name)}</dd><dt>観点</dt><dd>${e(t.aspect)}</dd><dt>既存テスト</dt><dd>${t.existing ? `<span class="mono sm">${e(t.existing.name)}</span> ${badgeCert(t.existing.cert)}` : '<span class="muted">なし（検査事項だけ）</span>'}</dd>
    <dt>自動の結果</dt><dd>${t.result ? pill(t.result) : '<span class="muted">—</span>'}</dd><dt>人の確認</dt><dd>${t.verif ? `${pill('確認済み')} <span class="sm">${e(t.verif.by)} / ${t.verif.at} / ${t.verif.method}</span>` : '<span class="muted">なし</span>'}</dd></dl>
    <div class="note">「テストがある」だけでは確かめたことにならない。最新の合否と人の確認を分けて持つ。</div>`;
  if (x) { const it = x.item; return `<div class="row" style="justify-content:space-between"><h2><span class="id">${it.id}</span> ${pill(it.status)}</h2>${close}</div><p>${e(it.summary)}</p>
    <dl class="dl"><dt>変更要求</dt><dd>${idl(x.cr.id)}</dd><dt>種類</dt><dd>${e(it.kind)}</dd><dt>機能</dt><dd>${it.f ? idl(it.f) : '—'}</dd>${it.test ? `<dt>検査事項</dt><dd>${idl(it.test)}</dd>` : ''}
    ${it.anchor ? `<dt>anchor</dt><dd class="mono sm" style="word-break:break-all">${e(it.anchor)}<br>${e(it.hash)}</dd>` : ''}${it.waiting.length ? `<dt>待っている協議</dt><dd>${it.waiting.map(idl).join(' ')}</dd>` : ''}${it.decidedBy ? `<dt>採用した案</dt><dd>${idl(it.decidedBy)}</dd>` : ''}${it.reason ? `<dt>対象外の理由</dt><dd>${e(it.reason)}</dd>` : ''}${it.verified ? `<dt>確認</dt><dd>${e(it.verified)}</dd>` : ''}${it.ev ? `<dt>根拠</dt><dd>${e(it.ev)}</dd>` : ''}</dl>
    ${it.drift ? `<div class="diff"><div class="minus">− ${e(it.drift.from)}（台帳）</div><div class="plus">+ ${e(it.drift.to)}（ソースの現状）</div></div>` : ''}
    <h2 style="font-size:.95rem;margin-top:12px">履歴</h2><ul class="tl">${it.hist.map(h => `<li><span class="sm muted">${h[0]}</span> ${pill(h[1])} <span class="sm">${e(h[2])}</span></li>`).join('')}</ul>
    <div class="row">${advBtn(it).replace(' data-stop="1"', '')}</div>`; }
  if (q) return `<div class="row" style="justify-content:space-between"><h2><span class="id">${q.id}</span> ${pill(q.status)}</h2>${close}</div><p>${e(q.title)}</p>
    <dl class="dl"><dt>相手</dt><dd>${e(q.who)}</dd><dt>質問日</dt><dd>${q.asked}${isOpenQ(q) ? `（${qAge(q)} 日経過）` : ''}</dd>${q.parent ? `<dt>派生元</dt><dd>${idl(q.parent)}</dd>` : ''}<dt>出典</dt><dd class="sm">${e(q.src)}</dd></dl>${qaDetail(q)}`;
  if (a) return `<div class="row" style="justify-content:space-between"><h2><span class="id">${a.a.id}</span></h2>${close}</div><p>${e(a.a.summary)}</p><div>${idl(a.q.id)} の案</div>`;
  if (cr) return `<div class="row" style="justify-content:space-between"><h2><span class="id">${cr.id}</span></h2>${close}</div><p>${e(cr.title)}</p><button class="btn" data-act="gocr" data-id="${cr.id}">変更要求の画面へ</button>`;
  if (d) { const rd = EDGES.filter(([a2, b2, t2]) => b2 === d.id && t2 === '読む'), wr = EDGES.filter(([a2, b2, t2]) => b2 === d.id && t2 === '書く');
    return `<div class="row" style="justify-content:space-between"><h2>${e(d.name)}</h2>${close}</div><div class="badge kind">${e(d.kind)}</div>
    <h2 style="font-size:.95rem;margin-top:12px">書く機能</h2>${wr.map(([a2, , , c2]) => `<div>${idl(a2)} ${e(F(a2).name)} ${badgeCert(c2 === '推定' ? '推定' : '確実')}</div>`).join('') || '<span class="muted sm">なし</span>'}
    <h2 style="font-size:.95rem;margin-top:12px">読む機能</h2>${rd.map(([a2, , , c2]) => `<div>${idl(a2)} ${e(F(a2).name)} ${badgeCert(c2 === '推定' ? '推定' : '確実')}</div>`).join('') || '<span class="muted sm">なし</span>'}
    <div class="note">このデータを変える変更では、「書く機能」と「読む機能」の両方が洗い出しの候補になる。</div>`; }
  return `<div class="row" style="justify-content:space-between"><h2>${e(id)}</h2>${close}</div><div class="note bad">台帳にない ID です（検査の「存在しない ID」に出ます）。</div>`;
}

// ---------- 画面の枠 ----------
const NAV = [
  ['g', '概観'], ['hud', 'システムマップ', '◉', () => hudAttention().length, 'warn'],
  ['g', '変更'], ['cr', '変更要求', '❖'], ['triage', '振り分け', '⇅', () => CANDS.filter(c => !decOf(c.k)).length, 'info'],
  ['g', '把握'], ['cand', '機能候補', '◇', () => ENTRIES.filter(x => !fidOf(x)).length, 'info'], ['matrix', '対応表', '▦'], ['graph', '関係図', '◎'],
  ['g', '協議'], ['qa', '未決一覧', '⚖', countOpenQ, 'bad'], ['imp', 'Q&A 取り込み', '⇩'],
  ['g', '管理'], ['check', '検査', '✔', countChecks, 'warn'], ['settings', '設定', '⚙'],
];
const VIEWS = { hud: vHud, cr: vCR, triage: vTriage, cand: vCand, matrix: vMatrix, graph: vGraph, qa: vQA, imp: vImport, check: vCheck, settings: vSettings };
const TITLES = { hud: 'システムマップ', cr: '変更要求', triage: '洗い出しの振り分け', cand: '機能候補の確定', matrix: '対応表', graph: '関係図', qa: '未決一覧', imp: 'Q&A 取り込み', check: '検査', settings: '設定' };

function renderTop() {
  $('#top').innerHTML = `
    <span class="brand">TraceLoop<small>UI モック ・ FocusCoach 台帳 ・ 基準日 ${TODAY}</small></span>
    <span class="chips"><span class="chip bad" data-act="nav" data-v="qa" title="未回答 + 案提示・決定待ち">未決 <b>${countOpenQ()}</b></span><span class="chip warn" data-act="nav" data-v="check" title="ハッシュがずれた・要確認">要確認 <b>${countReview()}</b></span><span class="chip info" data-act="nav" data-v="check">検査 <b>${countChecks()}</b></span></span>
    <span class="spacer"></span>
    <span class="tools">
      <span class="search" data-act="pal" role="button" tabindex="0" title="ID・画面を検索">🔍 検索・移動 <span class="kbd">Ctrl K</span></span>
      <span class="seg" role="group" aria-label="テーマ"><button aria-pressed="${S.theme === 'dark'}" data-act="theme" data-k="dark">暗</button><button aria-pressed="${S.theme === 'light'}" data-act="theme" data-k="light">明</button></span>
      <span class="seg" role="group" aria-label="密度"><button aria-pressed="${S.density === 'normal'}" data-act="density" data-k="normal">標準</button><button aria-pressed="${S.density === 'compact'}" data-act="density" data-k="compact">高密度</button></span>
      <span class="seg" role="group" aria-label="文字サイズ"><button data-act="fs" data-n="-1" aria-label="小さく">A−</button><button disabled style="cursor:default">${S.fs}px</button><button data-act="fs" data-n="1" aria-label="大きく">A＋</button></span>
      <span class="seg" role="group" aria-label="窓幅"><button aria-pressed="${S.w === 'fit'}" data-act="width" data-k="fit">自動</button>${['1280', '1024', '800'].map(w => `<button aria-pressed="${S.w === w}" data-act="width" data-k="${w}">${w}</button>`).join('')}</span>
      <button class="btn sm" data-act="help" title="キー操作の一覧">?</button></span>`;
}
function renderNav() {
  $('#nav').innerHTML = NAV.map(n => {
    if (n[0] === 'g') return `<div class="nav-group">${n[1]}</div>`;
    const c = n[3] ? n[3]() : 0;
    return `<button class="nav-item" data-act="nav" data-v="${n[0]}" ${S.view === n[0] ? 'aria-current="page"' : ''} title="${n[1]}"><span class="gl" aria-hidden="true">${n[2]}</span><span class="lb">${n[1]}</span>${c ? `<span class="cnt ${n[4] === 'bad' || n[4] === 'warn' ? n[4] : ''}">${c}</span>` : ''}</button>`;
  }).join('');
}
function renderDrawer() {
  const d = $('#drawer');
  if (!S.drawer) { d.hidden = true; d.innerHTML = ''; return; }
  d.hidden = false; d.innerHTML = drawerHTML(S.drawer);
}
function palRefresh() {
  const all = [...Object.entries(TITLES).map(([k, t]) => ({ label: t, sub: '画面', go: () => nav(k) })),
    ...D.FEATURES.map(f => ({ label: `${f.id} ${f.name}`, sub: '機能', go: () => openDrawer(f.id) })),
    ...D.TESTS.map(t => ({ label: `${t.id} ${t.stmt}`, sub: '検査事項', go: () => openDrawer(t.id) })),
    ...D.QS.map(q => ({ label: `${q.id} ${q.title}`, sub: '協議', go: () => openDrawer(q.id) })),
    ...ITEMS().map(x => ({ label: `${x.item.id} ${x.item.summary}`, sub: '開発アイテム', go: () => openDrawer(x.item.id) }))];
  const qs = S.pal.q.toLowerCase(); S.pal.list = all.filter(a => a.label.toLowerCase().includes(qs)).slice(0, 12);
  S.pal.i = Math.min(S.pal.i, Math.max(0, S.pal.list.length - 1));
  $('#pal-ul').innerHTML = S.pal.list.map((a, i) => `<li class="${i === S.pal.i ? 'on' : ''}" data-act="palgo" data-i="${i}"><span class="badge kind">${a.sub}</span><span>${e(a.label)}</span></li>`).join('') || '<li class="muted">該当なし</li>';
}
function renderOverlay() {
  const o = $('#overlay');
  if (S.pal) {
    o.hidden = false; o.innerHTML = `<div class="modal" role="dialog" aria-label="検索・移動"><input type="text" id="palq" style="width:100%" placeholder="ID・名前・画面名（例: Q2611_003 / 言語 / 対応表）" value="${e(S.pal.q)}" autocomplete="off"><ul class="pal-list" id="pal-ul"></ul><div class="hint" style="margin-top:8px"><span class="kbd">↑</span><span class="kbd">↓</span> 選択　<span class="kbd">Enter</span> 開く　<span class="kbd">Esc</span> 閉じる</div></div>`;
    palRefresh();
  } else if (S.help) {
    o.hidden = false; o.innerHTML = `<div class="modal" role="dialog" aria-label="キー操作"><div class="row" style="justify-content:space-between"><h2>キー操作</h2><button class="btn sm" data-act="closeov">閉じる <span class="kbd">Esc</span></button></div>
      <table class="tbl"><tbody>
      <tr><td><span class="kbd">Ctrl</span> <span class="kbd">K</span> / <span class="kbd">/</span></td><td>検索・移動（ID、画面名）</td></tr>
      <tr><td><span class="kbd">Esc</span></td><td>閉じる（詳細・検索・理由入力）</td></tr>
      <tr><td colspan="2"><b>振り分け画面</b></td></tr>
      <tr><td><span class="kbd">j</span> <span class="kbd">k</span> / <span class="kbd">↑</span> <span class="kbd">↓</span></td><td>候補の移動</td></tr>
      <tr><td><span class="kbd">1</span> <span class="kbd">2</span> <span class="kbd">3</span></td><td>対象 / 対象外（理由を入力） / 要調査</td></tr>
      <tr><td><span class="kbd">Space</span> <span class="kbd">a</span> <span class="kbd">u</span></td><td>選択 / 表示中を全選択 / 取り消し</td></tr>
      <tr><td><span class="kbd">Enter</span></td><td>詳細（狭い窓では下に出る）</td></tr></tbody></table></div>`;
  } else if (S.confirm) {
    const c = S.confirm; o.hidden = false;
    o.innerHTML = `<div class="modal" role="dialog" aria-label="確認"><h2>${e(c.title)}</h2><div>${c.body}</div><div class="row" style="margin-top:12px;justify-content:flex-end"><button class="btn" data-act="closeov">やめる <span class="kbd">Esc</span></button><button class="btn primary" data-act="confirm-ok">${e(c.ok)}</button></div></div>`;
  } else { o.hidden = true; o.innerHTML = ''; }
}
function render() {
  document.documentElement.dataset.theme = S.theme; document.documentElement.dataset.density = S.density; document.documentElement.dataset.w = S.w;
  document.documentElement.style.setProperty('--fs', S.fs + 'px');
  renderTop(); renderNav();
  const m = $('#main'); hudStop(); m.classList.toggle('hudmain', S.view === 'hud'); $('#app').classList.toggle('hudview', S.view === 'hud'); m.innerHTML = VIEWS[S.view]();
  if (S.view === 'hud') hudAfter();
  renderDrawer(); renderOverlay();
  if (S.pal) { const i = $('#palq'); i.focus(); i.setSelectionRange(i.value.length, i.value.length); }
  else if (S.view === 'triage' && S.tri.pend) { const i = $('#reason'); if (i) { i.focus(); i.value = S.tri.reason || ''; } }
  document.title = `${TITLES[S.view]} ・ TraceLoop UI モック`;
}
function nav(v) { S.view = v; S.drawer = null; $('#main').scrollTop = 0; render(); history.replaceState(null, '', '#' + v); }
function openDrawer(id) {
  S.pal = null;
  if (S.view === 'hud') { if (hudHas(id)) { hudSelect(id); return; } if (CR(id)) { HS().cr = id; HS().sel = null; render(); return; } }
  S.drawer = id; render();
}

// ---------- 操作 ----------
const ACT = {
  nav: el => nav(el.dataset.v),
  open: el => openDrawer(el.dataset.id), closedrawer: () => { S.drawer = null; render(); },
  gocr: el => { S.crId = el.dataset.id; nav('cr'); },
  closeov: () => { S.pal = null; S.help = false; S.confirm = null; render(); },
  pal: () => { S.pal = { q: '', i: 0, list: [] }; render(); }, palgo: el => { const a = S.pal.list[+el.dataset.i]; S.pal = null; a.go(); },
  help: () => { S.help = true; render(); },
  theme: el => { S.theme = el.dataset.k; store.set('tl.theme', S.theme); render(); },
  density: el => { S.density = el.dataset.k; store.set('tl.density', S.density); render(); },
  fs: el => { S.fs = Math.max(FS_MIN, Math.min(FS_MAX, S.fs + +el.dataset.n)); store.set('tl.fs', S.fs); render(); },
  width: el => { S.w = el.dataset.k; store.set('tl.w', S.w); render(); },
  // 変更要求
  crsel: el => { S.crId = el.dataset.id; render(); }, crtab: el => { S.crTab = el.dataset.k; render(); },
  advance: el => { advanceItem(el.dataset.id); render(); }, 'sim-drift': () => { simulateDrift(S.sim.item); render(); },
  'close-cr': () => { const c = CR(S.crId); c.status = '完了'; toast(`${c.id} を完了にしました（完了判定を満たしています）。`); render(); },
  'force-cr': () => { S.confirm = { title: '強制して閉じる', body: '<p>完了判定を満たしていません。台帳に「強制」と理由が記録され、検査にも残ります。</p><input type="text" style="width:100%" placeholder="理由（必須）">', ok: '強制して閉じる', fn: () => { const c = CR(S.crId); c.status = '完了'; toast(`${c.id} を強制で閉じました（記録済み）。`); } }; render(); },
  'confirm-ok': () => { const c = S.confirm; S.confirm = null; c.fn(); render(); },
  // 振り分け
  trisel: el => { const i = triVisible().findIndex(c => c.k === el.dataset.k); S.tri.sel = i; S.tri.pend = null; render(); },
  trichk: (el, ev) => { ev.stopPropagation(); const k = el.dataset.k; S.tri.chk.has(k) ? S.tri.chk.delete(k) : S.tri.chk.add(k); render(); },
  tridist: el => { S.tri.dist = +el.dataset.n; S.tri.sel = 0; render(); }, tridec: el => { S.tri.dec = el.dataset.k; S.tri.sel = 0; render(); },
  tridecide: el => triDecide(el.dataset.k, el.dataset.d),
  tribulk: el => { const ks = [...S.tri.chk]; if (el.dataset.d === '対象外') { S.tri.pend = { k: ks[0], dec: '対象外', bulk: ks }; S.tri.err = ''; S.tri.reason = ''; render(); return; } ks.forEach(k => decideCand(k, el.dataset.d)); S.tri.chk.clear(); toast(`${ks.length} 件を「${el.dataset.d}」にしました。`, '取り消し', () => { triUndoN(ks.length); render(); }); render(); },
  'tri-undo': () => { triUndo(); render(); },
  'reason-ok': () => triReasonOk(), 'reason-cancel': () => { S.tri.pend = null; render(); },
  // 機能候補
  cdsel: el => { S.cd.sel = el.dataset.fn; render(); }, cdchk: (el, ev) => { ev.stopPropagation(); const k = el.dataset.fn; S.cd.chk.has(k) ? S.cd.chk.delete(k) : S.cd.chk.add(k); render(); },
  'cd-reset': () => { S.cd.depth = 0; S.cd.hub = 0; S.cd.excl.clear(); render(); },
  'cd-excl': el => { S.cd.excl.add(el.dataset.fn); toast(`${el.dataset.fn} を機能から外しました（台帳の exclude に残る）。`); render(); },
  'cd-incl': el => { S.cd.excl.delete(el.dataset.fn); render(); },
  'cd-confirm': () => { confirmFeature([S.cd.sel]); render(); }, 'cd-merge': () => { confirmFeature([...S.cd.chk]); render(); },
  // 関係図
  gfocus: el => { S.gr.focus = el.dataset.id || null; render(); },
  gkind: el => { const k = el.dataset.k; S.gr.kinds.has(k) ? S.gr.kinds.delete(k) : S.gr.kinds.add(k); render(); },
  // 協議
  qaopen: el => { S.qa.open = S.qa.open === el.dataset.id ? null : el.dataset.id; render(); }, qafilter: el => { S.qa.filter = el.dataset.k; render(); },
  qadecide: el => { decideQ(el.dataset.q, el.dataset.a); render(); }, qaanswer: el => { recordAnswer(el.dataset.q); render(); },
  impstyle: el => { S.imp.style = el.dataset.k; render(); },
  'imp-go': () => { const p = parseSheet(); toast(`（モック）質問 ${p.q}・案 ${p.a}・派生 ${p.dv} を取り込みます。警告 ${p.warn.length} 件は取り込み後の「検査」に出ます。元の Excel は変更しません。`); },
  'imp-save': () => toast('（モック）この列の対応を取り込み設定のひな形として保存しました。'),
  // 設定
  setmode: el => { S.set.mode = el.dataset.k; render(); },
  sendtoggle: (el, ev) => {
    const k = el.dataset.k; ev.preventDefault();
    if (S.set.send[k]) { S.set.send[k] = false; toast('OFF にしました。'); render(); return; }
    const T2 = { ledger: '台帳（顧客のソースや協議の記録を含みうる）を作業フォルダ内に置きます。', git: '台帳を Git / SVN に登録します。共有先に協議の内容が渡ります。', pr: 'PR・Issue に書き込みます。', ai: 'AI（Claude）に、選んだ関数・資料を送ります。<b>社内承認が前提</b>です。送信ごとに日時・対象・サイズ・ハッシュを記録します（内容はログに書きません）。', write: '元の Excel・文書を書き換えます。事前に控えを取ります。' };
    S.confirm = { title: 'ON にしますか？（外部への登録・送信）', body: `<p>${T2[k]}</p><p class="sm muted">同意した日時と内容を記録します。</p>`, ok: '理解して ON にする', fn: () => { S.set.send[k] = true; toast('ON にしました（同意を記録）。'); } }; render();
  },
};
Object.assign(ACT, HUD_ACT);
function triDecide(k, d) {
  if (d === '対象外') { S.tri.pend = { k, dec: d }; S.tri.err = ''; S.tri.reason = ''; S.tri.sel = Math.max(0, triVisible().findIndex(c => c.k === k)); render(); return; }
  decideCand(k, d); S.tri.pend = null;
  const c = CANDS.find(x => x.k === k), s = sc(k);
  toast(`「${c.name}」を<b>${d}</b>にしました${s?.item ? `（${s.item} を附番）` : ''}。`, '取り消し', () => { triUndo(); render(); });
  advanceSel(); render();
}
function triReasonOk() {
  const v = ($('#reason')?.value ?? S.tri.reason ?? '').trim();
  if (!v) { S.tri.err = '対象外には理由が必須です。1 行で書いてください。'; S.tri.reason = ''; render(); return; }
  const p = S.tri.pend, ks = p.bulk || [p.k]; ks.forEach(k => decideCand(k, '対象外', v)); S.tri.pend = null; S.tri.chk.clear(); S.tri.err = '';
  toast(`${ks.length} 件を「対象外」にしました（理由: ${e(v)}）。`, '取り消し', () => { triUndoN(ks.length); render(); }); advanceSel(); render();
}
function triUndoN(n) { for (let i = 0; i < n; i++) triUndo(); }
function advanceSel() { if (S.tri.dec === '未判定') return; const v = triVisible(); if (S.tri.sel < v.length - 1) S.tri.sel++; }

document.addEventListener('click', ev => {
  const el = ev.target.closest('[data-act]'); if (!el) return;
  if (el.dataset.act === 'sendtoggle' || el.dataset.act === 'trichk' || el.dataset.act === 'cdchk') { ACT[el.dataset.act](el, ev); return; }
  if (el.dataset.stop) ev.stopPropagation();
  const fn = ACT[el.dataset.act]; if (!fn) return;
  if (el.dataset.stop && ev.target.closest('[data-act]') !== el) return;
  fn(el, ev);
  // 行全体のクリックより内側のボタンを優先（stop 指定）
}, true);
// 入力中は再描画しない（IME の変換・スライダーのドラッグ・ボタンのクリックが途切れるため）
const NO_RENDER = new Set(['tri.reason', 'cd.name']);
document.addEventListener('change', ev => {
  const el = ev.target; if (el.dataset.act === 'hudax') { HUD_ACT.hudax(el); return; }
  if (el.dataset.act === 'impstyle' || el.dataset.act === 'sendtoggle') return;
  const b = el.dataset.bind; if (!b) return;
  if (b === 'tri.reason') { S.tri.reason = el.value; return; }
  if (b === 'cd.name') { S.cd.names[S.cd.sel] = el.value; return; }
  bind(b, el);
});
document.addEventListener('input', ev => {
  const el = ev.target;
  if (el.id === 'palq') { S.pal.q = el.value; S.pal.i = 0; palRefresh(); return; }
  if (el.dataset.bind === 'tri.reason') { S.tri.reason = el.value; return; }
  if (el.dataset.bind === 'cd.name') { S.cd.names[S.cd.sel] = el.value; return; }
  if (el.dataset.bind === 'cd.depth' || el.dataset.bind === 'cd.hub') {   // スライダー: 部分だけ描き直す
    S.cd[el.dataset.bind.slice(3)] = +el.value; $('#cd-depth-l').textContent = S.cd.depth || '無制限'; $('#cd-hub-l').textContent = S.cd.hub ? `被呼び出し ${S.cd.hub} 以上` : '除外しない';
    $('#cd-main').innerHTML = candMain(); $('#nav').innerHTML = ''; renderNav();
  }
});
document.addEventListener('toggle', ev => { if (ev.target.matches?.('details.sim')) S.simOpen = ev.target.open; }, true);
function bind(path, el) {
  const v = el.type === 'checkbox' ? el.checked : el.type === 'range' ? +el.value : el.value;
  const ps = path.split('.'); let o = S; for (let i = 0; i < ps.length - 1; i++) o = o[ps[i]]; const last = ps[ps.length - 1];
  o[last] = (path === 'qa.stale') ? (parseInt(v, 10) || 0) : v;
  render();
}
document.addEventListener('keydown', ev => {
  const typing = /^(INPUT|TEXTAREA|SELECT)$/.test(ev.target.tagName) && ev.target.type !== 'checkbox' && ev.target.type !== 'radio';
  if ((ev.ctrlKey || ev.metaKey) && ev.key.toLowerCase() === 'k') { ev.preventDefault(); ACT.pal(); return; }
  if (S.pal) {
    if (ev.key === 'Escape') { S.pal = null; render(); } else if (ev.key === 'ArrowDown') { ev.preventDefault(); S.pal.i = Math.min(S.pal.i + 1, S.pal.list.length - 1); palRefresh(); }
    else if (ev.key === 'ArrowUp') { ev.preventDefault(); S.pal.i = Math.max(S.pal.i - 1, 0); palRefresh(); }
    else if (ev.key === 'Enter') { const a = S.pal.list[S.pal.i]; if (a) { S.pal = null; a.go(); } }
    return;
  }
  if (ev.key === 'Escape' && S.view === 'hud' && !S.confirm && !S.help && HS().sel) { hudSelect(null); return; }
  if (ev.key === 'Escape') { if (S.confirm || S.help) { S.confirm = null; S.help = false; render(); } else if (S.tri.pend) { S.tri.pend = null; render(); } else if (S.drawer) { S.drawer = null; render(); } return; }
  if (S.view === 'triage' && S.tri.pend && ev.target.id === 'reason' && ev.key === 'Enter') { ev.preventDefault(); S.tri.reason = ev.target.value; triReasonOk(); return; }
  if (typing) return;
  if (ev.key === '/') { ev.preventDefault(); ACT.pal(); return; }
  if (ev.key === '?') { S.help = true; render(); return; }
  if (S.view === 'triage' && !ev.ctrlKey && !ev.metaKey && !ev.altKey) {
    const v = triVisible(), cur = v[S.tri.sel], k = ev.key;
    const move = d => { ev.preventDefault(); S.tri.sel = Math.max(0, Math.min(v.length - 1, S.tri.sel + d)); S.tri.pend = null; render(); $('#row-' + v[S.tri.sel]?.k)?.scrollIntoView({ block: 'nearest' }); };
    if (k === 'j' || k === 'ArrowDown') move(1); else if (k === 'k' || k === 'ArrowUp') move(-1);
    else if (cur && k === '1') { ev.preventDefault(); triDecide(cur.k, '対象'); } else if (cur && k === '2') { ev.preventDefault(); triDecide(cur.k, '対象外'); } else if (cur && k === '3') { ev.preventDefault(); triDecide(cur.k, '要調査'); }
    else if (cur && k === ' ' && !ev.target.matches('input[type=checkbox]')) { ev.preventDefault(); S.tri.chk.has(cur.k) ? S.tri.chk.delete(cur.k) : S.tri.chk.add(cur.k); render(); }
    else if (k === 'a') { v.forEach(c => S.tri.chk.add(c.k)); render(); } else if (k === 'u') { triUndo(); render(); }
    else if (cur && k === 'Enter') { ev.preventDefault(); S.drawer = null; document.querySelector('aside.card')?.scrollIntoView({ block: 'nearest' }); }
  }
});

// ---------- 起動 ----------
window.addEventListener('error', ev => { const d = document.createElement('div'); d.className = 'err'; d.id = 'errlog'; d.textContent = 'ERRLOG ' + ev.message + ' @' + (ev.filename || '').split('/').pop() + ':' + ev.lineno; document.body.appendChild(d); });
(function init() {
  const q = new URLSearchParams(location.search), h = location.hash.slice(1);
  if (VIEWS[h]) S.view = h;
  if (q.get('theme')) S.theme = q.get('theme'); if (q.get('w')) S.w = q.get('w'); if (q.get('d')) S.density = q.get('d'); if (q.get('fs')) S.fs = +q.get('fs');
  if (q.get('cr')) S.crId = q.get('cr'); if (q.get('tab')) S.crTab = q.get('tab');
  if (q.get('drawer')) S.drawer = q.get('drawer'); if (q.get('qa')) S.qa.open = q.get('qa'); if (q.get('qf')) S.qa.filter = q.get('qf');
  if (q.get('focus')) S.gr.focus = q.get('focus'); if (q.get('cd')) S.cd.sel = q.get('cd');
  if (q.get('hub')) S.cd.hub = +q.get('hub'); if (q.get('depth')) S.cd.depth = +q.get('depth');
  if (q.get('style')) S.imp.style = q.get('style'); if (q.get('gaps')) S.mx.gaps = true;
  if (q.get('ax')) { const [ax, ay] = q.get('ax').split(','); HS().ax = { x: ax || 'free', y: ay || 'free' }; }
  if (q.get('lane')) { const [la, lk] = q.get('lane').split(':'); HS().lane = { axis: la, key: lk }; }
  if (q.get('only')) HS().onlyOpen = true;
  if (q.get('sel')) HS().sel = q.get('sel'); if (q.get('hcr')) HS().cr = q.get('hcr'); if (q.get('layers')) q.get('layers').split(',').forEach(k => HS().layers[k] = true); if (q.get('noanim')) HS().anim = false; if (q.get('legend')) HS().legend = true;
  if (q.get('demo') === 'triage') { ['k01', 'k02', 'k03', 'k05'].forEach(k => decideCand(k, '対象')); decideCand('k16', '対象外', '共有のログ出力で、言語切り替えの影響を受けない'); decideCand('k10', '要調査'); S.tri.sel = 5; }
  if (q.get('pend')) { S.tri.pend = { k: q.get('pend'), dec: '対象外' }; S.tri.sel = triVisible().findIndex(c => c.k === q.get('pend')); }
  render();
  new ResizeObserver(([en]) => {                       // 窓が狭い/広いに切り替わったら、地図の表示範囲を取り直す
    const nar = en.contentRect.width < 900, was = $('#app').classList.contains('narrow');
    $('#app').classList.toggle('narrow', nar);
    if (nar !== was && S.view === 'hud') { HS().needFit = true; HS().vb = null; render(); }
  }).observe($('#app'));
  window.addEventListener('hashchange', () => { const v = location.hash.slice(1); if (VIEWS[v] && v !== S.view) { S.view = v; render(); } });
})();
