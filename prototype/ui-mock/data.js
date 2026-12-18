// UI モックの架空データ（FocusCoach 題材。samples/ledger-focuscoach を広げたもの）。記号名・経緯は架空。
const TODAY = '2026-11-20';   // モックの基準日（経過日数の計算に使う）

const ST_ICON = {
  '未着手': '○', '協議待ち': '⏸', '実装済み': '◐', 'テスト済み': '◕', '確認済み': '✔', '要確認': '⚠', '対象外': '⊘',
  '未回答': '？', '案提示・決定待ち': '⚖', '決定': '✔', '回答済み（決定不要）': '✓', '保留': '⏸', '取り下げ': '⊘',
  '合格': '✔', '不合格': '✖', '未実施': '○',
  '起票': '○', '洗い出し中': '◐', '対応中': '◕', '完了': '✔', '中止': '⊘',
};
const ST_CLASS = {
  '未着手': 'todo', '協議待ち': 'wait', '実装済み': 'impl', 'テスト済み': 'tested', '確認済み': 'done', '要確認': 'warn', '対象外': 'skip',
  '未回答': 'qopen', '案提示・決定待ち': 'qwait', '決定': 'done', '回答済み（決定不要）': 'done', '保留': 'hold', '取り下げ': 'skip',
  '合格': 'done', '不合格': 'bad', '未実施': 'todo',
  '起票': 'todo', '洗い出し中': 'impl', '対応中': 'tested', '完了': 'done', '中止': 'skip',
};

// ---- 機能 F ----
const FEATURES = [
  { id: 'F2611_001', name: '再開カードの表示', doc: 'なし', origin: '逆解析', entry: 'MainWindow.Begin_Click', drift: 0 },
  { id: 'F2611_002', name: 'サブタスクを次へ進める', doc: '未確認', origin: '逆解析', entry: 'MainWindow.Advance_Click', drift: 0 },
  { id: 'F2611_003', name: '開始準備（目的とサブタスクの入力）', doc: 'あり', origin: '逆解析', entry: 'PrepDialog.Open', drift: 0 },
  { id: 'F2611_004', name: '割り込み対応（しおり・出口カード）', doc: '食い違いの疑い', origin: '文書', entry: 'MainWindow.Break_Click', drift: 0 },
  { id: 'F2611_005', name: 'コンパクト表示の切り替え', doc: 'なし', origin: '逆解析', entry: 'MainWindow.MiniView_Click', drift: 1 },
  { id: 'F2611_006', name: '画面言語の切り替え（日本語・英語）', doc: 'あり', origin: '逆解析', entry: 'MainWindow.Language_Click', drift: 0 },
  { id: 'F2611_007', name: '作業ログの保存', doc: 'なし', origin: '手動', entry: 'Log.Write', drift: 0 },
];

// ---- 検査事項 T（result は取り込んだ自動のテスト結果、verif は人の確認）----
const TESTS = [
  { id: 'T2611_001', f: 'F2611_001', aspect: '境界', stmt: '中断前のサブタスクが 0 件のとき、再開カードを出さず通常の開始画面にする', existing: { name: 'ReturnPanelTests.Build_NoSubtasks_ReturnsNull', cert: '推定' }, result: '合格', verif: null },
  { id: 'T2611_002', f: 'F2611_001', aspect: '外部入出力', stmt: '再開カードの表示内容が画面の言語切り替えに従う', existing: null, result: null, verif: { by: 'sample-user', at: '2026-11-05', method: '実機', result: '合格' } },
  { id: 'T2611_003', f: 'F2611_001', aspect: '異常', stmt: '前回の実行状態ファイルが壊れているとき、エラーを出さず新規開始にする', existing: null, result: null, verif: null },
  { id: 'T2611_004', f: 'F2611_002', aspect: '分岐', stmt: '最後のサブタスクで「次へ」を押すと完了画面に進む', existing: { name: 'StateUpdaterTests.Next_LastSubtask_Completes', cert: '確実' }, result: '合格', verif: null },
  { id: 'T2611_005', f: 'F2611_002', aspect: '境界', stmt: 'サブタスクが 1 件だけのとき「次へ」が完了として扱われる', existing: null, result: null, verif: null },
  { id: 'T2611_006', f: 'F2611_003', aspect: '分岐', stmt: '目的が空のときは開始できない', existing: { name: 'PrepTests.Start_EmptyPurpose_Disabled', cert: '確実' }, result: '合格', verif: null },
  { id: 'T2611_007', f: 'F2611_003', aspect: '異常', stmt: 'サブタスクの入力が 50 件を超えたときに警告する', existing: { name: 'PrepTests.Subtasks_Over50_Warns', cert: '確実' }, result: '不合格', verif: null },
  { id: 'T2611_008', f: 'F2611_005', aspect: '状態', stmt: 'コンパクト表示から戻したとき、直前のウィンドウ位置に戻る', existing: { name: 'WindowTests.Compact_RestoresPosition', cert: '推定' }, result: '合格', verif: null },
  { id: 'T2611_009', f: 'F2611_006', aspect: '設定', stmt: '選んだ言語が再起動後も保持される', existing: { name: 'SettingsTests.Language_Persists', cert: '確実' }, result: '合格', verif: null },
  { id: 'T2611_010', f: 'F2611_006', aspect: '外部入出力', stmt: '画面のすべての文言が言語切り替えに従う', existing: { name: 'DictTests.AllKeysTranslated', cert: '確実' }, result: '未実施', verif: null },
  { id: 'T2611_011', f: 'F2611_007', aspect: '異常', stmt: 'ログファイルに書き込めないときも本体の動作を止めない', existing: { name: 'LogTests.WriteFails_DoesNotThrow', cert: '確実' }, result: '合格', verif: null },
];

// ---- 協議事項 Q ----
const QS = [
  { id: 'Q2611_001', title: '中断理由をどこに見せるか', status: '決定', who: 'プロダクト責任者', asked: '2026-11-05', parent: null, refs: ['F2611_001'], src: 'FC_QA_sample.xlsx / Q&A / 行 4 / No 1',
    alts: [
      { id: 'Q2611_001-A', summary: 'カード本体に常に表示する', pros: '見落とさない', cons: 'カードが縦に長くなり compact 表示に収まらない', outcome: '不採用', why: 'compact 表示に収まらない' },
      { id: 'Q2611_001-B', summary: '1 行の要約を常に出し、全文は展開したときだけ', pros: 'compact に収まる。必要なときに全文を読める', cons: '展開の操作が 1 つ増える', outcome: '採用' }],
    decision: 'Q2611_001-B' },
  { id: 'Q2611_002', title: '中断理由の入力を必須にするか', status: '未回答', who: 'プロダクト責任者', asked: '2026-11-06', parent: 'Q2611_001', refs: ['F2611_001'], src: 'FC_QA_sample.xlsx / Q&A / 行 7 / No 1-1', alts: [], decision: null,
    pendingAlts: [
      { id: 'Q2611_002-A', summary: '必須にする', pros: '理由が必ず残る', cons: '急いで止めたいときに手間になる' },
      { id: 'Q2611_002-B', summary: '任意にする（空でも一時停止できる）', pros: '止める操作が軽い', cons: '理由が空のまま残ることがある' }] },
  { id: 'Q2611_003', title: '割り込み時のしおりを自動で作るか', status: '案提示・決定待ち', who: '利用者代表', asked: '2026-11-08', parent: null, refs: ['F2611_004'], src: 'FC_QA_sample.xlsx / Q&A / 行 8 / No 2',
    alts: [
      { id: 'Q2611_003-A', summary: '自動で作る', pros: '手間がない', cons: '内容が粗い。不要なしおりが増える', outcome: '未決' },
      { id: 'Q2611_003-B', summary: '手動で作る', pros: '必要なものだけ残る', cons: '割り込まれた瞬間は操作する余裕がない', outcome: '未決' },
      { id: 'Q2611_003-C', summary: '自動で作り、あとで編集できる', pros: '手間がなく、必要なら直せる', cons: '編集画面を足すことになる', outcome: '未決' }],
    decision: null },
  { id: 'Q2611_004', title: '英語の文言を外部に翻訳依頼するか', status: '保留', who: '開発', asked: '2026-11-09', parent: null, refs: ['F2611_006'], src: 'FC_QA_sample.xlsx / Q&A / 行 12 / No 3', alts: [], decision: null, until: '2026-12-01' },
  { id: 'Q2611_005', title: '再開カードの文言の見直し時期', status: '回答済み（決定不要）', who: '利用者代表', asked: '2026-11-10', parent: null, refs: ['F2611_001'], src: 'FC_QA_sample.xlsx / Q&A / 行 13 / No 4', alts: [], decision: null },
  { id: 'Q2611_006', title: '作業ログの保存期間は何日か', status: '未回答', who: '利用者代表', asked: '2026-10-30', parent: null, refs: ['F2611_007', 'F2611_009'], src: 'FC_QA_sample.xlsx / Q&A / 行 14 / No 5', alts: [], decision: null },
  { id: 'Q2611_007', title: '開始準備のサブタスク数の上限', status: '取り下げ', who: '開発', asked: '2026-11-02', parent: null, refs: ['F2611_003'], src: 'FC_QA_sample.xlsx / Q&A / 行 15 / No 6', alts: [], decision: null },
];

// ---- 変更要求 C ----
const CRS = [
  { id: 'C2611_001', title: '再開カードに中断の理由を表示する', status: '対応中', ext: ['TICKET-42'], starts: ['機能 F2611_001'], qs: ['Q2611_001', 'Q2611_002', 'Q2611_003'],
    items: [
      { id: 'C2611_001-01', kind: '変更箇所', summary: 'ReturnPanel に中断理由を持たせる', f: 'F2611_001', status: '実装済み', waiting: [], decidedBy: 'Q2611_001-B', ev: 'コミット 1a2b3c4', anchor: 'T:FocusCoach.Core.ReturnPanel', hash: 'v1:77d2e0a9c351', drift: null,
        hist: [['2026-11-05 16:30', '未着手', '手動'], ['2026-11-12 17:10', '実装済み', 'コミット 1a2b3c4']] },
      { id: 'C2611_001-02', kind: '変更箇所', summary: '理由の入力欄を『一時停止』の操作に足す', f: 'F2611_001', status: '協議待ち', waiting: ['Q2611_002'], decidedBy: null, ev: '', anchor: 'M:FocusCoach.App.MainWindow.Break_Click', hash: 'v1:2b8d4f90a1c7', drift: null,
        hist: [['2026-11-05 16:31', '未着手', '手動'], ['2026-11-06 16:45', '協議待ち', '手動（Q2611_002 が未決）']] },
      { id: 'C2611_001-03', kind: '影響確認', summary: '言語切り替えで理由の文言が追従するか確かめる', f: 'F2611_001', status: '未着手', waiting: [], decidedBy: null, ev: '', test: 'T2611_002', hist: [['2026-11-05 16:33', '未着手', '手動']] },
      { id: 'C2611_001-04', kind: '変更箇所', summary: '割り込みのしおりに中断理由を連携する', f: 'F2611_004', status: '協議待ち', waiting: ['Q2611_003'], decidedBy: null, ev: '', anchor: 'T:FocusCoach.App.LeaveNote', hash: 'v1:c40e19b7a6d2', drift: null,
        hist: [['2026-11-08 11:00', '未着手', '手動'], ['2026-11-08 11:05', '協議待ち', '手動（Q2611_003 が未決）']] },
      { id: 'C2611_001-05', kind: '文書更新', summary: '操作ガイドに「中断理由」の説明を足す', f: 'F2611_001', status: '対象外', waiting: [], decidedBy: null, ev: '', reason: '操作ガイドは次回の更新でまとめて直す（TICKET-51）', hist: [['2026-11-05 16:34', '未着手', '手動'], ['2026-11-09 09:20', '対象外', '手動']] },
      { id: 'C2611_001-06', kind: '追加テスト', summary: '境界: 中断理由が空のときの表示', f: 'F2611_001', status: 'テスト済み', waiting: [], decidedBy: null, ev: 'テスト結果 run-0114', anchor: 'M:FocusCoach.Core.Tests.ReturnPanelTests.Build_EmptyReason_ShowsDefault', hash: 'v1:91e3a0c5d8b4', drift: null,
        hist: [['2026-11-10 14:00', '未着手', '手動'], ['2026-11-13 10:30', 'テスト済み', 'テスト結果 run-0114']] },
      { id: 'C2611_001-07', kind: '変更箇所', summary: 'compact 表示で 1 行の要約に切り替える', f: 'F2611_001', status: '確認済み', waiting: [], decidedBy: 'Q2611_001-B', ev: 'コミット 7c1d2e3', verified: 'sample-user / 2026-11-14 / 実機', anchor: 'M:FocusCoach.App.MainWindow.SwitchMiniView', hash: 'v1:5a77e2b0c914', drift: null,
        hist: [['2026-11-10 14:05', '未着手', '手動'], ['2026-11-13 18:00', '実装済み', 'コミット 7c1d2e3'], ['2026-11-14 12:00', '確認済み', '手動（実機）']] },
    ],
    screening: [
      { t: 'F2611_001', d: '対象', why: '起点そのもの', item: 'C2611_001-01' },
      { t: 'F2611_002', d: '対象外', why: '同じ実行状態（WorkState）を更新する', reason: '中断理由は中断時に記録するだけで、サブタスクを進める処理は変えない' },
      { t: 'T2611_002', d: '対象', why: '再開カードの表示内容を確かめる検査事項', item: 'C2611_001-03' },
    ] },
  { id: 'C2611_002', title: '言語切り替えを再起動なしで全画面に反映する', status: '洗い出し中', ext: ['TICKET-47'], starts: ['機能 F2611_006', 'キーワード「言語」'], qs: [], items: [], screening: [] },
];

// ---- 洗い出し候補（C2611_002 の振り分け用。解析が出した候補。確定前なので ID なし）----
const CANDS = [
  { k: 'k01', kind: '機能', name: 'F2611_006 画面言語の切り替え', sym: '機能 F2611_006', file: '—', d: 0, cert: '確実', why: '起点そのもの', chain: ['起点: 機能 F2611_006'], note: '' },
  { k: 'k02', kind: '関数', name: 'MainWindow.SwitchLanguage', sym: 'M:FocusCoach.App.MainWindow.SwitchLanguage', file: 'src/FocusCoach.App/MainWindow.xaml.cs', d: 1, cert: '確実', why: '入口 Language_Click から呼ばれる', chain: ['F2611_006', '← Language_Click（入口）', '→ SwitchLanguage'], note: '言語の切り替えの本体。再起動なし反映の中心になる見込み' },
  { k: 'k03', kind: '関数', name: 'Dict.Apply', sym: 'M:FocusCoach.Core.Dict.Apply(System.String)', file: 'src/FocusCoach.Core/Dict.cs', d: 1, cert: '確実', why: 'SwitchLanguage が呼ぶ（辞書の切り替え）', chain: ['SwitchLanguage', '→ Dict.Apply'], note: '' },
  { k: 'k04', kind: '関数', name: 'MainWindow.ApplyLanguageToUi', sym: 'M:FocusCoach.App.MainWindow.ApplyLanguageToUi', file: 'src/FocusCoach.App/MainWindow.xaml.cs', d: 1, cert: '確実', why: 'SwitchLanguage が呼ぶ（画面文字の更新）', chain: ['SwitchLanguage', '→ ApplyLanguageToUi'], note: '更新漏れの画面がないかが洗い出しの肝' },
  { k: 'k05', kind: '設定キー', name: 'ui.lang', sym: 'settings.json:ui.lang', file: 'settings.json', d: 1, cert: '確実', why: '同じデータ（ui.lang）を書く', chain: ['F2611_006', '書く → ui.lang'], note: '' },
  { k: 'k06', kind: 'ファイル', name: 'settings.json', sym: 'settings.json', file: 'settings.json', d: 1, cert: '確実', why: '同じデータ（設定ファイル）を書く', chain: ['F2611_006', '書く → settings.json'], note: '' },
  { k: 'k07', kind: '検査事項', name: 'T2611_009 選んだ言語が再起動後も保持される', sym: 'T2611_009', file: '—', d: 1, cert: '確実', why: '起点の機能の検査事項（設定）', chain: ['F2611_006', '← 検査 T2611_009'], note: '再起動なし反映でも保持の確認は要る' },
  { k: 'k08', kind: '文書', name: '操作ガイド「言語の切り替え」', sym: 'docs/guide.html#lang', file: 'docs/guide.html', d: 1, cert: '推定', why: 'キーワード「言語」が一致', chain: ['キーワード「言語」', '→ 文書の見出し'], note: '再起動が必要という記述があれば直す' },
  { k: 'k09', kind: '機能', name: 'F2611_001 再開カードの表示', sym: '機能 F2611_001', file: '—', d: 2, cert: '確実', why: '同じ設定キー ui.lang を読む', chain: ['F2611_006', '書く → ui.lang', '← 読む F2611_001'], note: '表示中のカードも切り替わるか' },
  { k: 'k10', kind: '機能', name: 'F2611_004 割り込み対応', sym: '機能 F2611_004', file: '—', d: 2, cert: '推定', why: '同じ辞書（Dict.T）を使う', chain: ['F2611_006', '→ Dict.Apply', '← Dict.T ← 出口カード'], note: '推定: 辞書の使い方から推測しただけ' },
  { k: 'k11', kind: '関数', name: 'ReturnPanel.Build', sym: 'M:FocusCoach.Core.ReturnPanel.Build', file: 'src/FocusCoach.Core/ReturnPanel.cs', d: 2, cert: '確実', why: 'Dict.T を呼ぶ（文言を作る）', chain: ['Dict.Apply', '← Dict.T', '← ReturnPanel.Build'], note: '' },
  { k: 'k12', kind: '関数', name: 'LeaveNote.Show', sym: 'M:FocusCoach.App.LeaveNote.Show', file: 'src/FocusCoach.App/LeaveNote.cs', d: 2, cert: '確実', why: 'Dict.T を呼ぶ（文言を作る）', chain: ['Dict.Apply', '← Dict.T', '← LeaveNote.Show'], note: '' },
  { k: 'k13', kind: '関数', name: 'NotifyArea.UpdateMenuText', sym: 'M:FocusCoach.App.NotifyArea.UpdateMenuText', file: 'src/FocusCoach.App/NotifyArea.cs', d: 2, cert: '推定', why: 'LanguageChanged イベントを購読している（購読元は静的に追えない）', chain: ['SwitchLanguage', '→ LanguageChanged（イベント）', '← 購読 NotifyArea'], note: 'トレイのメニューは再起動なしで切り替わるか要確認' },
  { k: 'k14', kind: '検査事項', name: 'T2611_010 画面のすべての文言が言語切り替えに従う', sym: 'T2611_010', file: '—', d: 2, cert: '確実', why: '起点の機能の検査事項（外部入出力）', chain: ['F2611_006', '← 検査 T2611_010'], note: '最新の結果は未実施' },
  { k: 'k15', kind: '関数', name: 'Dict.T', sym: 'M:FocusCoach.Core.Dict.T(System.String)', file: 'src/FocusCoach.Core/Dict.cs', d: 2, cert: '確実', why: 'Dict.Apply が呼ぶ', chain: ['Dict.Apply', '→ Dict.T'], note: '', hub: '共有関数: 6 か所から呼ばれる' },
  { k: 'k16', kind: '関数', name: 'Log.Write', sym: 'M:FocusCoach.Core.Log.Write', file: 'src/FocusCoach.Core/Log.cs', d: 3, cert: '確実', why: 'Dict.Apply が呼ぶ（ログ出力）', chain: ['Dict.Apply', '→ Log.Write'], note: '', hub: '共有関数: 12 か所から呼ばれる' },
];

// ---- 呼び出しグラフ（機能候補のモック用。小さな合成）----
const CALLS = {
  'MainWindow.Begin_Click': ['Host.SendAsync', 'ReturnPanel.Build', 'ComebackHint.Show'],
  'MainWindow.Advance_Click': ['Host.SendAsync'],
  'MainWindow.Break_Click': ['Host.SendAsync', 'LeaveNote.Show', 'Bookmark.Save'],
  'MainWindow.Language_Click': ['MainWindow.SwitchLanguage'],
  'MainWindow.MiniView_Click': ['MainWindow.SwitchMiniView'],
  'MainWindow.Window_Closing': ['Host.Flush', 'Settings.Save'],
  'Autosave.Tick': ['Store.Save', 'Log.Write'],
  'Hotkey.OnF9': ['Host.SendAsync', 'Bookmark.Save'],
  'NotifyArea.OnClick': ['Host.Flush', 'MainWindow.Relayout'],
  'Host.SendAsync': ['StateUpdater.Apply', 'Store.Append', 'Log.Write'],
  'Host.Flush': ['Store.Save', 'Log.Write'],
  'StateUpdater.Apply': ['WorkState.With', 'Events.Make', 'Log.Write'],
  'WorkState.With': [],
  'Events.Make': ['Clock.Now'],
  'ReturnPanel.Build': ['WorkState.Checklist', 'Dict.T'],
  'WorkState.Checklist': [],
  'ComebackHint.Show': ['ReturnPanel.Build', 'Dict.T', 'Log.Write'],
  'LeaveNote.Show': ['Dict.T', 'Log.Write'],
  'Bookmark.Save': ['Store.Append', 'Dict.T'],
  'MainWindow.SwitchLanguage': ['Dict.Apply', 'Settings.Save', 'MainWindow.ApplyLanguageToUi'],
  'MainWindow.ApplyLanguageToUi': ['Dict.T'],
  'Dict.Apply': ['Dict.Load', 'Dict.T', 'Log.Write'],
  'Dict.Load': ['Json.Parse', 'File.Read'],
  'Dict.T': ['Dict.Lookup'],
  'Dict.Lookup': [],
  'MainWindow.SwitchMiniView': ['Settings.Save', 'MainWindow.Relayout'],
  'MainWindow.Relayout': [],
  'Settings.Save': ['Json.Serialize', 'File.WriteAtomic', 'Log.Write'],
  'Store.Append': ['Json.Serialize', 'File.WriteAtomic', 'Log.Write'],
  'Store.Save': ['Sql.Exec', 'Json.Serialize', 'Log.Write'],
  'Sql.Exec': ['Sql.Open', 'Sql.Prepare', 'Log.Write'],
  'Sql.Open': ['Path.Resolve'],
  'Sql.Prepare': [],
  'Log.Write': ['Log.Format', 'Log.Rotate', 'File.Append'],
  'Log.Format': ['Clock.Now'],
  'Log.Rotate': ['File.Move', 'Path.Resolve'],
  'File.Append': ['Path.Resolve'],
  'File.Read': ['Path.Resolve'],
  'File.WriteAtomic': ['Path.Resolve', 'File.Move', 'Retry.Run'],
  'File.Move': [],
  'Retry.Run': ['Clock.Now'],
  'Json.Serialize': ['Json.Escape'],
  'Json.Parse': ['Json.Escape'],
  'Json.Escape': [],
  'Path.Resolve': [],
  'Clock.Now': [],
};
const ENTRIES = [
  { fn: 'MainWindow.Begin_Click', kind: 'XAMLイベント', cert: '確実', guess: '作業を開始して再開カードを出す', fid: 'F2611_001' },
  { fn: 'MainWindow.Advance_Click', kind: 'XAMLイベント', cert: '確実', guess: 'サブタスクを次へ進める', fid: 'F2611_002' },
  { fn: 'MainWindow.Break_Click', kind: 'XAMLイベント', cert: '確実', guess: '作業を中断する（しおり・出口カード）', fid: 'F2611_004' },
  { fn: 'MainWindow.Language_Click', kind: 'XAMLイベント', cert: '確実', guess: '画面言語を切り替える', fid: 'F2611_006' },
  { fn: 'MainWindow.MiniView_Click', kind: 'XAMLイベント', cert: '確実', guess: 'コンパクト表示を切り替える', fid: 'F2611_005' },
  { fn: 'MainWindow.Window_Closing', kind: 'XAMLイベント', cert: '確実', guess: '終了時の保存', fid: null },
  { fn: 'Autosave.Tick', kind: '周期処理', cert: '推定', guess: '自動保存', fid: null },
  { fn: 'Hotkey.OnF9', kind: 'イベント購読', cert: '確実', guess: 'F9 で割り込みのしおりを作る', fid: null },
  { fn: 'NotifyArea.OnClick', kind: 'イベント購読', cert: '確実', guess: 'トレイから復帰する', fid: null },
];

// ---- 関係図（機能 × データ、機能 × 機能）----
const DATA_NODES = [
  { id: 'D1', name: 'WorkState（共有状態）', kind: '共有変数' },
  { id: 'D2', name: 'settings.json', kind: 'ファイル' },
  { id: 'D3', name: 'subtasks 表', kind: 'DBの表' },
  { id: 'D4', name: 'ui.lang', kind: '設定キー' },
  { id: 'D5', name: 'ui.compact', kind: '設定キー' },
  { id: 'D6', name: 'focus.log', kind: 'ファイル' },
];
const EDGES = [
  ['F2611_001', 'D1', '読む', '確実'], ['F2611_001', 'D2', '読む', '確認済み'], ['F2611_001', 'D4', '読む', '確実'],
  ['F2611_002', 'D1', '書く', '確実'], ['F2611_002', 'D3', '書く', '確実'],
  ['F2611_003', 'D1', '書く', '確実'], ['F2611_003', 'D3', '書く', '確実'],
  ['F2611_004', 'D1', '書く', '推定'], ['F2611_004', 'D3', '読む', '確実'],
  ['F2611_005', 'D5', '読む', '確実'], ['F2611_005', 'D2', '書く', '推定'],
  ['F2611_006', 'D4', '書く', '確実'], ['F2611_006', 'D2', '書く', '確実'],
  ['F2611_007', 'D6', '書く', '確実'],
  ['F2611_001', 'F2611_007', '呼び出し', '確実'], ['F2611_002', 'F2611_007', '呼び出し', '確実'], ['F2611_003', 'F2611_007', '呼び出し', '確実'],
  ['F2611_004', 'F2611_001', '呼び出し', '推定'], ['F2611_004', 'F2611_002', 'データ共有', '推定'],
];

// ---- Q&A 取り込みのサンプル表（列の対応の確認用）----
const SHEET = {
  cols: ['A', 'B', 'C', 'D', 'E', 'F', 'G', 'H'],
  head: ['No', '日付', '質問者', '質問', '回答者', '回答', '状態', '関連ID'],
  rows: [
    ['1', '2026-11-05', '利用者代表', '中断理由をどこに見せるか', 'プロダクト責任者', 'A/B のメリット・デメリットを回答済み', '決定', 'F2611_001'],
    ['1-1', '2026-11-06', '開発', '入力を必須にするか', '', '', '未回答', ''],
    ['2', '2026-11-08', '利用者代表', '割り込み時のしおりを自動で作るか', '開発', '案 A/B/C を回答済み', '案提示・決定待ち', 'F2611_004'],
    ['2-A', '', '', '（案）自動で作る', '', 'メリット: 手間がない / デメリット: 粗い', '', ''],
    ['2-B', '', '', '（案）手動で作る', '', 'メリット: 必要なものだけ / デメリット: 余裕がない', '', ''],
    ['3', '2026-11-09', '開発', '英語の文言を外部に翻訳依頼するか', '', '12/1 以降に再検討', '保留', 'F2611_006'],
    ['4', '2026-11-10', '利用者代表', '再開カードの文言の見直し時期', 'プロダクト責任者', '次の大きな改修のときに', '回答済', 'F2611_001'],
    ['5', '2026-10-30', '利用者代表', '作業ログの保存期間は何日か', '', '', '未回答', 'F2611_007, F2611_009'],
    ['6', '2026-11-02', '開発', '開始準備のサブタスク数の上限', '', '', '要確認', 'F2611_003'],
  ],
};
