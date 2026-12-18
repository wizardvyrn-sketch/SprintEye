import { test } from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { detectLang, makeT, translate, vocab } from '../src/i18n.ts';
import { EN, EN_VOCAB } from '../src/i18n-en.ts';
import { HANDLING_LABEL, QA_TABS, SWEEP_KINDS, elapsedLabel, errorLine, suggestName } from '../src/model.ts';
import { mockMap, mockState } from '../src/mock.ts';
import { REF_KINDS, STEPS } from '../src/workflow.ts';
import { SCOPE_REASON, scopeHeading } from '../src/mapmodel.ts';

const SRC = new URL('../src/', import.meta.url).pathname.replace(/^\/([A-Za-z]:)/, '$1');

function files(dir: string): string[] {
  return readdirSync(dir).flatMap((n) => { const p = join(dir, n); return statSync(p).isDirectory() ? files(p) : /\.tsx?$/.test(n) ? [p] : []; });
}

/** ソースの中の t('…') の原文（辞書に要るもの）と、t(変数) で引く原文の表（NAV・QA_TABS・RING_WORD・ACCESS_WORD） */
function usedMsgids(): Map<string, string> {
  const ids = new Map<string, string>();
  const rx = /\bt\(\s*'((?:[^'\\]|\\.)*)'/g;
  for (const f of files(SRC)) {
    if (/i18n(-en)?\.ts$|contract\.generated\.ts$|mock\.ts$|selftest\.ts$|shots\.ts$/.test(f)) continue;
    const s = readFileSync(f, 'utf-8');
    for (const m of s.matchAll(rx)) ids.set(m[1].replace(/\\'/g, "'"), f);
  }
  for (const w of Object.values(HANDLING_LABEL)) ids.set(w, 'model.ts HANDLING_LABEL');
  for (const k of SWEEP_KINDS) ids.set(k.label, 'model.ts SWEEP_KINDS');
  for (const tab of QA_TABS) ids.set(tab.label, 'model.ts QA_TABS');
  for (const w of ['はじめる', 'システムマップ', '台帳の概要', '機能候補の確定', '変更要求', '未決一覧']) ids.set(w, 'app.tsx NAV');
  for (const s of STEPS) ids.set(s.label, 'workflow.ts STEPS');
  for (const k of REF_KINDS) ids.set(k, 'workflow.ts REF_KINDS');
  for (const w of ['満たす', '一部', '抜け', '未連携', '書く', '読む', '読む・書く']) ids.set(w, 'SystemMap.tsx');
  for (const w of Object.values(SCOPE_REASON)) ids.set(w, 'mapmodel.ts SCOPE_REASON');
  for (const fn of [0, 1]) ids.set(scopeHeading({ functions: fn, scopeNotes: [{}] })!, 'mapmodel.ts scopeHeading');
  ids.set(scopeHeading({ functions: 0, scopeNotAnalysed: true })!, 'mapmodel.ts scopeHeading');
  return ids;
}

const holes = (s: string) => [...s.matchAll(/\{(\w+)\}/g)].map((m) => m[1]).sort().join(',');

test('画面の文言はすべて英語の辞書にある（抜けると、その場所が日本語のまま出る）', () => {
  const missing = [...usedMsgids()].filter(([id]) => !(id in EN));
  assert.deepEqual(missing.map(([id, f]) => `${id}  ← ${f}`), []);
});

test('辞書の差し込み {name} は原文と一致する。辞書に使われていない余りも無い', () => {
  const used = usedMsgids();
  for (const [ja, en] of Object.entries(EN)) {
    assert.equal(holes(en), holes(ja), `差し込みが違う: ${ja}`);
    assert.ok(en.trim().length > 0, `空の訳: ${ja}`);
  }
  const extra = Object.keys(EN).filter((id) => !used.has(id));
  assert.deepEqual(extra, [], '使われていない辞書の項目（原文を直したら辞書も直す）');
});

test('台帳の語（状態・種類・健全度など）はサーバーが返す値のすべてが英語の表示を持つ', () => {
  const m = mockMap(); const st = mockState();
  const words = new Set<string>([
    ...m.features.flatMap((f) => [f.health, ...f.ring.map((r) => r.label)]), ...m.items.flatMap((i) => [i.status, i.kind]), ...m.talks.map((q) => q.status),
    ...m.edges.map((e) => e.certainty), ...m.data.map((d) => d.kind), ...st.qa.map((q) => q.status), ...st.qa.flatMap((q) => q.alternatives.map((a) => a.outcome)),
    // 台帳の語の全体（spec 03 §3.5・§3.6）: Q の状態・アイテムの状態と種類・変更要求の状態・健全度・入力の品質・入口の種類・確実さ
    '未回答', '案提示・決定待ち', '決定', '回答済み（決定不要）', '保留', '取り下げ', '未着手', '協議待ち', '実装済み', 'テスト済み', '確認済み', '対象外',
    '変更箇所', '影響確認', '追加テスト', '文書更新', '起票', '洗い出し中', '対応中', '完了', '中止', '良好', '要確認', '要対応', '低下', '不良',
    'XAMLイベント', 'イベント購読', 'コマンド', 'API', '周期処理', '通信受信', 'main', 'その他', '確実', '推定', '採用', '不採用', '未決', '共有変数',
    '実装', '検査事項', 'テスト結果', '人の確認', '協議', '警告', '情報', '関連', '付随解決', '重複', '関係なし',
  ]);
  const missing = [...words].filter((w) => !(w in EN_VOCAB));
  assert.deepEqual(missing, []);
});

test('翻訳: 日本語は原文のまま、英語は辞書、辞書に無ければ原文。差し込みを埋める', () => {
  assert.equal(translate('ja', '{n} 日', { n: 3 }), '3 日');
  assert.equal(translate('en', '台帳の概要'), EN['台帳の概要']);
  assert.equal(translate('en', '辞書に無い文'), '辞書に無い文');
  assert.equal(translate('en', '{n} 日', { n: 3 }), EN['{n} 日'].replace('{n}', '3'));
  assert.equal(translate('en', '{n} 日', {}), EN['{n} 日']);             // 値が無ければ {n} のまま（落ちない）
});

test('台帳の語は英語のときだけ表示を変え、未知の語・人が入力した語は変えない', () => {
  assert.equal(vocab('ja', '未回答'), '未回答');
  assert.equal(vocab('en', '未回答'), EN_VOCAB['未回答']);
  assert.equal(vocab('en', '独自の語'), '独自の語');
  assert.equal(vocab('en', 'メモの管理'), 'メモの管理');
});

test('言語の決め方: ?lang= → 保存した値 → OS の言語', () => {
  assert.equal(detectLang('?lang=en', 'ja', 'ja-JP'), 'en');
  assert.equal(detectLang('', 'en', 'ja-JP'), 'en');
  assert.equal(detectLang('', null, 'ja-JP'), 'ja');
  assert.equal(detectLang('', null, 'en-US'), 'en');
  assert.equal(detectLang('?lang=fr', 'xx', 'de'), 'en');
  assert.equal(detectLang('', undefined, undefined), 'en');
});

test('文言を作る関数は言語に従う（日数・名前の初期案・エラー）', () => {
  const ja = makeT('ja'), en = makeT('en');
  const q = mockState().qa[1];
  assert.equal(elapsedLabel(q, ja), '長期（19 日）');
  assert.match(elapsedLabel(q, en), /19/);
  assert.notEqual(elapsedLabel(q, en), elapsedLabel(q, ja));
  const c = mockState().candidates;
  assert.match(suggestName(c, new Set([c[0].key, c[1].key]), en), /1/);
  assert.equal(errorLine({ code: 'E_BAD_REQUEST', message: '名前を付けてください' }, en), '名前を付けてください');   // 本体のメッセージは翻訳しない
  assert.equal(errorLine({ code: 'E_LEDGER_BUSY', message: 'x' }, en), EN['台帳が別の操作で使われています。少し待ってからもう一度試してください']);
});

test('どの言語でも入力・保存・表示できる: 日本語・英語・記号・絵文字の混在がそのまま往復する', () => {
  const samples = ['Memo management', 'メモの管理', 'Café — naïve “quotes” & <tags>', '混在 mixed 文字 😀', 'line1\nline2'];
  for (const s of samples) assert.equal(JSON.parse(JSON.stringify({ name: s })).name, s);
  for (const s of samples) { assert.equal(translate('en', s), s); assert.equal(vocab('en', s), s); }   // 人が入力した文は翻訳の対象外
});
