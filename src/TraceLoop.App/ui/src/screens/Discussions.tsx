import { useEffect, useMemo, useRef, useState } from 'react';
import { Banner, LoadError, ScreenTitle, useApp, useCommand, useQuery } from '../hooks.tsx';
import { useLang } from '../i18n.tsx';
import { canDecide, concludes, elapsedLabel, filterQa, HANDLING_LABEL, handlings, LONG_DAYS, noteText, QA_TABS, statusTone, tabCounts } from '../model.ts';
import type { Handling, QaTab } from '../model.ts';
import type { AltInfo, CrInfo, QaItem } from '../contract.generated.ts';

/**
 * 未決一覧（spec 04 §4.4・05 §5.6）: 未回答と決定待ちを分け、経過日数・止めているアイテムを見て、採用案を決め、変更要求・アイテムに結び付ける。
 * 見出し・質問・回答・案・メモは人が入力した文で、翻訳しない（どの言語でも入力・保存・表示できる）。状態・種類など台帳の語は、表示のときだけ言語に合わせる。
 */
export function Discussions({ focusId, onBack, backLabel }: { focusId?: string; onBack?: () => void; backLabel?: string }) {
  const { t, v } = useLang();
  const qa = useQuery('qa.list', {});
  const crs = useQuery('cr.list', {});
  const [tab, setTab] = useState<QaTab>(focusId ? 'all' : 'open');
  const [text, setText] = useState('');
  const [sel, setSel] = useState<string | null>(focusId ?? null);
  const items = qa.data?.items ?? [];
  const counts = useMemo(() => tabCounts(items), [items]);
  const rows = useMemo(() => filterQa(items, tab, text), [items, tab, text]);
  const current = items.find((q) => q.id === sel) ?? null;

  if (qa.loading && !qa.data) return <p className="muted">{t('読み込み中…')}</p>;
  if (qa.error && !qa.data) return <LoadError error={qa.error} onRetry={qa.reload} />;
  const reload = () => { qa.reload(); crs.reload(); };

  return (
    <section data-testid="discussions" id="discussions" aria-label={t('未決一覧')} className="split">
      <div className="pane">
        <ScreenTitle onBack={onBack} backLabel={backLabel}>{t('未決一覧')}</ScreenTitle>
        <div className="tabs" role="tablist" aria-label={t('状態')}>
          {QA_TABS.map((tb) => (
            <button key={tb.id} role="tab" aria-selected={tab === tb.id} className={'tab' + (tab === tb.id ? ' on' : '')} onClick={() => setTab(tb.id)} data-tab={tb.id} id={'tab-' + tb.id}>
              {t(tb.label)} <span className="count">{counts[tb.id]}</span>
            </button>
          ))}
        </div>
        <div className="toolbar"><input className="search" placeholder={t('ID・見出し・質問で絞り込み')} id="fld-talk-search" value={text} onChange={(e) => setText(e.target.value)} aria-label={t('絞り込み')} /></div>
        <ul className="list" aria-label={t('協議事項')} data-list="talks">
          {rows.map((q) => (
            <li key={q.id} className={'row' + (sel === q.id ? ' focus' : '')} data-id={q.id} data-status={q.status}>
              <button className="rowmain" onClick={() => setSel(q.id)} id={'q-' + q.id}>
                <span className="title"><code>{q.id}</code> {q.title}</span>
                <span className="meta">
                  {elapsedLabel(q, t)}{q.askedBy ? t('・質問: {name}', { name: q.askedBy }) : ''}{q.answeredBy ? t('・回答: {name}', { name: q.answeredBy }) : ''}{q.alternatives.length > 0 ? t('・案 {n}', { n: q.alternatives.length }) : ''}{q.status === '取り下げ' && q.withdrawnReason ? t('・取り下げの理由: {why}', { why: q.withdrawnReason }) : ''}
                </span>
              </button>
              <span className="badges">
                {q.elapsedDays != null && q.elapsedDays >= LONG_DAYS && q.status !== '決定' && <span className="pill warn">{t('長期')}</span>}
                {q.blockingItems.length > 0 && <span className="pill warn" title={q.blockingItems.join('・')}>{t('止めている {n}', { n: q.blockingItems.length })}</span>}
                {q.needsReview && <span className="pill info" title={q.needsReview}>{t('要確認')}</span>}
                <span className={'pill ' + statusTone(q.status)}>{v(q.status)}</span>
              </span>
            </li>
          ))}
          {rows.length === 0 && <li className="empty">{t('該当する協議事項はありません。')}</li>}
        </ul>
      </div>
      <div className="pane side">
        {current ? <Detail key={current.id} q={current} crs={crs.data?.items ?? []} all={items} onSelect={setSel} onChanged={reload} /> : <p className="muted">{t('左の協議事項を選ぶと、質問・回答・案を見て、採用案を決められます。')}</p>}
      </div>
    </section>
  );
}

function Detail({ q, crs, all, onSelect, onChanged }: { q: QaItem; crs: CrInfo[]; all: QaItem[]; onSelect: (id: string) => void; onChanged: () => void }) {
  const { t, v } = useLang();
  const { run, busy } = useCommand();
  const { toast } = useApp();
  const [pick, setPick] = useState<string | null>(null);
  const [by, setBy] = useState(q.answeredBy ?? '');
  const [at, setAt] = useState('');
  const [note, setNote] = useState('');
  const [cr, setCr] = useState('');
  const [item, setItem] = useState('');
  const dec = canDecide(q);
  // この件の扱い（回答・追加回答なし・保留・取り下げ・案の追加）
  const [mode, setMode] = useState<Handling | null>(null);
  const [text, setText] = useState('');
  const [reason, setReason] = useState('');
  const [until, setUntil] = useState('');
  const [alt, setAlt] = useState({ summary: '', pros: '', cons: '' });
  const [release, setRelease] = useState(true);
  const modes = handlings(q);
  const canRelease = q.blockingItems.length > 0;

  /** 結論が出たら、止めていたアイテムの待ちも解除する（利用者が外せる） */
  const finish = async (ok: boolean, conclusion: boolean) => {
    if (!ok) return;
    if (conclusion && canRelease && release) await run('qa.release', { q: q.id }, t('止めていたアイテムの待ちを解除しました（{n} 件）', { n: q.blockingItems.length }));
    setMode(null); setText(''); setReason(''); setUntil(''); setAlt({ summary: '', pros: '', cons: '' }); setPick(null);
    onChanged();
  };
  const answer = async () => finish(!!(await run('qa.answer', { id: q.id, answer: text, by: by.trim() || null, at: at.trim() || null }, t('{id} の回答を記録しました', { id: q.id }))), concludes(q, 'answer'));
  const proceed = async () => finish(!!(await run('qa.proceed', { id: q.id, reason: reason.trim() || null }, t('{id} は追加回答なしで進めます', { id: q.id }))), true);
  const defer = async () => finish(!!(await run('qa.defer', { id: q.id, reason, until: until.trim() || null }, t('{id} を保留にしました', { id: q.id }))), false);
  const withdraw = async () => finish(!!(await run('qa.withdraw', { id: q.id, reason }, t('{id} を取り下げました', { id: q.id }))), true);
  const reopen = async () => {
    const r = await run('qa.reopen', { id: q.id, reason }, t('{id} を再協議に戻しました。止めていたアイテムの待ちは戻りません（必要なら「協議待ちにする」で結び直します）', { id: q.id }));
    await finish(!!r, false);
  };
  /** 決まった協議の採用案を、この協議の案の下書きにする（人が直してから足す） */
  const seedAlt = (summary: string, pros?: string | null, cons?: string | null) => { setAlt({ summary, pros: pros ?? '', cons: cons ?? '' }); setReason(''); setMode('alt'); };
  const addAlt = async () => finish(!!(await run('qa.alt_add', { id: q.id, summary: alt.summary, pros: alt.pros.trim() || null, cons: alt.cons.trim() || null }, t('{id} に案を足しました', { id: q.id }))), false);

  const decide = async () => {
    if (!pick) return;
    const r = await run('qa.decide', { id: q.id, alt: pick, by: by.trim() || null, at: at.trim() || null, note: note.trim() || null }, t('{id} は {alt} 案で決定しました', { id: q.id, alt: pick }));
    if (r) {
      if (r.repointed.length > 0) toast(t('決定が変わったので、{n} 件の開発アイテムの根拠を付け替えました（見直しが必要です）', { n: r.repointed.length }), 'ok');
      await finish(true, true);
    }
  };
  const link = async () => { if (cr && await run('qa.link', { cr, q: q.id }, t('{id} と結び付けました', { id: cr }))) { setCr(''); onChanged(); } };
  const wait = async () => { if (item && await run('qa.wait', { item, q: q.id }, t('{id} を協議待ちにしました', { id: item }))) { setItem(''); onChanged(); } };
  const waitable = crs.flatMap((c) => c.items.filter((i) => ['未着手', '協議待ち'].includes(i.status)).map((i) => ({ ...i, cr: c.id })));
  const canWait = q.status !== '決定' && q.status !== '回答済み（決定不要）' && q.status !== '取り下げ';
  const ids = (xs: string[]) => (xs.length ? xs.map((r) => <code key={r}>{r} </code>) : t('なし'));

  return (
    <div className="detail" data-testid="qa-detail" id="qa-detail" role="region" aria-label={`${q.id} ${q.title}`} data-id={q.id}>
      <div className="title"><code>{q.id}</code> {q.title}</div>
      <div className="muted">{v(q.status)}・{elapsedLabel(q, t)}{q.sourceFile ? t('・出典: {file}', { file: `${q.sourceFile}${q.sourceSheet ? ` / ${q.sourceSheet}` : ''}` }) : ''}</div>
      {q.needsReview && <Banner tone="info">{t('元の表の内容が変わりました。内容を確かめたら、採用案を決め直すか、そのままで構いません。')}</Banner>}
      {q.parent && <p className="muted">{t('派生元')}: <code>{q.parent}</code></p>}
      <h3>{t('質問')}</h3>
      <p className="text">{q.question ?? t('（なし）')}</p>
      <div className="muted">{q.askedBy ?? ''} {q.askedAt ?? ''}</div>
      <h3>{t('回答')}</h3>
      <p className="text">{q.answer ?? (q.status === '回答済み（決定不要）' ? t('（回答なし）') : t('（まだありません）'))}</p>
      <div className="muted">{q.answeredBy ?? ''} {q.answeredAt ?? ''}</div>
      {q.status === '回答済み（決定不要）' && !q.answer && q.statusNote && <p className="muted" data-testid="status-note" id="status-note">{noteText(q.statusNote, t)}</p>}
      {q.status === '保留' && <p className="muted" data-testid="deferred-note" id="deferred-note">{t('保留中')}: {q.deferredReason ?? ''}{q.deferredUntil ? t('（{date} まで）', { date: q.deferredUntil }) : ''}</p>}
      {q.status === '取り下げ' && <p className="muted" data-testid="withdrawn-note" id="withdrawn-note">{t('取り下げの理由')}: {q.withdrawnReason ?? ''}</p>}

      <h3>{t('案（{n}）', { n: q.alternatives.length })}</h3>
      {q.alternatives.length === 0 && <p className="muted">{t('案はありません。')}</p>}
      <div className="alts">
        {q.alternatives.map((a) => (
          <AltCard key={a.id} a={a} adopted={q.decision?.alternative === a.id} selectable={dec.ok} picked={pick === a.letter} onPick={() => setPick(pick === a.letter ? null : a.letter)} />
        ))}
      </div>
      {dec.ok && pick && (
        <div className="decide" data-testid="decide-form" id="decide-form">
          <div>{dec.redo ? t('{alt} 案を採用します（決め直し。履歴に残ります）。他の案は不採用になります。', { alt: pick }) : t('{alt} 案を採用します。他の案は不採用になります。', { alt: pick })}</div>
          <div className="fields">
            <input value={by} onChange={(e) => setBy(e.target.value)} placeholder={t('決めた人（省略時は自分）')} aria-label={t('決めた人')} data-field="decide-by" id="fld-decide-by" />
            <input value={at} onChange={(e) => setAt(e.target.value)} placeholder={t('決めた日 2026-11-08（省略時は今日）')} id="fld-decide-at" aria-label={t('決めた日')} />
            <input value={note} onChange={(e) => setNote(e.target.value)} placeholder={t('メモ（任意）')} aria-label={t('メモ')} data-field="decide-note" id="fld-decide-note" />
            <button className="btn primary" disabled={busy} onClick={decide} data-action="decide" id="act-decide">{t('{alt} 案で決定する', { alt: pick })}</button>
          </div>
          {canRelease && <ReleaseOption n={q.blockingItems.length} ids={q.blockingItems} on={release} set={setRelease} where="decide" />}
        </div>
      )}
      {q.decision && <p className="muted">{t('決定')}: <code>{q.decision.alternative}</code>（{q.decision.by}、{q.decision.at}）</p>}

      {(modes.length > 0 || q.status === '決定') && (
        <>
          <h3>{t('この件の扱い')}</h3>
          {modes.length === 0 && <p className="muted">{t('決定済みです。変えるときは、上の案から選び直します。')}</p>}
          {q.status === '取り下げ' && <p className="muted">{t('取り下げ済みです。もう一度協議が必要なときは、再協議に戻します。')}</p>}
          {modes.length > 0 && (
            <div className="handle" data-testid="handle" id="handle">
              {q.alternatives.length === 0 && q.status === '未回答' && <p className="muted">{t('この協議には案がありません。回答を記録するか、追加回答なしで進めるなどを選んでください。')}</p>}
              <div className="modes" role="group" aria-label={t('この件の扱い')}>
                {modes.map((m) => (
                  <button key={m} className={'tab' + (mode === m ? ' on' : '')} aria-pressed={mode === m} onClick={() => { setReason(''); setMode(mode === m ? null : m); }} data-handle={m} id={'handle-' + m}>
                    {t(HANDLING_LABEL[m])}
                  </button>
                ))}
              </div>
              {mode === 'reopen' && (
                <div className="form" data-testid="form-reopen" id="form-reopen">
                  <p className="muted">{q.alternatives.length > 0 ? t('「案提示・決定待ち」に戻し、もう一度協議します。回答の文と案は残ります。') : t('「未回答」に戻し、もう一度協議します。回答の文は残ります。')}</p>
                  <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={t('再協議の理由（必須）')} aria-label={t('再協議の理由')} data-field="reopen-reason" id="fld-reopen-reason" />
                  <button className="btn primary" disabled={busy || !reason.trim()} onClick={reopen} data-action="reopen" id="act-reopen">{t('再協議に戻す')}</button>
                </div>
              )}
              {mode === 'answer' && (
                <div className="form" data-testid="form-answer" id="form-answer">
                  <textarea rows={3} value={text} onChange={(e) => setText(e.target.value)} placeholder={t('回答の文')} aria-label={t('回答の文')} data-field="answer-text" id="fld-answer-text" />
                  <div className="fields">
                    <input value={by} onChange={(e) => setBy(e.target.value)} placeholder={t('回答した人（省略時は自分）')} aria-label={t('回答した人')} data-field="answer-by" id="fld-answer-by" />
                    <input value={at} onChange={(e) => setAt(e.target.value)} placeholder={t('回答した日 2026-11-08（省略時は今日）')} id="fld-answer-at" aria-label={t('回答した日')} />
                  </div>
                  {q.alternatives.length > 0 && <p className="muted">{t('案があるので、回答を書いても採用案は決まりません。採用する案は上の案から選びます。')}</p>}
                  {concludes(q, 'answer') && canRelease && <ReleaseOption n={q.blockingItems.length} ids={q.blockingItems} on={release} set={setRelease} where="handle" />}
                  <button className="btn primary" disabled={busy || !text.trim()} onClick={answer} data-action="answer" id="act-answer">{t('回答を記録する')}</button>
                </div>
              )}
              {mode === 'proceed' && (
                <div className="form" data-testid="form-proceed" id="form-proceed">
                  <p className="muted">{t('決めることが無いので、「回答済み（決定不要）」にして先へ進めます。理由は履歴に残ります。')}</p>
                  <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={t('理由（任意）')} aria-label={t('理由')} data-field="proceed-reason" id="fld-proceed-reason" />
                  {canRelease && <ReleaseOption n={q.blockingItems.length} ids={q.blockingItems} on={release} set={setRelease} where="handle" />}
                  <button className="btn primary" disabled={busy} onClick={proceed} data-action="proceed" id="act-proceed">{t('追加回答なしで進める')}</button>
                </div>
              )}
              {mode === 'defer' && (
                <div className="form" data-testid="form-defer" id="form-defer">
                  <p className="muted">{t('時期を改めて決めます。保留は未決とは別に数えます。')}</p>
                  <div className="fields">
                    <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={t('保留の理由（必須）')} aria-label={t('保留の理由')} data-field="defer-reason" id="fld-defer-reason" />
                    <input value={until} onChange={(e) => setUntil(e.target.value)} placeholder={t('いつまで 2026-12-01（任意）')} id="fld-defer-until" aria-label={t('いつまで')} />
                  </div>
                  <button className="btn primary" disabled={busy || !reason.trim()} onClick={defer} data-action="defer" id="act-defer">{t('保留にする')}</button>
                </div>
              )}
              {mode === 'withdraw' && (
                <div className="form" data-testid="form-withdraw" id="form-withdraw">
                  <p className="muted">{t('質問自体が不要になったときに使います。')}</p>
                  <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={t('取り下げの理由（必須）')} aria-label={t('取り下げの理由')} data-field="withdraw-reason" id="fld-withdraw-reason" />
                  {canRelease && <ReleaseOption n={q.blockingItems.length} ids={q.blockingItems} on={release} set={setRelease} where="handle" />}
                  <button className="btn primary" disabled={busy || !reason.trim()} onClick={withdraw} data-action="withdraw" id="act-withdraw">{t('取り下げる')}</button>
                </div>
              )}
              {mode === 'alt' && (
                <div className="form" data-testid="form-alt" id="form-alt">
                  <p className="muted">{t('案を足すと、状態は「案提示・決定待ち」になり、上の案から採用案を決められます。')}</p>
                  <textarea rows={2} value={alt.summary} onChange={(e) => setAlt({ ...alt, summary: e.target.value })} placeholder={t('案の内容')} aria-label={t('案の内容')} data-field="alt-summary" id="fld-alt-summary" />
                  <div className="fields">
                    <input value={alt.pros} onChange={(e) => setAlt({ ...alt, pros: e.target.value })} placeholder={t('メリット（任意）')} id="fld-alt-pros" aria-label={t('メリット')} />
                    <input value={alt.cons} onChange={(e) => setAlt({ ...alt, cons: e.target.value })} placeholder={t('デメリット（任意）')} id="fld-alt-cons" aria-label={t('デメリット')} />
                  </div>
                  <button className="btn primary" disabled={busy || !alt.summary.trim()} onClick={addAlt} data-action="alt-add" id="act-alt-add">{t('案を足す')}</button>
                </div>
              )}
            </div>
          )}
        </>
      )}

      {q.status === '決定' && (
        <ReflectPanel q={q} crs={crs} onChanged={onChanged} />
      )}

      <RipplePanel q={q} all={all} onSelect={onSelect} onChanged={onChanged} onSeedAlt={seedAlt} />

      <h3>{t('つながり')}</h3>
      <p className="muted">{t('関係する機能')}: {ids(q.refs)}／{t('変更要求')}: {ids(q.changes)}／{t('止めているアイテム')}: {ids(q.blockingItems)}</p>
      <div className="fields">
        <select value={cr} onChange={(e) => setCr(e.target.value)} id="fld-link-cr" aria-label={t('変更要求')}>
          <option value="">{t('変更要求を選ぶ…')}</option>
          {crs.filter((c) => !q.changes.includes(c.id)).map((c) => <option key={c.id} value={c.id}>{c.id} {c.title}</option>)}
        </select>
        <button className="btn small" disabled={busy || !cr} onClick={link} data-action="link" id="act-link">{t('結び付ける')}</button>
      </div>
      {canWait && (
        <div className="fields">
          <select value={item} onChange={(e) => setItem(e.target.value)} id="fld-wait-item" aria-label={t('開発アイテム')}>
            <option value="">{t('協議待ちにするアイテムを選ぶ…')}</option>
            {waitable.filter((i) => !q.blockingItems.includes(i.id)).map((i) => <option key={i.id} value={i.id}>{i.id} {i.summary}（{v(i.status)}）</option>)}
          </select>
          <button className="btn small" disabled={busy || !item} onClick={wait} data-action="wait" id="act-wait">{t('協議待ちにする')}</button>
        </div>
      )}
    </div>
  );
}

function AltCard({ a, adopted, selectable, picked, onPick }: { a: AltInfo; adopted: boolean; selectable: boolean; picked: boolean; onPick: () => void }) {
  const { t, v } = useLang();
  const tone = a.outcome === '採用' ? 'ok' : a.outcome === '不採用' ? 'muted' : 'info';
  return (
    <div className={'alt' + (adopted ? ' adopted' : '') + (picked ? ' picked' : '')} data-alt={a.id}>
      <div className="althead"><span className="letter">{a.letter}</span><span className={'pill ' + tone}>{v(a.outcome)}</span></div>
      <div>{a.summary}</div>
      {a.pros && <div className="pros">{t('メリット')}: {a.pros}</div>}
      {a.cons && <div className="cons">{t('デメリット')}: {a.cons}</div>}
      {a.rejectedReason && <div className="muted">{t('不採用の理由')}: {a.rejectedReason}</div>}
      {selectable && <button className={'btn small' + (picked ? ' primary' : '')} onClick={onPick} data-pick={a.letter} id={'pick-' + a.letter}>{picked ? t('選択中') : adopted ? t('採用中') : t('この案を採用する')}</button>}
    </div>
  );
}

/** 止めているアイテムの待ちを、結論と同時に解除するかの選択（既定は解除する） */
function ReleaseOption({ n, ids, on, set, where }: { n: number; ids: string[]; on: boolean; set: (v: boolean) => void; where: 'decide' | 'handle' }) {
  const { t } = useLang();
  return (
    <label className="release" data-testid="release-option">
      {/* 決定の欄と扱いの欄に同時に出ることがあるので、id は置き場所ごと（spec 05 §5.10） */}
      <input type="checkbox" checked={on} onChange={(e) => set(e.target.checked)} data-field="release" id={'fld-release-' + where} />
      {t('止めているアイテム {n} 件の待ちも解除する', { n })}<span className="muted"> {ids.join('・')}</span>
    </label>
  );
}

/**
 * 関連する決定・決定の波及先（spec 04 §4.6 段階 B）。未決の協議には「後から決まった、同じ機能の協議」を、結論済みの協議には「この決定が効きそうな未決の協議・開発アイテム」を出す。
 * つながりは機能（と、解析があれば、データでつながる機能）だけで、断定しない。人が確かめた結果は協議の関連として台帳に残る（相手の決定が後から出るまで、同じ組は出ない）。
 */
function RipplePanel({ q, all, onSelect, onChanged, onSeedAlt }: { q: QaItem; all: QaItem[]; onSelect: (id: string) => void; onChanged: () => void; onSeedAlt: (summary: string, pros?: string | null, cons?: string | null) => void }) {
  const { t, v } = useLang();
  const { run, busy } = useCommand();
  const rp = useQuery('ripple.get', { id: q.id });
  const first = useRef(true);
  useEffect(() => { if (first.current) { first.current = false; return; } rp.reload(); }, [all]);   // eslint-disable-line react-hooks/exhaustive-deps
  const [newOpen, setNewOpen] = useState(false);
  const [title, setTitle] = useState('');
  const [question, setQuestion] = useState('');
  const d = rp.data;
  const open = d?.direction === 'open';
  const concluded = q.status === '決定' || q.status === '回答済み（決定不要）';
  if (!d || (!open && !concluded)) return null;
  const find = (id: string) => all.find((x) => x.id === id);
  const via = (p: { via: string; feature: string; viaFeature?: string | null }) => p.via === '同じ機能' ? t('同じ機能 {f}', { f: p.feature }) : t('データでつながる機能 {f} ↔ {g}', { f: p.feature, g: p.viaFeature ?? '' });
  const judge = async (subject: string, source: string, kind: string, ok: string) => {
    const r = await run('qa.relate', { id: subject, to: source, kind }, ok);
    if (r) { rp.reload(); onChanged(); }
  };
  const create = async () => {
    const r = await run('qa.add', { title, question: question.trim() || null, parent: q.id, refs: q.refs.filter((x) => x.startsWith('F')) }, t('新しい協議を起こしました'));
    if (r) { setNewOpen(false); setTitle(''); setQuestion(''); onChanged(); onSelect(r.id); }
  };
  const n = d.pairs.length + d.items.length;
  return (
    <div data-testid="ripple" id="ripple" data-direction={d.direction}>
      <h3>{open ? t('関連する決定（{n}）', { n: d.pairs.length }) : t('この決定の波及先（{n}）', { n })}</h3>
      {!d.analysed && <p className="muted">{t('ソースの解析が無いので、同じ機能だけで探しています。')}</p>}
      {n === 0 && <p className="muted">{open ? t('後から決まった、同じ機能の協議はありません。') : t('効きそうな未決の協議・開発アイテムはありません。')}</p>}
      {open && d.pairs.length > 0 && <p className="muted">{t('同じ機能の協議が、この協議の後に決まりました。関係を確かめて、記録します（断定ではありません）。')}</p>}
      <ul className="list" data-list="ripple">
        {d.pairs.map((p) => {
          const other = find(open ? p.source : p.subject);
          const subject = find(p.subject);
          const hasAlts = (subject?.alternatives.length ?? 0) > 0;
          const src = find(p.source);
          const adopted = src?.alternatives.find((a) => a.id === src.decision?.alternative);
          return (
            <li key={p.subject + p.source} className="row" data-pair={`${p.subject}>${p.source}`}>
              <span className="rowmain">
                <span className="title"><button className="btn small" onClick={() => onSelect(other?.id ?? (open ? p.source : p.subject))}><code>{other?.id ?? (open ? p.source : p.subject)}</code></button> {other?.title ?? ''}</span>
                <span className="meta">{via(p)}・{v(p.sourceStatus)}（{p.sourceOn}）</span>
                <span className="actions">
                  <button className="btn small" disabled={busy || hasAlts} title={hasAlts ? t('案があるので、採用案を決めるか取り下げます') : undefined} onClick={() => judge(p.subject, p.source, '付随解決', t('{id} を付随して解決しました', { id: p.subject }))} data-action="ripple-resolve">{t('付随して解決')}</button>
                  <button className="btn small" disabled={busy} onClick={() => judge(p.subject, p.source, '重複', t('{id} を重複として取り下げました', { id: p.subject }))} data-action="ripple-duplicate">{t('重複として取り下げ')}</button>
                  <button className="btn small" disabled={busy} onClick={() => judge(p.subject, p.source, '関連', t('関連として記録しました'))} data-action="ripple-related">{t('関連として記録')}</button>
                  <button className="btn small" disabled={busy} onClick={() => judge(p.subject, p.source, '関係なし', t('関係なしとして記録しました'))} data-action="ripple-none">{t('関係なし')}</button>
                  {open && adopted && <button className="btn small" disabled={busy} onClick={() => onSeedAlt(adopted.summary, adopted.pros, adopted.cons)} data-action="ripple-seed">{t('この決定を案の下書きにする')}</button>}
                </span>
              </span>
            </li>
          );
        })}
        {d.items.map((i) => (
          <li key={i.item} className="row" data-item={i.item}>
            <span className="rowmain">
              <span className="title"><code>{i.item}</code> <span className="muted">（{i.cr}・{v(i.status)}）</span></span>
              <span className="meta">{via(i)}・{t('この決定が関係するか、確かめます')}</span>
            </span>
          </li>
        ))}
      </ul>
      {concluded && (
        <div className="fields">
          {!newOpen && <button className="btn small" onClick={() => setNewOpen(true)} data-action="ripple-new" id="act-ripple-new">{t('この決定から新しい協議を起こす')}</button>}
          {newOpen && (
            <div className="form" data-testid="form-new-q" id="form-new-q">
              <input value={title} onChange={(e) => setTitle(e.target.value)} placeholder={t('新しい協議の見出し（必須）')} aria-label={t('新しい協議の見出し')} data-field="new-q-title" id="fld-new-q-title" />
              <textarea rows={2} value={question} onChange={(e) => setQuestion(e.target.value)} placeholder={t('質問の本文（任意）')} aria-label={t('質問の本文')} data-field="new-q-question" id="fld-new-q-question" />
              <button className="btn primary" disabled={busy || !title.trim()} onClick={create} data-action="new-q" id="act-new-q">{t('協議を起こす')}</button>
            </div>
          )}
        </div>
      )}
      {q.related.length > 0 && (
        <p className="muted" data-testid="related-list" id="related-list">{t('確かめた関連')}: {q.related.map((r) => <span key={r.to}><code>{r.to}</code> {v(r.kind)}（{r.at.slice(0, 10)}）　</span>)}</p>
      )}
    </div>
  );
}

/** 決定の反映（段階 C）: 決定を反映する開発アイテムの一覧と、無いときの「反映アイテムを足す」。要約は採用案の文が初期値で、人が直せる。 */
function ReflectPanel({ q, crs, onChanged }: { q: QaItem; crs: CrInfo[]; onChanged: () => void }) {
  const { t } = useLang();
  const { run, busy } = useCommand();
  const adopted = q.alternatives.find((a) => a.id === q.decision?.alternative);
  const [summary, setSummary] = useState('');
  const [cr, setCr] = useState(q.changes[0] ?? '');
  const live = q.changes.filter((id) => !['完了', '中止'].includes(crs.find((c) => c.id === id)?.status ?? ''));
  if (q.reflectedBy.length === 0 && live.length === 0) return null;
  const add = async () => {
    const r = await run('qa.reflect', { id: q.id, cr: (live.includes(cr) ? cr : live[0]) ?? null, summary: summary.trim() || null }, t('決定を反映するアイテムを足しました'));
    if (r) { setSummary(''); onChanged(); }
  };
  return (
    <div data-testid="reflect" id="reflect">
      <h3>{t('決定の反映')}</h3>
      {q.reflectedBy.length > 0 && <p className="muted" data-testid="reflected" id="reflected">{t('反映するアイテム')}: {q.reflectedBy.map((i) => <code key={i}>{i} </code>)}</p>}
      {q.reflectedBy.length === 0 && (
        <div className="form">
          <p className="muted">{t('この決定を反映する開発アイテムがありません。足すと、採用案を根拠にした未着手のアイテムができます。')}</p>
          {live.length > 1 && (
            <select value={cr} onChange={(e) => setCr(e.target.value)} id="fld-reflect-cr" aria-label={t('変更要求')}>
              {live.map((id) => <option key={id} value={id}>{id}</option>)}
            </select>
          )}
          <input value={summary} onChange={(e) => setSummary(e.target.value)} placeholder={adopted ? adopted.summary : t('アイテムの要約（任意）')} aria-label={t('アイテムの要約')} data-field="reflect-summary" id="fld-reflect-summary" />
          <button className="btn primary" disabled={busy} onClick={add} data-action="reflect" id="act-reflect">{t('反映アイテムを足す')}</button>
        </div>
      )}
    </div>
  );
}
