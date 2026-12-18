import { test } from 'node:test';
import assert from 'node:assert/strict';
import { baseName, canEnter, diagCounts, hasImported, parseViewpoints, promptFileName, refCounts, stepMark, suggestOutFile, suggestProject } from '../src/workflow.ts';
import type { WfCheckResult, WfState } from '../src/contract.generated.ts';

const state = (o: Partial<WfState> = {}): WfState => ({
  ledger: 'C:\\ledger', system: 'X', roots: [{ name: 'app', path: 'C:\\src', reachable: true }], ledgers: [], imported: { features: 0, changes: 0, items: 0, questions: 0 }, features: 0, changes: 0, version: '0', ...o,
});
const check = (o: Partial<WfCheckResult> = {}): WfCheckResult => ({ fileName: 'a.yml', diags: [], errors: 0, warnings: 0, created: [], skipped: [], importable: true, ...o });

test('パスの最後の名前は、\\ と / のどちらでも取れる', () => {
  assert.equal(baseName('C:\\src\\MyApp'), 'MyApp');
  assert.equal(baseName('C:/src/MyApp/'), 'MyApp');
  assert.equal(baseName('MyApp'), 'MyApp');
  assert.equal(suggestProject('D:\\work\\FocusCoach'), 'FocusCoach');
});

test('取り込みファイルの名前の初期案は root 名から', () => {
  assert.equal(suggestOutFile(state()), 'app-import.yml');
  assert.equal(suggestOutFile(state({ roots: [{ name: 'core', reachable: true }] })), 'core-import.yml');
  assert.equal(suggestOutFile(undefined), 'app-import.yml');
});

test('台帳が無ければ、プロジェクトを作る手順だけに入れる', () => {
  const none = state({ ledger: undefined });
  assert.equal(canEnter('project', none, null), true);
  for (const s of ['prompt', 'check', 'import', 'done'] as const) assert.equal(canEnter(s, none, null), false, s);
  assert.equal(canEnter('project', undefined, null), true);
  assert.equal(canEnter('prompt', undefined, null), false);
});

test('取り込むには、エラーの無い検査の結果が要る。確かめるは、取り込み済みのときだけ', () => {
  const s = state();
  assert.equal(canEnter('prompt', s, null), true);
  assert.equal(canEnter('check', s, null), true);
  assert.equal(canEnter('import', s, null), false);
  assert.equal(canEnter('import', s, check({ importable: false, errors: 2 })), false);
  assert.equal(canEnter('import', s, check()), true);
  assert.equal(canEnter('done', s, check()), false);
  const done = state({ imported: { features: 3, changes: 2, items: 5, questions: 1 } });
  assert.equal(hasImported(done), true);
  assert.equal(canEnter('done', done, null), true);
});

test('手順の印: 今の手順・済み・これから・まだ入れない', () => {
  const s = state();
  assert.equal(stepMark('project', 'prompt', s, null), 'done');
  assert.equal(stepMark('project', 'project', s, null), 'current');
  assert.equal(stepMark('project', 'project', state({ ledger: undefined }), null), 'current');
  assert.equal(stepMark('project', 'prompt', state({ ledger: undefined }), null), 'todo');
  assert.equal(stepMark('prompt', 'project', state({ ledger: undefined }), null), 'locked');
  assert.equal(stepMark('check', 'prompt', s, null), 'todo');
  assert.equal(stepMark('check', 'prompt', s, check()), 'done');
  assert.equal(stepMark('import', 'check', s, null), 'locked');
  assert.equal(stepMark('import', 'check', s, check()), 'todo');
  const imported = state({ imported: { features: 1, changes: 0, items: 0, questions: 0 } });
  assert.deepEqual(['check', 'import', 'done'].map((x) => stepMark(x as 'check', 'project', imported, null)), ['done', 'done', 'done']);
});

test('検査の指摘を重さごとに数える', () => {
  const d = (severity: string) => ({ severity, code: 'X', path: '', line: 0, message: 'm' });
  assert.deepEqual(diagCounts([d('error'), d('warning'), d('warning'), d('info'), d('info'), d('info')]), { error: 1, warning: 2, info: 3 });
  assert.deepEqual(diagCounts([]), { error: 0, warning: 0, info: 0 });
});

test('取り込むと増えるものを種類ごとに数える（種類の順は固定）', () => {
  const r = (kind: string) => ({ kind, key: 'k', id: 'F2611_001', label: 'l' });
  const rows = refCounts({ created: [r('機能'), r('機能'), r('アイテム')], skipped: [r('協議')] });
  assert.deepEqual(rows, [
    { kind: '機能', created: 2, skipped: 0 }, { kind: '変更要求', created: 0, skipped: 0 }, { kind: 'アイテム', created: 1, skipped: 0 }, { kind: '協議', created: 0, skipped: 1 },
  ]);
});

test('指示の保存名と、観点の入力（1 行 1 観点・空行は無視）', () => {
  assert.equal(promptFileName('generate'), 'prompt-generate.txt');
  assert.equal(promptFileName('check'), 'prompt-check.txt');
  assert.deepEqual(parseViewpoints('帳票も見る\r\n\n  設定ファイル \n'), ['帳票も見る', '設定ファイル']);
  assert.deepEqual(parseViewpoints(''), []);
});
