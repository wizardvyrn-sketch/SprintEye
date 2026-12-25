// 画面だけの開発用の模擬データ（架空）。本物の窓の外（Vite の開発サーバー・ブラウザ）で、C# なしに画面を動かす。契約と同じ形で返す。
import type { AcceptRequest, AppInfoResult, CandidateInfo, CandidatesResult, CrListResult, ScreenCandidateInfo, ScreenListResult, VerifyCrRequest, VerifyCrResult, DecideRequest, FeatureInfo, MapResult, QaAltAddRequest, QaAnswerRequest, QaDeferRequest, QaItem, QaListResult, QaProceedRequest, QaReleaseRequest, QaReopenRequest, QaWithdrawRequest, QaRelateRequest, QaAddRequest, RippleRequest, QaReflectRequest } from './contract.generated.ts';
import { MockError } from './transport.ts';
import type { MockHandler } from './transport.ts';

function cand(key: string, name: string, type: string, functions: number, entries: string[], extra: Partial<CandidateInfo> = {}): CandidateInfo {
  return {
    key, name, type, split: false, functions, files: [`src/${name}.cs`], entries: entries.map((e) => ({ name: e, kind: 'XAMLイベント' })),
    members: Array.from({ length: Math.min(functions, 8) }, (_, i) => `${name}.Step${i + 1}`), ...extra,
  };
}

export function mockState() {
  const candidates: CandidateInfo[] = [
    cand('T:N.MainWindow#M:N.MainWindow.Begin_Click', 'MainWindow: Begin_Click', 'T:N.MainWindow', 26, ['MainWindow.Begin_Click', 'MainWindow.Pause_Click'], { split: true }),
    cand('T:N.ReturnPanel', 'ReturnPanel', 'T:N.ReturnPanel', 12, []),
    cand('T:N.TaskStore', 'TaskStore', 'T:N.TaskStore', 9, []),
    cand('T:N.Settings', 'Settings', 'T:N.Settings', 4, []),
    cand('T:N.Logging', 'Logging', 'T:N.Logging', 2, [], { acceptedBy: 'F2611_001' }),
  ];
  const features: FeatureInfo[] = [
    { id: 'F2611_001', name: '再開カードの表示', status: '有効', summary: '中断から戻ったときの 1 枚のカード', entries: 1, include: 1, exclude: 1, fromAnalysis: true },
  ];
  const alt = (id: string, letter: string, summary: string, outcome = '未決', pros?: string, cons?: string) => ({ id, letter, summary, outcome, pros, cons });
  const qa: QaItem[] = [
    { id: 'Q2611_001', title: '中断理由をどこに見せるか', status: '決定', question: '再開カードに中断理由を出すとき、常に出すか操作したときだけか。', answer: 'B で進める。', askedBy: '利用者代表', askedAt: '2026-11-05', elapsedDays: 3,
      alternatives: [alt('Q2611_001-A', 'A', 'カード本体に常に表示する', '不採用', '見落とさない', 'compact に収まらない'), alt('Q2611_001-B', 'B', '1 行の要約を常に出す', '採用', 'compact に収まる', '展開の操作が増える')],
      decision: { alternative: 'Q2611_001-B', by: 'プロダクト責任者', at: '2026-11-06' }, refs: ['F2611_001'], related: [], reflectedBy: [], changes: ['C2611_001'], blockingItems: [], needsReview: '元の表の内容が変わりました' },
    { id: 'Q2611_003', title: '割り込み時のしおりを自動で作るか', status: '案提示・決定待ち', question: '割り込み時のしおりを自動で作るか。', askedBy: '利用者代表', askedAt: '2026-10-20', elapsedDays: 19,
      alternatives: [alt('Q2611_003-A', 'A', '自動で作る', '未決', '手間がない', '内容がノイズになる'), alt('Q2611_003-B', 'B', '手動で作る', '未決', '必要なものだけ残る', '忘れる')], refs: ['F2611_001'], related: [], reflectedBy: [], changes: [], blockingItems: ['C2611_001-02'] },
    { id: 'Q2611_006', title: '作業ログの保存期間は何日か', status: '未回答', question: '作業ログの保存期間は何日か。', askedBy: '利用者代表', askedAt: '2026-11-02', elapsedDays: 6, alternatives: [], refs: [], related: [], reflectedBy: [], changes: [], blockingItems: [] },
    { id: 'Q2611_009', title: '出口カードのカテゴリ名は翻訳するか', status: '保留', question: '出口カードのカテゴリ名は翻訳するか。', alternatives: [alt('Q2611_009-A', 'A', '翻訳する')], refs: [], related: [], reflectedBy: [], changes: [], blockingItems: [], deferredReason: '英語版を出すときに決める', deferredUntil: '2027-01-15' },
  ];
  const crs: CrListResult = { items: [{ id: 'C2611_001', title: '再開カードに中断の理由を表示する', status: '対応中', blockers: ['アイテム C2611_001-01（実装済み）', 'アイテム C2611_001-02（協議待ち）', 'アイテム C2611_001-03（未着手）'], closedForced: false, items: [
    { id: 'C2611_001-01', summary: 'ReturnPanel に中断理由を持たせる', status: '実装済み', kind: '変更箇所' }, { id: 'C2611_001-02', summary: '理由の入力欄を足す', status: '協議待ち', kind: '変更箇所' }, { id: 'C2611_001-03', summary: '文言の追従を確かめる', status: '未着手', kind: '影響確認' }] },
    { id: 'C2611_002', title: '作業ログを 30 日で消す', status: '起票', blockers: [], closedForced: false, items: [] }] };
  // 動作確認（架空の StateScope の定義との照合）。C2611_001 は照合できる、C2611_002 は「対象」の関数が無い
  const verify: Record<string, VerifyCrResult> = {
    C2611_001: {
      cr: 'C2611_001', root: 'app', runsConfigured: true, at: '2026-11-07',
      stats: { units: 412, elements: 18, elementsLinked: 17, points: 40, pointsLinked: 38, scenarios: 9, runs: 8 },
      units: ['ReturnPanel.Show', 'ReturnPanel.Reason'], affectedUnits: 23, affectedPoints: 6, directPoints: 2,
      plan: ['resume-after-pause', 'resume-reason'], manualOnly: ['explore'], runsButNotObserve: ['startup'], excess: 6, fallback: [],
      findings: [
        { kind: 'シナリオなし', point: 'state:card.ReasonShown', detail: '影響する確認点を、変更を実行するどのシナリオも見ない' },
        { kind: '古い', scenario: 'resume-after-pause', detail: '最後の実行 run-20261101（2026-11-01）が変更（2026-11-07）より前' },
        { kind: '実行の記録なし', scenario: 'resume-reason', detail: 'このシナリオの実行の記録が無い' },
      ],
      proposals: [
        { kind: '追加テスト', summary: 'StateScope の確認点 state:card.ReasonShown を見るシナリオを足す（動作確認の充分性）', reason: 'シナリオなし' },
        { kind: '影響確認', summary: 'StateScope のシナリオ resume-after-pause を流して確かめる（動作確認の充分性）', reason: '古い' },
        { kind: '影響確認', summary: 'StateScope のシナリオ resume-reason を流して確かめる（動作確認の充分性）', reason: '実行の記録なし' },
      ],
      command: 'statescope run <defs> --scenario resume-after-pause,resume-reason',
    },
  };
  // 振り分け（0.80A）: C2611_001 は実行 2 の候補（1 位は前の実行で附番済みの印）、C2611_002 はまだ洗い出していない（起点も無い）
  const sc = (rank: number, name: string, inBudget: boolean, why: string, extra: Partial<ScreenCandidateInfo> = {}): ScreenCandidateInfo =>
    ({ rank, name, file: `src/FocusCoach.Core/${name.split('.')[0]}.cs`, score: 10 - rank, dist: rank === 1 ? 0 : 1, inBudget, why, ...extra });
  const screen: Record<string, ScreenListResult> = {
    C2611_001: { cr: 'C2611_001', status: '対応中', closed: false, canRun: true, run: 2, runs: 2, level: '良好', budget: 3, decided: 0,
      starts: [{ kind: 'キーワード', value: 'resume', label: 'resume' }, { kind: '機能', value: 'F2611_001', label: '再開カードの表示（F2611_001）' }], candidates: [
      sc(1, 'ReturnPanel.Build', true, '名前に起点の語', { prev: '対象', prevItem: 'C2611_001-01', prevRun: 1 }),
      sc(2, 'ReturnPanel.Reason', true, '呼び出しの距離 1'), sc(3, 'TaskStore.Save', true, '共有するデータ'),
      sc(4, 'MainWindow.Pause_Click', false, '呼び出しの距離 2'), sc(5, 'Settings.Load', false, '起点と同じファイル')] },
    C2611_002: { cr: 'C2611_002', status: '起票', closed: false, canRun: false, hint: 'trace impact --cr C2611_002 -k <語>', runs: 0, problem: 'no_runs', budget: 0, decided: 0, candidates: [], starts: [] },
  };
  return { candidates, features, qa, crs, verify, screen };
}

/** システムマップの模擬（架空）。機能 5・データ 4・アイテム・協議・変更要求。健全度・リング・未連携の見え方を確かめられる */
export function mockMap(): MapResult {
  const ring = (impl: string, tests: string, talk: string) => [
    { key: 'impl', label: '実装', state: impl }, { key: 'tests', label: '検査事項', state: tests }, { key: 'results', label: 'テスト結果', state: 'unlinked' },
    { key: 'human', label: '人の確認', state: 'unlinked' }, { key: 'talk', label: '協議', state: talk }];
  const f = (id: string, name: string, functions: number, o: Partial<MapResult['features'][number]> = {}) => ({
    id, name, status: '有効', functions, entries: 1, items: 0, openItems: 0, talks: 0, openTalks: 0, health: '良好', ring: ring('ok', 'unlinked', 'unlinked'), layer: 0, ...o });
  return {
    system: 'FocusCoach（模擬）', hasAnalysis: true, root: 'app', level: '良好', dataTotal: 4,
    features: [
      f('F2611_001', '再開カードの表示', 30, { items: 3, openItems: 2, talks: 2, openTalks: 2, health: '要対応', primaryData: 'F:N.ReturnPanel.Reason', ring: ring('ok', 'partial', 'gap'), layer: 1 }),
      f('F2611_002', 'サブタスクを次へ進める', 22, { items: 1, openItems: 1, health: '要確認', primaryData: 'F:N.WorkState.Current', layer: 1 }),
      f('F2611_003', 'メモの管理', 12, { primaryData: 'F:N.MemoStore.Items', layer: 2 }),
      f('F2611_004', '起動と設定', 8, { primaryData: 'F:N.Settings.Language', layer: 0 }),
      f('F2611_005', '中断の記録', 17, { talks: 1, openTalks: 1, health: '要確認', primaryData: 'F:N.WorkState.Current', ring: ring('ok', 'unlinked', 'partial'), layer: 1 }),
    ],
    data: [
      { id: 'F:N.ReturnPanel.Reason', name: 'ReturnPanel.Reason', kind: '共有変数', readers: 1, writers: 1 }, { id: 'F:N.WorkState.Current', name: 'WorkState.Current', kind: '共有変数', readers: 2, writers: 2 },
      { id: 'F:N.MemoStore.Items', name: 'MemoStore.Items', kind: '共有変数', readers: 1, writers: 1 }, { id: 'F:N.Settings.Language', name: 'Settings.Language', kind: '共有変数', readers: 3, writers: 1 },
    ],
    edges: [
      { feature: 'F2611_001', data: 'F:N.ReturnPanel.Reason', access: 'both', weight: 6, certainty: '確実' }, { feature: 'F2611_001', data: 'F:N.WorkState.Current', access: 'read', weight: 3, certainty: '確実' },
      { feature: 'F2611_002', data: 'F:N.WorkState.Current', access: 'write', weight: 5, certainty: '確実' }, { feature: 'F2611_005', data: 'F:N.WorkState.Current', access: 'write', weight: 4, certainty: '推定' },
      { feature: 'F2611_003', data: 'F:N.MemoStore.Items', access: 'both', weight: 7, certainty: '確実' }, { feature: 'F2611_004', data: 'F:N.Settings.Language', access: 'write', weight: 2, certainty: '確実' },
      { feature: 'F2611_001', data: 'F:N.Settings.Language', access: 'read', weight: 1, certainty: '確実' }, { feature: 'F2611_003', data: 'F:N.Settings.Language', access: 'read', weight: 1, certainty: '確実' },
    ],
    items: [
      { id: 'C2611_001-01', cr: 'C2611_001', summary: 'ReturnPanel に中断理由を持たせる', status: '実装済み', kind: '変更箇所', feature: 'F2611_001' },
      { id: 'C2611_001-02', cr: 'C2611_001', summary: '理由の入力欄を足す', status: '協議待ち', kind: '変更箇所', feature: 'F2611_001' },
      { id: 'C2611_001-03', cr: 'C2611_001', summary: '文言の追従を確かめる', status: '未着手', kind: '影響確認', feature: 'F2611_001' },
      { id: 'C2611_002-01', cr: 'C2611_002', summary: '次へ進める処理を直す', status: '未着手', kind: '変更箇所', feature: 'F2611_002' },
    ],
    talks: [
      { id: 'Q2611_002', title: '理由の入力を必須にするか', status: '未回答', features: ['F2611_001'], blocks: ['C2611_001-02'], elapsed: 2 },
      { id: 'Q2611_003', title: '割り込み時のしおりを自動で作るか', status: '案提示・決定待ち', features: ['F2611_001', 'F2611_005'], blocks: [], elapsed: 19 },
    ],
    crs: [
      { id: 'C2611_001', title: '再開カードに中断の理由を表示する', status: '対応中', done: 1, total: 3 }, { id: 'C2611_002', title: 'サブタスクの進め方を直す', status: '起票', done: 0, total: 1 },
    ],
  };
}

export function mockHandlers(state = mockState()): Record<string, MockHandler> {
  const counts = () => state.qa.reduce<Record<string, number>>((m, q) => { m[q.status] = (m[q.status] ?? 0) + 1; return m; }, {});
  const mockQ = (id: string): QaItem => {
    const q = state.qa.find((x) => x.id === id);
    if (!q) throw new MockError('E_BAD_REQUEST', '協議事項が台帳にありません');
    return q;
  };
  // ---- はじめる（ワークフロー）の模擬。?noledger を付けると、台帳なしの最初の起動から試せる ----
  const wf = { ledger: (typeof location !== 'undefined' && new URLSearchParams(location.search).has('noledger') ? null : '（模擬）C:\\ledger\\sample') as string | null, system: 'FocusCoach（模擬）', imported: 0 };
  const wfCounts = () => ({ features: wf.imported ? 3 : 0, changes: wf.imported ? 2 : 0, items: wf.imported ? 5 : 0, questions: wf.imported ? 1 : 0 });
  const wfRefs = () => [
    { kind: '機能', key: 'memo-core', id: 'F2611_003', label: 'メモの登録・検索' }, { kind: '機能', key: 'memo-report', id: 'F2611_004', label: 'メモの集計表示' },
    { kind: '変更要求', key: 'task-1', id: 'C2611_002', label: 'メモをアーカイブ済みにできる' }, { kind: 'アイテム', key: 'task-1-1', id: 'C2611_002-01', label: 'アーカイブの処理を足す' },
  ];
  return {
    'wf.state': () => ({
      ledger: wf.ledger, system: wf.ledger ? wf.system : undefined, roots: wf.ledger ? [{ name: 'app', path: 'C:\\src\\Mock', reachable: true }] : [], ledgers: [],
      imported: wfCounts(), features: state.features.length, changes: state.crs.items.length, version: '0.0',
    }),
    'wf.init': (p: { system: string; rootPath: string }) => {
      if (!p.system.trim()) throw new MockError('E_BAD_REQUEST', 'system（システムの名前）を指定してください');
      wf.ledger = `（模擬）C:\\ledger\\${p.system}`; wf.system = p.system.trim(); wf.imported = 0;
      return { ledger: wf.ledger, system: wf.system };
    },
    'wf.open': (p: { dir: string }) => { wf.ledger = p.dir; return { ledger: p.dir, system: wf.system }; },
    'wf.prompt': (p: { kind: string; manualFiles: string[]; outFile?: string }) => ({
      text: `# ${p.kind === 'generate' ? '作成' : '点検'}の指示（模擬）
資料: ${p.manualFiles.join('、') || 'なし'}
出力: ${p.outFile ?? 'app-import.yml'}
`,
      fileName: p.kind === 'generate' ? 'prompt-generate.txt' : 'prompt-check.txt', outFile: p.outFile ?? 'app-import.yml',
    }),
    'wf.check': (p: { file: string }) => {
      const bad = /bad/i.test(p.file);
      return {
        fileName: p.file.split(/[\\/]/).pop() ?? p.file, errors: bad ? 1 : 0, warnings: 1, importable: !bad, contents: { features: 3, changes: 2, items: 5, questions: 1 },
        created: bad ? [] : wfRefs(), skipped: [],
        diags: [
          ...(bad ? [{ severity: 'error', code: 'E_REF', path: 'changes[0].features', line: 12, message: "変更要求 'task-1' の機能 'nope' が見つかりません" }] : []),
          { severity: 'warning', code: 'W_IMPORT_EMPTY', path: 'changes[1].items[0]', line: 40, message: "アイテム 'task-2-1'（変更箇所）に target がありません" },
          { severity: 'info', code: 'I_IMPORT_COVERAGE', path: '', line: 0, message: 'ソース 6 ファイルのうち、機能・アイテムに結び付いたのは 6（100%）' },
        ],
      };
    },
    'wf.import': () => { wf.imported = 1; return { created: wfRefs(), skipped: [] }; },
    'host.pick_folder': () => ({ path: 'C:\\src\\MockApp' }),
    'host.pick_files': (p: { purpose: string }) => ({ paths: p.purpose === 'package' ? ['C:\\work\\mock-import.yml'] : ['C:\\work\\開発タスク一覧.xlsx'] }),
    'host.copy': () => ({ done: true }),
    'host.save_text': (p: { suggestedName: string }) => ({ path: `C:\\work\\${p.suggestedName}` }),
    'app.info': (): AppInfoResult => ({ ledger: '（模擬）C:\\ledger\\sample', system: 'FocusCoach（模擬）', schema: 1, version: '0.0', roots: [{ name: 'app', analysis: { level: '良好', symbols: 604, at: '2026-11-08T10:00:00+09:00' } }],
      counts: { features: state.features.length, tests: 2, changes: state.crs.items.length, discussions: state.qa.length, openDiscussions: state.qa.filter((q) => q.status === '未回答' || q.status === '案提示・決定待ち').length } }),
    'features.candidates': (p: { min?: number }): CandidatesResult => ({ root: 'app', total: state.candidates.length, accepted: state.candidates.filter((c) => c.acceptedBy).length, level: '良好', items: state.candidates.filter((c) => c.functions >= (p?.min ?? 0)) }),
    'features.accept': (p: AcceptRequest) => {
      if (!p.name.trim()) throw new MockError('E_BAD_REQUEST', '機能の名前を付けてください');
      const hit = state.candidates.filter((c) => p.keys.includes(c.key));
      if (hit.some((c) => c.acceptedBy)) throw new MockError('E_BAD_REQUEST', 'この候補はすでに確定済みです');
      const id = `F2611_${String(state.features.length + 2).padStart(3, '0')}`;
      hit.forEach((c) => { c.acceptedBy = id; });
      state.features.push({ id, name: p.name, status: '有効', summary: p.summary ?? undefined, entries: hit.reduce((n, c) => n + c.entries.length, 0), include: hit.length, exclude: 0, fromAnalysis: true });
      return { id, name: p.name, entries: hit.reduce((n, c) => n + c.entries.length, 0) };
    },
    'features.list': () => ({ items: state.features }),
    'features.rename': (p: { id: string; name: string }) => { const f = state.features.find((x) => x.id === p.id); if (!f) throw new MockError('E_BAD_REQUEST', '機能が台帳にありません'); f.name = p.name; return { id: f.id, name: f.name, entries: f.entries }; },
    'qa.list': (): QaListResult => ({ items: state.qa, counts: counts() }),
    'qa.decide': (p: DecideRequest) => {
      const q = state.qa.find((x) => x.id === p.id);
      if (!q) throw new MockError('E_BAD_REQUEST', '協議事項が台帳にありません');
      const id = `${q.id}-${p.alt}`;
      if (!q.alternatives.some((a) => a.id === id)) throw new MockError('E_BAD_REQUEST', `案 ${id} がありません`);
      q.status = '決定'; q.decision = { alternative: id, by: p.by ?? '（模擬）', at: p.at ?? '2026-11-08' }; q.needsReview = undefined;
      q.alternatives = q.alternatives.map((a) => ({ ...a, outcome: a.id === id ? '採用' : '不採用' }));
      return { id: q.id, alternative: id, repointed: [] };
    },
    'qa.answer': (p: QaAnswerRequest) => {
      const q = mockQ(p.id);
      if (!p.answer.trim()) throw new MockError('E_BAD_REQUEST', '回答の文を入力してください');
      if (q.status === '決定' || q.status === '取り下げ') throw new MockError('E_BAD_REQUEST', `${q.id} は${q.status}なので回答を書き換えられません`);
      q.answer = p.answer.trim(); q.answeredBy = p.by ?? '（模擬）'; q.answeredAt = p.at ?? '2026-11-08';
      q.status = q.alternatives.length === 0 ? '回答済み（決定不要）' : q.status === '未回答' || q.status === '保留' ? '案提示・決定待ち' : q.status;
      return { id: q.id, status: q.status };
    },
    'qa.proceed': (p: QaProceedRequest) => {
      const q = mockQ(p.id);
      if (q.alternatives.length > 0) throw new MockError('E_BAD_REQUEST', `${q.id} には案があります。採用案を決めるか、取り下げてください`);
      if (q.status === '決定' || q.status === '取り下げ' || q.status === '回答済み（決定不要）') throw new MockError('E_BAD_REQUEST', `${q.id} はすでに${q.status}です`);
      q.status = '回答済み（決定不要）'; q.statusNote = p.reason?.trim() ? `追加回答なしで進める: ${p.reason.trim()}` : '追加回答なしで進める';
      return { id: q.id, status: q.status };
    },
    'qa.defer': (p: QaDeferRequest) => {
      const q = mockQ(p.id);
      if (!p.reason.trim()) throw new MockError('E_BAD_REQUEST', '保留の理由を入力してください');
      q.status = '保留'; q.deferredReason = p.reason.trim(); q.deferredUntil = p.until ?? undefined;
      return { id: q.id, status: q.status };
    },
    'qa.withdraw': (p: QaWithdrawRequest) => {
      const q = mockQ(p.id);
      if (!p.reason.trim()) throw new MockError('E_BAD_REQUEST', '取り下げの理由を入力してください');
      if (q.status === '決定' || q.status === '取り下げ') throw new MockError('E_BAD_REQUEST', `${q.id} はすでに${q.status}です`);
      q.status = '取り下げ'; q.withdrawnReason = p.reason.trim();
      return { id: q.id, status: q.status };
    },
    'qa.reopen': (p: QaReopenRequest) => {
      const q = mockQ(p.id);
      if (!p.reason.trim()) throw new MockError('E_BAD_REQUEST', '再協議の理由を入力してください');
      if (q.status !== '取り下げ' && q.status !== '保留') throw new MockError('E_BAD_REQUEST', `${q.id} は「${q.status}」なので再協議に戻せません`);
      q.status = q.alternatives.length > 0 ? '案提示・決定待ち' : '未回答'; q.withdrawnReason = undefined; q.deferredReason = undefined; q.deferredUntil = undefined;
      return { id: q.id, status: q.status };
    },
    'qa.alt_add': (p: QaAltAddRequest) => {
      const q = mockQ(p.id);
      if (!p.summary.trim()) throw new MockError('E_BAD_REQUEST', '案の内容を入力してください');
      if (q.status === '決定' || q.status === '取り下げ') throw new MockError('E_BAD_REQUEST', `${q.id} は${q.status}なので案を足せません`);
      const letter = String.fromCharCode('A'.charCodeAt(0) + q.alternatives.length);
      q.alternatives.push({ id: `${q.id}-${letter}`, letter, summary: p.summary.trim(), outcome: '未決', pros: p.pros ?? undefined, cons: p.cons ?? undefined });
      if (q.status === '未回答' || q.status === '保留' || q.status === '回答済み（決定不要）') q.status = '案提示・決定待ち';
      return { id: q.id, alt: `${q.id}-${letter}`, letter };
    },
    'qa.release': (p: QaReleaseRequest) => {
      const q = p.q ? mockQ(p.q) : undefined;
      if (!q || q.blockingItems.length === 0 || !['決定', '回答済み（決定不要）', '取り下げ'].includes(q.status)) throw new MockError('E_BAD_REQUEST', '解除できるアイテムがありません');
      const released = [...q.blockingItems]; q.blockingItems = [];
      return { released };
    },
    'sweep.run': () => ({
      findings: state.qa.filter((q) => q.status === '未回答' && (q.elapsedDays ?? 0) >= 14).map((q) => ({ code: 'S_LONG_OPEN', label: '長く未決の協議', severity: '情報', subject: q.id, message: `${q.id} は ${q.elapsedDays} 日、未決です（未回答）` })),
      analysed: true, warnings: 0, infos: state.qa.filter((q) => q.status === '未回答' && (q.elapsedDays ?? 0) >= 14).length,
    }),
    'ripple.get': (p: RippleRequest) => {
      const q = mockQ(p.id);
      const open = q.status === '未回答' || q.status === '案提示・決定待ち';
      const concluded = q.status === '決定' || q.status === '回答済み（決定不要）';
      const judged = (x: QaItem, y: QaItem) => x.related.some((r) => r.to === y.id);
      const pair = (x: QaItem, y: QaItem) => ({ subject: x.id, source: y.id, via: '同じ機能', feature: x.refs.find((f) => y.refs.includes(f))!, sourceStatus: y.status, sourceOn: '2026-11-06' });
      const common = (x: QaItem, y: QaItem) => x.id !== y.id && x.refs.some((f) => y.refs.includes(f)) && !judged(x, y);
      const pairs = open ? state.qa.filter((y) => (y.status === '決定' || y.status === '回答済み（決定不要）') && common(q, y)).map((y) => pair(q, y))
        : concluded ? state.qa.filter((x) => (x.status === '未回答' || x.status === '案提示・決定待ち') && common(x, q)).map((x) => pair(x, q)) : [];
      return { id: q.id, direction: open ? 'open' : 'concluded', pairs, items: [], analysed: false };
    },
    'qa.relate': (p: QaRelateRequest) => {
      const q = mockQ(p.id);
      if (p.id === p.to) throw new MockError('E_BAD_REQUEST', '関連の相手が自分自身です');
      const other = mockQ(p.to);
      if (p.kind === '付随解決') {
        if (q.alternatives.length > 0) throw new MockError('E_BAD_REQUEST', `${q.id} には案があります。採用案を決めるか取り下げてください`);
        q.status = '回答済み（決定不要）'; q.statusNote = `付随解決: ${other.id}`;
      } else if (p.kind === '重複') { q.status = '取り下げ'; q.withdrawnReason = `重複: ${other.id}`; }
      else if (p.kind !== '関連' && p.kind !== '関係なし') throw new MockError('E_BAD_REQUEST', `関連の種類が正しくありません: ${p.kind}`);
      q.related = [...q.related.filter((r) => r.to !== p.to), { to: p.to, kind: p.kind, by: '（模擬）', at: '2026-11-08T12:00:00+09:00', note: p.note ?? undefined }];
      return { id: q.id, status: q.status };
    },
    'qa.add': (p: QaAddRequest) => {
      if (!p.title.trim()) throw new MockError('E_BAD_REQUEST', '協議の見出しを入力してください');
      const id = `Q2611_${String(state.qa.length + 100).padStart(3, '0')}`;
      state.qa.push({ id, title: p.title.trim(), status: '未回答', question: p.question ?? undefined, askedBy: '（模擬）', askedAt: '2026-11-08', elapsedDays: 0, parent: p.parent ?? undefined, alternatives: [], refs: p.refs ?? [], related: [], reflectedBy: [], changes: [], blockingItems: [] });
      return { id };
    },
    'qa.reflect': (p: QaReflectRequest) => {
      const q = mockQ(p.id);
      if (q.status !== '決定') throw new MockError('E_BAD_REQUEST', `${q.id} は「${q.status}」です（決定済みの協議だけ反映できます）`);
      if (q.reflectedBy.length > 0) throw new MockError('E_BAD_REQUEST', 'すでに反映するアイテムがあります');
      if (q.changes.length === 0) throw new MockError('E_BAD_REQUEST', `${q.id} は、終わっていない変更要求に結び付いていません`);
      const item = `${p.cr ?? q.changes[0]}-09`;
      q.reflectedBy = [item];
      return { item, cr: p.cr ?? q.changes[0] };
    },
    'qa.link': (p: { cr: string; q: string }) => { const q = state.qa.find((x) => x.id === p.q); if (q && !q.changes.includes(p.cr)) q.changes.push(p.cr); return { done: true }; },
    'qa.wait': (p: { item: string; q: string }) => { const q = state.qa.find((x) => x.id === p.q); if (q && !q.blockingItems.includes(p.item)) q.blockingItems.push(p.item); return { done: true }; },
    'cr.list': () => state.crs,
    'verify.check': (p: VerifyCrRequest): VerifyCrResult => {
      const cr = state.crs.items.find((c) => c.id === p.cr);
      if (!cr) throw new MockError('E_NOT_FOUND', `変更要求が台帳にありません: ${p.cr}`);
      const r = state.verify[p.cr];
      if (!r) return { cr: p.cr, problem: 'no_targets', runsConfigured: true, units: [], affectedUnits: 0, affectedPoints: 0, directPoints: 0, plan: [], manualOnly: [], runsButNotObserve: [], excess: 0, fallback: [], findings: [], proposals: [] };
      const have = new Set(cr.items.map((i) => i.summary));
      return { ...r, proposals: r.proposals.filter((x) => !have.has(x.summary)) };
    },
    'verify.apply': (p: VerifyCrRequest) => {
      const cr = state.crs.items.find((c) => c.id === p.cr);
      const r = state.verify[p.cr];
      if (!cr || !r) throw new MockError('E_BAD_REQUEST', '「対象」に振り分けた関数がありません');
      const have = new Set(cr.items.map((i) => i.summary));
      const added = r.proposals.filter((x) => !have.has(x.summary)).map((x) => {
        const id = `${cr.id}-${String(cr.items.length + 1).padStart(2, '0')}`;
        cr.items.push({ id, summary: x.summary, status: '未着手', kind: x.kind });
        return { id, kind: x.kind, summary: x.summary };
      });
      return { added };
    },
    // 0.77A・0.78A: アイテムの操作と変更要求の閉じ方（規則は本物の Core。ここは画面を動かすだけの簡易版）
    'item.apply': (p: { action: string; ids: string[]; to?: string | null; method?: string | null; reason?: string | null }) => {
      const cr = state.crs.items.find((c) => c.items.some((i) => p.ids.includes(i.id)));
      if (!cr || p.ids.length === 0) throw new MockError('E_BAD_REQUEST', 'アイテムを選んでください');
      const its = cr.items.filter((i) => p.ids.includes(i.id));
      if (p.action === 'verify' && its.some((i) => !(i.status === '実装済み' || i.status === 'テスト済み' || (p.method === '整理' && i.status === '未着手'))))
        throw new MockError('E_BAD_REQUEST', '確認済みにできない状態のアイテムがあります');
      if (p.action === 'status' && p.to === '対象外' && !p.reason) throw new MockError('E_BAD_REQUEST', '対象外には理由を 1 行残してください');
      for (const i of its) { i.status = p.action === 'verify' ? '確認済み' : p.to!; i.method = p.action === 'verify' ? p.method ?? undefined : undefined; }
      cr.blockers = cr.items.filter((i) => i.status !== '確認済み' && i.status !== '対象外').map((i) => `アイテム ${i.id}（${i.status}）`);
      return { count: its.length, ids: its.map((i) => i.id) };
    },
    'cr.close': (p: { id: string; mode: string; carryTo?: string | null; reason?: string | null }) => {
      const cr = state.crs.items.find((c) => c.id === p.id)!;
      if (p.mode === 'close' && cr.blockers.length > 0) throw new MockError('E_BAD_REQUEST', `完了判定を満たしていません（${cr.blockers.length} 件）`);
      if (p.mode === 'force' && !p.reason) throw new MockError('E_BAD_REQUEST', '強制して閉じるときは理由を残してください');
      const forced = p.mode === 'force';
      Object.assign(cr, { status: '完了', blockers: [], closedAt: '2026-11-08T10:00:00+09:00', closedForced: forced, closedNote: p.mode === 'carry' ? `持ち越し: ${p.carryTo}` : p.reason ?? undefined });
      return { status: '完了', forced, note: cr.closedNote };
    },
    'cr.cancel': (p: { id: string; reason: string }) => { const cr = state.crs.items.find((c) => c.id === p.id)!; Object.assign(cr, { status: '中止', blockers: [], closedAt: '2026-11-08T10:00:00+09:00', closedNote: p.reason }); return { done: true }; },
    'cr.reopen': (p: { id: string; reason: string }) => { const cr = state.crs.items.find((c) => c.id === p.id)!; Object.assign(cr, { status: '対応中', closedAt: undefined, closedForced: false, closedNote: undefined, blockers: cr.items.filter((i) => i.status !== '確認済み' && i.status !== '対象外').map((i) => `アイテム ${i.id}（${i.status}）`) }); return { done: true }; },
    // 0.80A: 振り分け（規則は本物の Core の ImpactOps.Screen。ここは画面を動かすだけの簡易版）
    'screen.list': (p: { cr: string }): ScreenListResult => {
      const cr = state.crs.items.find((c) => c.id === p.cr);
      if (!cr) throw new MockError('E_NOT_FOUND', `変更要求が台帳にありません: ${p.cr}`);
      const r = state.screen[p.cr] ?? { cr: p.cr, status: cr.status, closed: false, canRun: false, runs: 0, problem: 'no_runs', budget: 0, decided: 0, candidates: [], starts: [] };
      const closed = cr.status === '完了' || cr.status === '中止';
      return { ...r, status: cr.status, closed, canRun: r.canRun && !closed, decided: r.candidates.filter((c) => c.inBudget && c.decision).length };
    },
    'screen.decide': (p: { cr: string; run: number; ranks: number[]; decision: string; reason?: string | null; summary?: string | null; kind?: string | null }) => {
      const cr = state.crs.items.find((c) => c.id === p.cr)!;
      const r = state.screen[p.cr];
      if (!r || cr.status === '完了' || cr.status === '中止') throw new MockError('E_BAD_REQUEST', `${p.cr} は振り分けできません`);
      if (p.ranks.length === 0) throw new MockError('E_BAD_REQUEST', '候補を選んでください');
      if (p.decision === '対象外' && !p.reason?.trim()) throw new MockError('E_BAD_REQUEST', '対象外には理由を 1 行残してください');
      const picked = r.candidates.filter((c) => p.ranks.includes(c.rank));
      const numbered = picked.find((c) => c.item);
      if (numbered) throw new MockError('E_BAD_REQUEST', `この候補はすでに ${numbered.item} として附番済みです`);
      const outcomes = picked.map((c) => {
        const replaced = !!c.decision;
        let item: string | undefined;
        if (p.decision === '対象') {
          item = `${cr.id}-${String(cr.items.length + 1).padStart(2, '0')}`;
          cr.items.push({ id: item, summary: p.summary?.trim() || `${c.name} を変更する`, status: '未着手', kind: p.kind ?? '変更箇所' });
          cr.blockers = cr.items.filter((i) => i.status !== '確認済み' && i.status !== '対象外').map((i) => `アイテム ${i.id}（${i.status}）`);
        }
        Object.assign(c, { decision: p.decision, item, reason: p.decision === '対象外' ? p.reason!.trim() : p.reason?.trim() || undefined });
        return { rank: c.rank, decision: p.decision, item, replaced };
      });
      return { outcomes };
    },
    // 0.81A: 起点を指定すると、変更要求の起点も置き換える（語 zzz… は合わない = 本体の「起点に合う関数がありません」）
    'impact.run': (p: { cr: string; starts?: { kind: string; value: string; label: string }[] | null }) => {
      const r = state.screen[p.cr];
      if (!r) throw new MockError('E_NOT_FOUND', `変更要求が台帳にありません: ${p.cr}`);
      if (p.starts) {
        if (p.starts.length === 0) throw new MockError('E_BAD_REQUEST', '起点がありません。語か機能を 1 つ以上指定してください');
        if (p.starts.every((x) => x.value.startsWith('zzz'))) throw new MockError('E_NOT_FOUND', '起点に合う関数がありません。語を変えるか、機能を起点にしてください');
        r.starts = p.starts;
        r.canRun = true;
        const sc = (rank: number, name: string, inBudget: boolean, why: string): ScreenCandidateInfo => ({ rank, name, file: `src/FocusCoach.Core/${name.split('.')[0]}.cs`, score: 10 - rank, dist: 1, inBudget, why });
        if (r.candidates.length === 0) r.candidates = [sc(1, 'TaskLog.Purge', true, '名前に起点の語'), sc(2, 'TaskLog.Save', true, '呼び出しの距離 1'), sc(3, 'Settings.Retention', false, '共有するデータ')];
        r.budget = r.candidates.filter((c) => c.inBudget).length;
      } else if (!r.canRun) throw new MockError('E_BAD_REQUEST', `${p.cr} には起点が記録されていません`);
      const run = (r.run ?? 0) + 1;
      r.candidates = r.candidates.map((c) => ({ ...c, decision: undefined, item: undefined, reason: undefined, prev: c.decision ?? c.prev, prevItem: c.decision ? c.item : c.prevItem, prevRun: c.decision ? r.run : c.prevRun }));
      Object.assign(r, { run, runs: r.runs + 1, problem: undefined });
      return { run, total: 40, budget: r.budget, stored: r.candidates.length, level: '良好', cochange: '共変更: git の履歴から' };
    },
    'screen.undo': (p: { cr: string; run: number; ranks: number[] }) => {
      const r = state.screen[p.cr];
      if (!r) throw new MockError('E_BAD_REQUEST', '候補がありません');
      const sel = r.candidates.filter((c) => p.ranks.includes(c.rank));
      if (sel.length === 0) throw new MockError('E_BAD_REQUEST', '候補を選んでください');
      const numbered = sel.find((c) => c.item);
      if (numbered) throw new MockError('E_BAD_REQUEST', `この候補はすでに ${numbered.item} として附番済みです`);
      if (sel.some((c) => !c.decision)) throw new MockError('E_BAD_REQUEST', 'まだ決めていません（未決の候補は戻せません）');
      for (const c of sel) Object.assign(c, { decision: undefined, reason: undefined });
      return { count: sel.length };
    },
    'impact.hits': (p: { words: string[]; features: string[] }) => ({
      words: p.words.map((w) => { const total = w.startsWith('zzz') ? 0 : w.toLowerCase() === 'get' ? 31 : w.length; return { word: w, total, name: total, body: 0, samples: [], tooBroad: total > 25, narrower: total > 25 ? [{ word: 'CardStore', total: 7 }, { word: 'CardView', total: 4 }] : [] }; }),
      features: p.features.map((id) => ({ id, name: state.features.find((f) => f.id === id)?.name ?? id, functions: 6 })),
      tooBroadAt: 25, warnAt: 13, recommendedMax: 8,
    }),
    'impact.suggest': (p: { text: string }) => {
      const words = [...new Set(p.text.match(/[A-Za-z][A-Za-z0-9]{2,}/g) ?? [])];
      return { words: words.map((w) => ({ word: w, total: w.length, name: w.length, body: 0, samples: [], tooBroad: false, narrower: [] })), candidates: words.length, noMatch: 0, tooBroad: 0 };
    },
    'map.model': (): MapResult => mockMap(),
  };
}
