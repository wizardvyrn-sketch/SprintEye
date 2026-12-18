import { useCallback, useEffect, useRef, useState } from 'react';
import type { WfCheckResult, WfImportResult, WfPromptResult, WfState } from '../contract.generated.ts';
import { Banner, useApp, useCommand } from '../hooks.tsx';
import { useLang } from '../i18n.tsx';
import { errorLine } from '../model.ts';
import { STEPS, baseName, canEnter, diagCounts, hasImported, parseViewpoints, refCounts, stepMark, suggestOutFile, suggestProject } from '../workflow.ts';
import type { StepId } from '../workflow.ts';

type GoScreen = 'overview' | 'map' | 'features' | 'discussions';
const PICK_MS = 10 * 60 * 1000;   // ダイアログは人が操作する間ずっと開く。時間切れにしない

/**
 * 「はじめる」: 台帳の作成から取り込みまでを、順に進める画面（spec 05 §5.9）。コマンドを手で打たずに、
 * ①プロジェクトを作る ②別の Claude に渡す指示（コピー） ③取り込みファイルを検査 ④取り込む ⑤確かめる。
 * フォルダ・ファイルは窓の標準のダイアログで選び（パスを手入力しない）、手順の進み具合は台帳の状態から導く。
 */
export function Workflow({ state, reload, go, onLedger }: { state: WfState | undefined; reload: () => void; go: (s: GoScreen) => void; onLedger: () => void }) {
  const { t } = useLang();
  const [step, setStep] = useState<StepId>(state?.ledger ? 'prompt' : 'project');
  const [check, setCheck] = useState<WfCheckResult | null>(null);
  const [file, setFile] = useState<string | null>(null);
  const [imported, setImported] = useState<WfImportResult | null>(null);
  const enter = (s: StepId) => { if (canEnter(s, state, check)) setStep(s); };
  // 台帳が無くなった（別の台帳に切り替えた）ら、検査の結果は捨てて最初へ
  const ledger = state?.ledger;
  const lastLedger = useRef(ledger);
  useEffect(() => {
    if (lastLedger.current !== ledger) { lastLedger.current = ledger; setCheck(null); setFile(null); setImported(null); }
  }, [ledger]);
  return (
    <section data-testid="workflow" id="workflow" aria-label={t('はじめる')}>
      <h1>{t('はじめる')}</h1>
      <p className="muted">{t('プロジェクトの台帳を作り、別の Claude が解析した結果を取り込むまでを、順に進めます。')}</p>
      <ol className="steps" aria-label={t('手順')}>
        {STEPS.map((s) => {
          const mark = stepMark(s.id, step, state, check);
          return (
            <li key={s.id} className={'stepitem ' + mark} data-step={s.id} data-mark={mark}>
              <button className="stepbtn" onClick={() => enter(s.id)} disabled={mark === 'locked' || !canEnter(s.id, state, check)} aria-current={step === s.id ? 'step' : undefined}>
                <span className="stepmark" aria-hidden="true">{mark === 'done' ? '✓' : ''}</span>{t(s.label)}
              </button>
            </li>
          );
        })}
      </ol>
      <div className="steppanel" data-panel={step}>
        {step === 'project' && <ProjectStep state={state} reload={reload} onLedger={() => { onLedger(); setStep('prompt'); }} next={() => enter('prompt')} />}
        {step === 'prompt' && state && <PromptStep state={state} next={() => enter('check')} />}
        {step === 'check' && state && (
          <CheckStep file={file} check={check} setFile={setFile} setCheck={(c) => { setCheck(c); setImported(null); }} back={() => enter('prompt')} next={() => enter('import')} />
        )}
        {step === 'import' && state && check && (
          <ImportStep file={file!} check={check} done={imported} reload={reload}
            onDone={(r) => { setImported(r); setCheck(null); reload(); setStep('done'); }}   /* 検査の結果は、取り込んだ時点で古くなる（捨てる。もう一度検査すれば「すでにある」と出る） */ back={() => enter('check')} />
        )}
        {step === 'done' && state && <DoneStep state={state} go={go} again={() => { setCheck(null); setFile(null); setImported(null); setStep('check'); }} />}
      </div>
    </section>
  );
}

// ---------------------------------------------------------------- 1. プロジェクトを作る

function ProjectStep({ state, reload, onLedger, next }: { state: WfState | undefined; reload: () => void; onLedger: () => void; next: () => void }) {
  const { t } = useLang();
  const { client, toast } = useApp();
  const { run, busy } = useCommand();
  const [folder, setFolder] = useState<string | null>(null);
  const [system, setSystem] = useState('');
  const [rootName, setRootName] = useState('app');
  const [more, setMore] = useState(!state?.ledger);
  const pick = async (purpose: 'source' | 'ledger') => {
    try { return (await client.call('host.pick_folder', { purpose }, { deadlineMs: PICK_MS })).path ?? null; }
    catch (e) { toast(errorLine(e, t), 'error'); return null; }
  };
  const pickSource = async () => {
    const p = await pick('source');
    if (!p) return;
    setFolder(p);
    setSystem((cur) => (cur.trim() === '' ? suggestProject(p) : cur));
  };
  const create = async () => {
    if (!folder) return;
    const r = await run('wf.init', { system: system.trim(), rootPath: folder, rootName: rootName.trim() || undefined }, t('台帳を作りました'));
    if (r) onLedger();
  };
  const open = async (dir: string) => {
    const r = await run('wf.open', { dir }, t('台帳を開きました'));
    if (r) onLedger();
  };
  const openByPick = async () => { const p = await pick('ledger'); if (p) await open(p); };
  const has = !!state?.ledger;
  return (
    <div data-testid="step-project" id="step-project">
      {has && state && (
        <div className="card wide" data-testid="current-project" id="current-project">
          <div className="label">{t('いまのプロジェクト')}</div>
          <div className="num small">{state.system}</div>
          {state.roots.map((r) => <div key={r.name} className="muted path">{t('ソース')} {r.name}: {r.path ?? '—'}{!r.reachable && <span className="pill warn"> {t('見つかりません')}</span>}</div>)}
          <div className="muted path" title={state.ledger ?? undefined}>{state.ledger}</div>
          <div className="actions"><button className="btn primary" onClick={next} data-action="to-prompt" id="act-to-prompt">{t('次へ（指示を作る）')}</button>
            <button className="btn" onClick={() => setMore((m) => !m)} data-action="toggle-more" id="act-toggle-more">{more ? t('閉じる') : t('別のプロジェクトを作る・台帳を開く')}</button></div>
        </div>
      )}
      {(more || !has) && (
        <div className="formgrid" data-testid="create-form" id="create-form">
          <h2>{t('新しいプロジェクトを作る')}</h2>
          <p className="muted">{t('ソースのあるフォルダを選びます。ソースには何も書きません（読むだけ）。台帳は、この PC の既定の場所に作ります。')}</p>
          <div className="field">
            <label>{t('ソースのフォルダ')}</label>
            <div className="inline">
              <button className="btn" onClick={() => void pickSource()} data-action="pick-source" id="act-pick-source">{t('フォルダを選ぶ…')}</button>
              <span className="path" data-testid="picked-source" id="picked-source">{folder ?? t('（まだ選んでいません）')}</span>
            </div>
          </div>
          <div className="field">
            <label htmlFor="wf-system">{t('プロジェクト名')}</label>
            <input id="wf-system" className="input" value={system} onChange={(e) => setSystem(e.target.value)} data-field="system" placeholder={t('例 FocusCoach')} />
          </div>
          <details className="field">
            <summary>{t('詳しい設定')}</summary>
            <label htmlFor="wf-root">{t('ソースの名前（取り込みファイルの root）')}</label>
            <input id="wf-root" className="input" value={rootName} onChange={(e) => setRootName(e.target.value)} data-field="root" />
            <p className="muted">{t('小文字の英数字・「_」「-」。ふつうは app のままで構いません。')}</p>
          </details>
          <div className="actions"><button className="btn primary" disabled={!folder || system.trim() === '' || busy} onClick={() => void create()} data-action="wf-init" id="act-wf-init">{t('台帳を作る')}</button></div>
        </div>
      )}
      {(more || !has) && !!state?.ledgers.length && (
        <div data-testid="ledger-list" id="ledger-list">
          <h2>{t('すでにある台帳を開く')}</h2>
          <ul className="list">
            {state.ledgers.filter((l) => l.dir !== state.ledger).map((l) => (
              <li key={l.dir} className="row"><span className="rowmain"><span className="title">{l.system}</span><span className="meta path">{l.dir}</span></span>
                <button className="btn small" disabled={busy} onClick={() => void open(l.dir)} data-action="wf-open" data-dir={l.dir}>{t('開く')}</button></li>
            ))}
          </ul>
        </div>
      )}
      {(more || !has) && <p><button className="btn small" onClick={() => void openByPick()} data-action="open-by-pick" id="act-open-by-pick">{t('台帳のフォルダを選んで開く…')}</button> <button className="btn small" onClick={reload}>{t('読み直す')}</button></p>}
    </div>
  );
}

// ---------------------------------------------------------------- 2. 別の Claude に渡す指示

function PromptStep({ state, next }: { state: WfState; next: () => void }) {
  const { t } = useLang();
  const { client, toast } = useApp();
  const [kind, setKind] = useState<'generate' | 'check'>('generate');
  const [manual, setManual] = useState<string[]>([]);
  const [view, setView] = useState('');
  const [out, setOut] = useState(() => suggestOutFile(state));
  const [res, setRes] = useState<WfPromptResult | null>(null);
  const [copied, setCopied] = useState(false);
  const seq = useRef(0);
  useEffect(() => {
    const my = ++seq.current;
    setCopied(false);
    const h = setTimeout(() => {
      client.call('wf.prompt', { kind, manualFiles: manual, viewpoints: parseViewpoints(view), outFile: out.trim() || undefined })
        .then((r) => { if (my === seq.current) setRes(r); }, (e) => { if (my === seq.current) toast(errorLine(e, t), 'error'); });
    }, 200);
    return () => clearTimeout(h);
  }, [client, kind, manual, view, out, toast, t]);
  const addManual = async () => {
    try {
      const r = await client.call('host.pick_files', { purpose: 'manual', multi: true }, { deadlineMs: PICK_MS });
      if (r.paths.length) setManual((m) => [...new Set([...m, ...r.paths.map(baseName)])]);
    } catch (e) { toast(errorLine(e, t), 'error'); }
  };
  const copy = async () => {
    if (!res) return;
    try { const r = await client.call('host.copy', { text: res.text }); if (r.done) { setCopied(true); toast(t('指示をコピーしました。別の Claude に貼り付けてください')); } else toast(t('コピーできませんでした。「ファイルに保存」を使ってください'), 'error'); }
    catch (e) { toast(errorLine(e, t), 'error'); }
  };
  const save = async () => {
    if (!res) return;
    try { const r = await client.call('host.save_text', { suggestedName: res.fileName, text: res.text }, { deadlineMs: PICK_MS }); if (r.path) toast(t('保存しました: {path}', { path: r.path })); }
    catch (e) { toast(errorLine(e, t), 'error'); }
  };
  return (
    <div data-testid="step-prompt" id="step-prompt">
      <h2>{t('別の Claude に渡す指示を作る')}</h2>
      <ol className="howto">
        <li>{t('下の指示をコピーして、ソースのあるアカウントで開いた Claude（Claude Code など）に貼り付けます。')}</li>
        <li>{t('Claude が「取り込みファイル」（.yml）を作ります。作り終えたら、点検用の指示で点検させます。')}</li>
        <li>{t('できたファイルを、この PC に持ってきて、次の手順で選びます。')}</li>
      </ol>
      <div className="segment" role="group" aria-label={t('指示の種類')}>
        <button className={'seg' + (kind === 'generate' ? ' on' : '')} onClick={() => setKind('generate')} data-kind="generate" aria-pressed={kind === 'generate'}>{t('作成の指示')}</button>
        <button className={'seg' + (kind === 'check' ? ' on' : '')} onClick={() => setKind('check')} data-kind="check" aria-pressed={kind === 'check'}>{t('点検の指示')}</button>
      </div>
      <div className="formgrid">
        <div className="field">
          <label>{t('手作業で整理した資料（開発タスク・影響個所など）')}</label>
          <div className="inline"><button className="btn" onClick={() => void addManual()} data-action="add-manual" id="act-add-manual">{t('資料を追加…')}</button>
            <span className="muted">{t('相手の Claude に読ませるファイルの名前を指示に書きます')}</span></div>
          {manual.length > 0 && (
            <ul className="chips" data-testid="manual-files" id="manual-files">
              {manual.map((m) => <li key={m} className="chip">{m} <button className="chipx" onClick={() => setManual((x) => x.filter((y) => y !== m))} aria-label={t('{name} を外す', { name: m })}>×</button></li>)}
            </ul>
          )}
        </div>
        <div className="field">
          <label htmlFor="wf-out">{t('相手が作るファイルの名前')}</label>
          <input id="wf-out" className="input" value={out} onChange={(e) => setOut(e.target.value)} data-field="out" />
        </div>
        <div className="field">
          <label htmlFor="wf-view">{t('追加の観点（1 行に 1 つ。任意）')}</label>
          <textarea id="wf-view" className="input" rows={2} value={view} onChange={(e) => setView(e.target.value)} data-field="viewpoints" placeholder={t('例 帳票への影響も探す')} />
        </div>
      </div>
      <div className="promptbox">
        <div className="promptbar">
          <strong>{kind === 'generate' ? t('作成の指示') : t('点検の指示')}</strong>
          <span className="spacer" />
          <button className="btn primary" disabled={!res} onClick={() => void copy()} data-action="copy-prompt" id="act-copy-prompt">{copied ? t('コピーしました ✓') : t('クリップボードにコピー')}</button>
          <button className="btn" disabled={!res} onClick={() => void save()} data-action="save-prompt" id="act-save-prompt">{t('ファイルに保存…')}</button>
        </div>
        <textarea className="input promptarea" readOnly rows={14} value={res?.text ?? ''} data-testid="prompt-text" id="prompt-text" aria-label={t('指示の本文')} />
      </div>
      <div className="actions"><button className="btn primary" onClick={next} data-action="to-check" id="act-to-check">{t('ファイルができた → 次へ（検査する）')}</button></div>
    </div>
  );
}

// ---------------------------------------------------------------- 3. ファイルを検査する

function CheckStep({ file, check, setFile, setCheck, back, next }: {
  file: string | null; check: WfCheckResult | null; setFile: (f: string | null) => void; setCheck: (c: WfCheckResult | null) => void; back: () => void; next: () => void;
}) {
  const { t, v } = useLang();
  const { client, toast } = useApp();
  const [busy, setBusy] = useState(false);
  const run = useCallback(async (f: string) => {
    setBusy(true);
    try { setCheck(await client.call('wf.check', { file: f })); }
    catch (e) { setCheck(null); toast(errorLine(e, t), 'error'); }
    finally { setBusy(false); }
  }, [client, setCheck, toast, t]);
  const pickFile = async () => {
    try {
      const r = await client.call('host.pick_files', { purpose: 'package', multi: false }, { deadlineMs: PICK_MS });
      if (r.paths[0]) { setFile(r.paths[0]); setCheck(null); await run(r.paths[0]); }
    } catch (e) { toast(errorLine(e, t), 'error'); }
  };
  const c = check ? diagCounts(check.diags) : null;
  return (
    <div data-testid="step-check" id="step-check">
      <h2>{t('取り込みファイルを検査する')}</h2>
      <p className="muted">{t('別の Claude が作ったファイルを選びます。形式・参照・ソースとの照合を調べるだけで、台帳には何も書きません。')}</p>
      <div className="actions">
        <button className="btn primary" onClick={() => void pickFile()} disabled={busy} data-action="pick-package" id="act-pick-package">{t('取り込みファイルを選ぶ…')}</button>
        {file && <button className="btn" onClick={() => void run(file)} disabled={busy} data-action="recheck" id="act-recheck">{t('もう一度検査する')}</button>}
        {file && <span className="path" title={file} data-testid="picked-file" id="picked-file">{baseName(file)}</span>}
      </div>
      {busy && <p className="muted">{t('検査しています…')}</p>}
      {check && c && (
        <div data-testid="check-result" id="check-result" data-importable={check.importable ? '1' : '0'}>
          <div className="cards">
            <div className={'card' + (c.error > 0 ? ' warn' : '')}><div className="num">{c.error}</div><div className="label">{t('エラー')}</div></div>
            <div className="card"><div className="num">{c.warning}</div><div className="label">{t('警告')}</div></div>
            {check.contents && <div className="card"><div className="num small">{t('機能 {f}・変更要求 {c}・アイテム {i}・協議 {q}', { f: check.contents.features, c: check.contents.changes, i: check.contents.items, q: check.contents.questions })}</div><div className="label">{t('ファイルの内容')}</div></div>}
          </div>
          {c.error > 0 && (
            <Banner tone="error">
              <span>{t('エラーがあるため取り込めません。ファイルを直して「もう一度検査する」を押してください。直すのが難しいときは、点検の指示を別の Claude に渡して直させます。')}</span>
              <button className="btn small" onClick={back} data-action="back-to-prompt" id="act-back-to-prompt">{t('指示へ戻る')}</button>
            </Banner>
          )}
          {check.importable && <Banner tone="info"><span>{t('エラーはありません。警告は取り込みを止めません。内容を確かめてから取り込みます。')}</span></Banner>}
          {check.diags.length > 0 && (
            <ul className="list diags" aria-label={t('検査の指摘')}>
              {check.diags.map((d, i) => (
                <li key={i} className="row" data-severity={d.severity}>
                  <span className="rowmain">
                    <span className="title"><span className={'pill ' + (d.severity === 'error' ? 'err' : d.severity === 'warning' ? 'warn' : 'info')}>{v(d.severity === 'error' ? 'エラー' : d.severity === 'warning' ? '警告' : '情報')}</span> {d.message}</span>
                    <span className="meta">{d.code}{d.line > 0 ? `・${t('{n} 行目', { n: d.line })}` : ''}{d.path ? `・${d.path}` : ''}</span>
                  </span>
                </li>
              ))}
            </ul>
          )}
          {check.importable && <div className="actions"><button className="btn primary" onClick={next} data-action="to-import" id="act-to-import">{t('次へ（取り込む）')}</button></div>}
        </div>
      )}
    </div>
  );
}

// ---------------------------------------------------------------- 4. 取り込む

const SHOW_REFS = 30;

function ImportStep({ file, check, done, onDone, back, reload }: { file: string; check: WfCheckResult; done: WfImportResult | null; onDone: (r: WfImportResult) => void; back: () => void; reload: () => void }) {
  const { t } = useLang();
  const { run, busy } = useCommand();
  const rows = refCounts(check);
  const go = async () => {
    const r = await run('wf.import', { file }, t('取り込みました'));
    if (r) { onDone(r); reload(); }
  };
  const total = check.created.length;
  return (
    <div data-testid="step-import" id="step-import">
      <h2>{t('取り込む')}</h2>
      <p className="muted">{t('{name} を台帳に取り込みます。取り込んだものは「下書き」です（履歴に「取り込み」と残ります）。状態の確定や協議の決定は、あとで人が行います。', { name: check.fileName })}</p>
      <table className="table" aria-label={t('取り込みの予行')}>
        <thead><tr><th>{t('種類')}</th><th>{t('新しく入る')}</th><th>{t('すでにあって飛ばす')}</th></tr></thead>
        <tbody>{rows.map((r) => <tr key={r.kind} data-kind={r.kind}><td>{t(r.kind)}</td><td>{r.created}</td><td>{r.skipped}</td></tr>)}</tbody>
      </table>
      <p className="muted">{t('同じ名前（key）のものは台帳側を優先し、上書きしません。')}</p>
      <details>
        <summary>{t('新しく入るものの一覧（{n} 件）', { n: total })}</summary>
        <ul className="list">
          {check.created.slice(0, SHOW_REFS).map((r) => <li key={r.id} className="row"><span className="rowmain"><span className="title">{r.label}</span><span className="meta">{t(r.kind)}・{r.id}</span></span></li>)}
          {total > SHOW_REFS && <li className="empty">{t('ほか {n} 件', { n: total - SHOW_REFS })}</li>}
        </ul>
      </details>
      <div className="actions">
        <button className="btn" onClick={back} disabled={busy}>{t('戻る')}</button>
        <button className="btn primary" onClick={() => void go()} disabled={busy || !!done || total === 0} data-action="wf-import" id="act-wf-import">{total === 0 ? t('新しく入るものはありません') : t('取り込む')}</button>
      </div>
    </div>
  );
}

// ---------------------------------------------------------------- 5. 確かめる

function DoneStep({ state, go, again }: { state: WfState; go: (s: GoScreen) => void; again: () => void }) {
  const { t } = useLang();
  const i = state.imported;
  return (
    <div data-testid="step-done" id="step-done">
      <h2>{t('取り込めました。内容を確かめましょう')}</h2>
      <div className="cards">
        <div className="card"><div className="num">{i.features}</div><div className="label">{t('機能')}</div></div>
        <div className="card"><div className="num">{i.changes}</div><div className="label">{t('変更要求')}</div></div>
        <div className="card"><div className="num">{i.items}</div><div className="label">{t('開発アイテム')}</div></div>
        <div className="card"><div className="num">{i.questions}</div><div className="label">{t('協議事項')}</div></div>
      </div>
      <p className="muted">{t('取り込んだものは下書きです。機能の分け方・影響個所が正しいか、画面で確かめて直してください。')}</p>
      <div className="actions">
        <button className="btn primary" onClick={() => go('overview')} data-action="done-overview" id="act-done-overview">{t('台帳の概要を見る')}</button>
        <button className="btn" onClick={() => go('map')} data-action="done-map" id="act-done-map">{t('システムマップを見る')}</button>
        <button className="btn" onClick={() => go('discussions')} data-action="done-talks" id="act-done-talks">{t('未決一覧を見る')}</button>
        <button className="btn" onClick={again} data-action="import-again" id="act-import-again">{t('別のファイルも取り込む')}</button>
      </div>
      {hasImported(state) && (
        <details className="muted">
          <summary>{t('このあとの進め方')}</summary>
          <ul className="howto">
            <li>{t('アイテムの状態の更新・確認済みにする・変更要求を閉じる・保守資料の出力は、コマンド（trace item / cr / report）で行います。手順書を見てください。')}</li>
            <li>{t('協議の決定・回答は「未決一覧」で行います。')}</li>
          </ul>
        </details>
      )}
    </div>
  );
}
