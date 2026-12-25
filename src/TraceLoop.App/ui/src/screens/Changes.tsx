import { useEffect, useState } from 'react';
import { Banner, LoadError, Readout, ScreenTitle, useApp, useCommand, useQuery } from '../hooks.tsx';
import { useLang } from '../i18n.tsx';
import { addStart, canTriage, canUndo, errorLine, groupFindings, itemProgress, sameStarts, startWarnings, swapStart, triageCounts, triagePickable, triageShown } from '../model.ts';
import type { CrInfo, StartInfo, WordHitInfo } from '../contract.generated.ts';

type Tab = 'items' | 'triage' | 'verify' | 'close';
/** 照合はソース全体を読むので、読み取りの既定（10 秒）より長く待つ（StateScope の規模で約 3 秒） */
const VERIFY_DEADLINE = { deadlineMs: 120000 };

/**
 * 変更要求（spec 05 §5.6 の MVP の画面。今は一覧・開発アイテム・動作確認の初版）。
 * 「動作確認」タブは trace verify check --cr と同じ照合（FN-14 の段 3）: 流す StateScope のシナリオと足りない確認を出し、
 * 足りない確認を開発アイテムにできる（verify.apply）。振り分け・アイテムの状態の変更は今は CLI（trace screen・trace item）。
 */
export function Changes({ focusId, onBack, backLabel }: { focusId?: string; onBack?: () => void; backLabel?: string }) {
  const { t, v } = useLang();
  const list = useQuery('cr.list', {});
  const [sel, setSel] = useState<string | undefined>(focusId);
  const [tab, setTab] = useState<Tab>('items');
  const items = list.data?.items ?? [];
  useEffect(() => { if (!sel && items.length > 0) setSel(items[0].id); }, [sel, items]);
  if (list.loading && !list.data) return <p className="muted">{t('読み込み中…')}</p>;
  if (list.error && !list.data) return <LoadError error={list.error} onRetry={list.reload} />;
  const cr = items.find((c) => c.id === sel) ?? null;
  return (
    <section data-testid="changes" id="changes" aria-label={t('変更要求')} className="split">
      <div className="pane">
        <ScreenTitle onBack={onBack} backLabel={backLabel}>{t('変更要求')}</ScreenTitle>
        <p className="muted">{t('変更要求と、その振り分け・開発アイテム・動作確認。洗い出し（起点の指定）と候補の振り分け、アイテムの状態の変更・確認済み、完了・中止は画面で行います。')}</p>
        <ul className="list" aria-label={t('変更要求')} data-list="changes">
          {items.map((c) => {
            const pr = itemProgress(c.items);
            return (
              <li key={c.id} className={'row' + (sel === c.id ? ' focus' : '')} data-id={c.id}>
                <button className="rowmain" onClick={() => setSel(c.id)} data-action="select-cr" id={'cr-' + c.id}>
                  <span className="title">{c.id} {c.title}</span>
                  <span className="meta">{t('アイテム {done}/{total} 済み', { done: pr.done, total: pr.total })}{pr.cleaned > 0 ? t('（うち整理 {n}）', { n: pr.cleaned }) : ''}</span>
                </button>
                <span className="pill info">{v(c.status)}</span>
              </li>
            );
          })}
          {items.length === 0 && <li className="empty">{t('変更要求はまだありません（trace cr new で登録します）。')}</li>}
        </ul>
      </div>
      <div className="pane side">
        {cr ? (
          <div className="detail" data-testid="cr-detail" id="cr-detail" role="region" aria-label={`${cr.id} ${cr.title}`} data-id={cr.id}>
            <div className="title">{cr.id} {cr.title}</div>
            <div className="tabs" role="tablist" aria-label={t('変更要求の詳細')}>
              {([['items', t('開発アイテム')], ['triage', t('振り分け')], ['verify', t('動作確認')], ['close', t('完了・中止')]] as const).map(([id, label]) => (
                <button key={id} role="tab" aria-selected={tab === id} className={'tab' + (tab === id ? ' on' : '')} onClick={() => setTab(id as Tab)} data-tab={id} id={'tab-cr-' + id}>{label}</button>
              ))}
            </div>
            {tab === 'items' && <ItemsTab key={cr.id} cr={cr} onChanged={list.reload} />}
            {tab === 'triage' && <TriageTab key={cr.id} cr={cr.id} onChanged={list.reload} />}
            {tab === 'verify' && <VerifyTab key={cr.id} cr={cr.id} onApplied={list.reload} />}
            {tab === 'close' && <CloseTab key={cr.id} cr={cr} onChanged={list.reload} />}
          </div>
        ) : <p className="muted">{t('変更要求を選んでください。')}</p>}
      </div>
    </section>
  );
}

/** 決定と、その押しボタンの id の語（画面の外から押せるよう、選択肢はプルダウンにしない） */
const DECISIONS = [['対象', 'target'], ['対象外', 'excluded'], ['要調査', 'investigate']] as const;
const ITEM_KINDS = ['変更箇所', '影響確認', '追加テスト', '文書更新'] as const;
/** 洗い出しは解析全体を読む（共変更は git の履歴も）ので、命令の既定より長く待つ */
const IMPACT_DEADLINE = { deadlineMs: 120000 };

/**
 * 振り分け（0.80A、拡張サイクル周 1c。CLI の trace screen / trace impact --cr と同じ Core）。最新の実行の候補を出し、選んだ候補をまとめて
 * 対象（附番）・対象外（理由が必須）・要調査に決める。記録した起点で洗い出しをやり直せる（新しい実行では未決。前の決定は印だけ）。
 * 閉じた変更要求は読むだけ。起点の指定・検索・キーボード・取り消しは後の周。
 */
function TriageTab({ cr, onChanged }: { cr: string; onChanged: () => void }) {
  const { t, v } = useLang();
  const q = useQuery('screen.list', { cr });
  const { run, busy } = useCommand();
  const [picked, setPicked] = useState<number[]>([]);
  const [decision, setDecision] = useState<string>('対象');
  const [kind, setKind] = useState<string>('変更箇所');
  const [summary, setSummary] = useState('');
  const [reason, setReason] = useState('');
  const [more, setMore] = useState(false);
  if (q.loading && !q.data) return <p className="muted">{t('読み込み中…')}</p>;
  if (q.error && !q.data) return <LoadError error={q.error} onRetry={q.reload} />;
  const r = q.data!;
  const ran = () => { setPicked([]); setMore(false); q.reload(); };
  const starts = !r.closed && <StartsEditor cr={cr} recorded={r.starts} noRuns={r.problem === 'no_runs'} startOpen={!!r.problem} onRan={ran} />;
  if (r.problem) return (
    <div data-testid="triage" id="triage" role="region" aria-label={t('振り分け')}>
      <Readout block id="tri-counts" className="muted" text={r.problem === 'no_runs' ? t('洗い出しがまだです。') : t('実行 {run} の候補が古くなって消えました。', { run: r.run ?? 0 })} />
      {r.closed ? <p className="muted">{t('この変更要求は{st}です（読むだけ）。', { st: v(r.status) })}</p> : starts}
    </div>
  );
  const c = triageCounts(r.candidates);
  const shown = triageShown(r.candidates, more);
  const toggle = (rank: number) => setPicked((p) => (p.includes(rank) ? p.filter((x) => x !== rank) : [...p, rank]));
  const apply = async () => {
    if (!canTriage(picked.length, decision, reason)) return;
    const res = await run('screen.decide', {
      cr, run: r.run!, ranks: picked, decision, reason: reason.trim() || null,
      summary: decision === '対象' && summary.trim() ? summary.trim() : null, kind: decision === '対象' ? kind : null,
    }, t('{n} 件を{d}に振り分けました', { n: picked.length, d: v(decision) }));
    if (res) { setPicked([]); setReason(''); setSummary(''); q.reload(); onChanged(); }
  };
  const undo = async () => {
    if (!canUndo(r.candidates, picked)) return;
    const res = await run('screen.undo', { cr, run: r.run!, ranks: picked }, t('{n} 件を未決に戻しました', { n: picked.length }));
    if (res) { setPicked([]); q.reload(); }
  };
  const state = (x: (typeof r.candidates)[number]) => (x.decision ? v(x.decision) + (x.item ? ' ' + x.item : '') : t('未決'));
  return (
    <div data-testid="triage" id="triage" role="region" aria-label={t('振り分け')} data-run={r.run}>
      <Readout block id="tri-counts" text={t('実行 {run}: 候補 {n} 件のうち決定済み {d} 件・未決 {o} 件', { run: r.run ?? 0, n: c.budget, d: c.decided, o: c.open })} />
      {r.level && r.level !== '良好' && <Banner tone="warn">{t('この実行の解析の入力の品質は「{lv}」です。候補に取りこぼしが出る可能性があります。', { lv: v(r.level) })}</Banner>}
      {r.closed && <p className="muted">{t('この変更要求は{st}です（読むだけ）。', { st: v(r.status) })}</p>}
      {starts}
      {!r.closed && (
        <div className="accept" data-testid="triage-actions" id="triage-actions">
          <div className="toolbar">
            <Readout className="muted" id="tri-picked" text={t('{n} 件選択中', { n: picked.length })} />
            <button className="btn small" onClick={() => setPicked([])} disabled={picked.length === 0} data-action="tri-pick-none" id="act-tri-pick-none">{t('選びをはずす')}</button>
          </div>
          <div className="toolbar">
            <span className="segment tight" role="group" aria-label={t('決定')}>
              {DECISIONS.map(([x, id]) => <button key={x} className={'seg' + (decision === x ? ' on' : '')} aria-pressed={decision === x} onClick={() => setDecision(x)} data-action="tri-decision" id={'act-tri-' + id}>{v(x)}</button>)}
            </span>
            {decision === '対象' && <select value={kind} onChange={(e) => setKind(e.target.value)} aria-label={t('アイテムの種類')} id="fld-tri-kind">{ITEM_KINDS.map((x) => <option key={x} value={x}>{v(x)}</option>)}</select>}
            {decision === '対象' && <input value={summary} onChange={(e) => setSummary(e.target.value)} placeholder={t('要約（任意）')} aria-label={t('要約')} data-field="tri-summary" id="fld-tri-summary" />}
            {decision !== '対象' && <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={decision === '対象外' ? t('対象外の理由（必須）') : t('メモ（任意）')} aria-label={t('理由・メモ')} data-field="tri-reason" id="fld-tri-reason" />}
            <button className="btn primary" disabled={busy || !canTriage(picked.length, decision, reason)} onClick={apply} data-action="tri-apply" id="act-tri-apply">{t('選んだ候補に適用')}</button>
            <button className="btn" disabled={busy || !canUndo(r.candidates, picked)} onClick={undo} data-action="tri-undo" id="act-tri-undo" title={t('対象外・要調査の決定を取り消します（附番済みは戻せません）')}>{t('未決に戻す')}</button>
          </div>
        </div>
      )}
      <ul className="list" data-list="triage">
        {shown.map((x) => (
          <li key={x.rank} className={'row' + (x.inBudget ? '' : ' dim')} data-id={x.rank} id={'tri-' + x.rank}>
            {!r.closed && <input type="checkbox" checked={picked.includes(x.rank)} disabled={!triagePickable(x)} onChange={() => toggle(x.rank)} aria-label={t('{n} 位', { n: x.rank })} id={'chk-tri-' + x.rank} data-action="tri-pick" />}
            <span className="rowmain">
              <span className="title">{t('{n} 位', { n: x.rank })} {x.name}</span>
              <span className="meta">{x.file} · {x.why}{x.reason ? ' · ' + x.reason : ''}</span>
              {x.prev && <span className="meta prev" id={'tri-prev-' + x.rank} title={t('前の実行（実行 {run}）での決定', { run: x.prevRun ?? 0 })}>{t('前回: {d}', { d: v(x.prev) + (x.prevItem ? ' ' + x.prevItem : '') })}</span>}
            </span>
            <Readout id={'tri-st-' + x.rank} className={'pill ' + (x.decision === '対象' ? 'ok' : x.decision === '要調査' ? 'warn' : x.decision ? 'muted' : 'info')} text={state(x)} />
          </li>
        ))}
      </ul>
      {c.outside > 0 && <button className="btn small" onClick={() => { if (more) setPicked((p) => p.filter((rank) => r.candidates.some((x) => x.rank === rank && x.inBudget))); setMore(!more); }} data-action="tri-more" id="act-tri-more">{more ? t('予算の中だけを見る') : t('もっと見る（予算の外 {n} 件）', { n: c.outside })}</button>}
      <p className="muted small">{t('候補は下書きです。対象かどうかは人が決めます（対象は開発アイテムとして附番され、決め直せません）。')}</p>
    </div>
  );
}

/**
 * 起点（0.81A、周 1c-2 [仮案-67]）: 記録した起点をチップで出し、語・機能を足す・外す。組み立て中の起点ごとに合う関数の件数（impact.hits = trace impact -k の表示と同じ目安）、
 * 依頼文からの提案（impact.suggest。押すと足すだけで、自動では入れない）。「洗い出す」は、起点が記録と同じならやり直し、違えばこの起点で洗い出して変更要求の起点も置き換える。
 * 関数の起点は CLI（--fn）で指定したものだけ（画面では外すだけ）。
 */
function StartsEditor({ cr, recorded, noRuns, startOpen, onRan }: { cr: string; recorded: StartInfo[]; noRuns: boolean; startOpen: boolean; onRan: () => void }) {
  const { t, v } = useLang();
  const { client, toast } = useApp();
  const { run, busy } = useCommand();
  const [draft, setDraft] = useState<StartInfo[]>(recorded);
  const [word, setWord] = useState('');
  const [feature, setFeature] = useState('');
  const [request, setRequest] = useState('');
  const [proposals, setProposals] = useState<WordHitInfo[] | null>(null);
  // 候補があるときは畳んで、見出しに起点を並べる（候補の一覧を上に出すため）。洗い出しがまだ・候補が消えたときは開いて出す
  const [open, setOpen] = useState(startOpen);
  const recordedKey = JSON.stringify(recorded);
  // 洗い出したあと（記録した起点が変わったら）組み立て中の起点を記録に合わせ直す
  useEffect(() => { setDraft(recorded); }, [recordedKey]); // eslint-disable-line react-hooks/exhaustive-deps
  const features = useQuery('features.list', {});
  const hits = useQuery('impact.hits', { words: draft.filter((s) => s.kind === 'キーワード').map((s) => s.value), features: draft.filter((s) => s.kind === '機能').map((s) => s.value) });
  const w = startWarnings(draft, hits.data);
  const same = sameStarts(draft, recorded);
  const add = (s: StartInfo) => { const next = addStart(draft, s); if (next) setDraft(next); return !!next; };
  const count = (s: StartInfo) => {
    if (s.kind === 'キーワード') { const h = hits.data?.words.find((x) => x.word.toLowerCase() === s.value.toLowerCase()); return h ? t('関数 {n} 件', { n: h.total }) : ''; }
    if (s.kind === '機能') { const h = hits.data?.features.find((x) => x.id === s.value); return h ? t('関数 {n} 件', { n: h.functions }) : ''; }
    return '';
  };
  const suggest = async () => {
    // 提案は読むだけ（台帳を変えない）ので、命令の道（書き込みの通知）を通さない
    try { setProposals((await client.call('impact.suggest', { text: request })).words); }
    catch (e) { toast(errorLine(e, t), 'error'); }
  };
  const go = async () => {
    const res = await run('impact.run', same ? { cr } : { cr, starts: draft }, undefined, IMPACT_DEADLINE);
    // 共変更（git の履歴）を使えたかは本体の文のまま添える（使えないことを黙らない）
    if (res) { toast(t('洗い出しました（実行 {run}・候補 {n} 件）。', { run: res.run, n: res.budget }) + res.cochange, 'ok'); setProposals(null); onRan(); }
  };
  const label = noRuns ? t('洗い出す') : same ? t('洗い出しをやり直す') : t('この起点で洗い出す');
  const warnText = [
    w.noMatch.length > 0 ? t('合う関数が無い語: {w}', { w: w.noMatch.join('・') }) : '',
    w.tooBroad.length > 0 ? t('広すぎる語（{n} 件超）: {w}', { n: hits.data?.tooBroadAt ?? 25, w: w.tooBroad.join('・') }) : '',
    w.emptyFeatures.length > 0 ? t('範囲に解析の関数が無い機能: {w}', { w: w.emptyFeatures.join('・') }) : '',
    w.tooMany ? t('起点が {n} 件あります（目安は 3〜{m} 件）', { n: draft.length, m: hits.data?.recommendedMax ?? 8 }) : '',
  ].filter((x) => x).join(' / ');
  return (
    <details className="accept" data-testid="tri-starts" id="tri-starts" open={open} onToggle={(e) => setOpen((e.target as HTMLDetailsElement).open)}>
      <summary id="act-starts-toggle" aria-label={t('起点')}>{t('起点')}: {recorded.length > 0 ? recorded.map((x) => x.label).join('、') : t('なし')}</summary>
      <div className="muted">{t('起点（洗い出しの始まり）。変えて洗い出すと、変更要求の起点も置き換わります。')}</div>
      <ul className="chips" data-list="starts">
        {draft.map((s, i) => (
          <li key={s.kind + s.value} className="chip">
            <Readout id={'start-' + i} text={`${v(s.kind)} ${s.label}${count(s) ? ' · ' + count(s) : ''}`} />
            <button className="btn small" onClick={() => setDraft(draft.filter((_, j) => j !== i))} aria-label={t('外す')} title={t('外す')} data-action="start-del" id={'act-start-del-' + i}>×</button>
          </li>
        ))}
        {draft.length === 0 && <li className="muted">{t('起点がありません。語か機能を足してください。')}</li>}
      </ul>
      {hits.error && draft.length > 0 && <p className="muted">{t('合う関数の件数は出せません（解析がありません。trace scan --reverse）。')}</p>}
      {warnText && <Readout block className="startwarn" id="start-warn" text={warnText} />}
      {(hits.data?.words ?? []).filter((x) => x.narrower.length > 0).map((x) => (
        <div className="toolbar" key={x.word} data-list="start-narrower">
          <span className="muted">{t('「{w}」の代わりに（押すと入れ替え）:', { w: x.word })}</span>
          {x.narrower.map((n) => <button key={n.word} className="btn small" onClick={() => setDraft(swapStart(draft, x.word, n.word))} data-action="start-narrow" id={'act-start-narrow-' + n.word}>{t('{w}（関数 {n} 件）', { w: n.word, n: n.total })}</button>)}
        </div>
      ))}
      <div className="toolbar">
        <input value={word} onChange={(e) => setWord(e.target.value)} placeholder={t('語（2 文字以上）')} aria-label={t('起点の語')} data-field="start-word" id="fld-start-word" />
        <button className="btn small" disabled={word.trim().length < 2} onClick={() => { if (add({ kind: 'キーワード', value: word, label: word })) setWord(''); }} data-action="start-add-word" id="act-start-add-word">{t('語を足す')}</button>
        <select value={feature} onChange={(e) => setFeature(e.target.value)} aria-label={t('起点の機能')} id="fld-start-feature">
          <option value="">{t('機能を選ぶ')}</option>
          {(features.data?.items ?? []).map((f) => <option key={f.id} value={f.id}>{f.name}（{f.id}）</option>)}
        </select>
        <button className="btn small" disabled={!feature} onClick={() => { const f = features.data?.items.find((x) => x.id === feature); if (f && add({ kind: '機能', value: f.id, label: `${f.name}（${f.id}）` })) setFeature(''); }} data-action="start-add-feature" id="act-start-add-feature">{t('機能を足す')}</button>
      </div>
      <div className="toolbar">
        <input value={request} onChange={(e) => setRequest(e.target.value)} placeholder={t('依頼文（語を提案します）')} aria-label={t('依頼文')} data-field="start-request" id="fld-start-request" className="wide" />
        <button className="btn small" disabled={busy || !request.trim()} onClick={suggest} data-action="start-suggest" id="act-start-suggest">{t('提案')}</button>
      </div>
      {proposals && (
        <div className="toolbar" data-list="start-proposals">
          {proposals.length === 0 && <span className="muted">{t('提案できる語がありません。語を直接足してください。')}</span>}
          {proposals.map((p, i) => <button key={p.word} className="btn small" onClick={() => add({ kind: 'キーワード', value: p.word, label: p.word })} data-action="start-pick" id={'act-start-pick-' + i}>{t('{w}（関数 {n} 件）', { w: p.word, n: p.total })}</button>)}
        </div>
      )}
      <div className="toolbar">
        <button className="btn" disabled={busy || draft.length === 0} onClick={go} data-action="impact-run" id="act-impact-run">{label}</button>
        {!same && draft.length > 0 && <button className="btn small" onClick={() => setDraft(recorded)} data-action="start-reset" id="act-start-reset">{t('記録した起点に戻す')}</button>}
      </div>
    </details>
  );
}

const TO_STATES = ['実装済み', 'テスト済み', '未着手', '対象外'] as const;
const METHODS = ['実機', 'レビュー', 'その他', '整理'] as const;

/** アイテムの状態の変更・確認済み（まとめて。0.77A、CLI の item bulk-* と同じ規則）。閉じた変更要求ではチェックと操作を出さない */
function ItemsTab({ cr, onChanged }: { cr: CrInfo; onChanged: () => void }) {
  const { t, v } = useLang();
  const { run, busy } = useCommand();
  const closed = cr.status === '完了' || cr.status === '中止';
  const [picked, setPicked] = useState<string[]>([]);
  const [action, setAction] = useState<'status' | 'verify'>('status');
  const [to, setTo] = useState<string>('実装済み');
  const [method, setMethod] = useState<string>('実機');
  const [reason, setReason] = useState('');
  // 変更要求・アイテムの一覧が変わったら、もう無い ID の選択は外す
  useEffect(() => { setPicked((p) => p.filter((id) => cr.items.some((i) => i.id === id))); }, [cr]);
  if (cr.items.length === 0) return <p className="muted">{t('開発アイテムはまだありません。')}</p>;
  const toggle = (id: string) => setPicked((p) => (p.includes(id) ? p.filter((x) => x !== id) : [...p, id]));
  const open = cr.items.filter((i) => i.status !== '確認済み' && i.status !== '対象外');
  const needReason = action === 'status' && to === '対象外';
  const apply = async () => {
    if (picked.length === 0) return;
    const r = await run('item.apply', { action, ids: picked, to: action === 'status' ? to : null, method: action === 'verify' ? method : null, reason: action === 'status' && reason.trim() ? reason.trim() : null, note: action === 'verify' && reason.trim() ? reason.trim() : null },
      action === 'verify' ? t('{n} 件を確認済みにしました', { n: picked.length }) : t('{n} 件の状態を変えました', { n: picked.length }));
    if (r) { setPicked([]); setReason(''); onChanged(); }
  };
  return (
    <div>
      {!closed && cr.items.length > 0 && (
        <div className="accept" data-testid="item-actions" id="item-actions">
          <div className="toolbar">
            <button className="btn small" onClick={() => setPicked(open.map((i) => i.id))} data-action="items-pick-open" id="act-items-pick-open">{t('未完了を選ぶ')}</button>
            <button className="btn small" onClick={() => setPicked([])} disabled={picked.length === 0} data-action="items-pick-none" id="act-items-pick-none">{t('選びをはずす')}</button>
            <Readout className="muted" id="items-picked" text={t('{n} 件選択中', { n: picked.length })} />
          </div>
          <div className="toolbar">
            <select value={action} onChange={(e) => setAction(e.target.value as 'status' | 'verify')} aria-label={t('操作')} id="fld-item-action">
              <option value="status">{t('状態を変える')}</option>
              <option value="verify">{t('確認済みにする')}</option>
            </select>
            {action === 'status' ? (
              <select value={to} onChange={(e) => setTo(e.target.value)} aria-label={t('変える先の状態')} id="fld-item-to">{TO_STATES.map((x) => <option key={x} value={x}>{v(x)}</option>)}</select>
            ) : (
              <select value={method} onChange={(e) => setMethod(e.target.value)} aria-label={t('確認方法')} id="fld-item-method">{METHODS.map((x) => <option key={x} value={x}>{v(x)}</option>)}</select>
            )}
            <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={needReason ? t('対象外の理由（必須）') : action === 'verify' ? t('メモ（任意）') : t('理由（任意）')} aria-label={t('理由・メモ')} data-field="item-reason" id="fld-item-reason" />
            <button className="btn primary" disabled={busy || picked.length === 0 || (needReason && !reason.trim())} onClick={apply} data-action="item-apply" id="act-item-apply">{t('選んだアイテムに適用')}</button>
          </div>
        </div>
      )}
      {(
        <ul className="list" data-list="cr-items">
          {cr.items.map((i) => (
            <li key={i.id} className="row" data-id={i.id}>
              {!closed && <input type="checkbox" checked={picked.includes(i.id)} onChange={() => toggle(i.id)} aria-label={i.id} id={'chk-' + i.id} data-action="item-pick" />}
              <span className="rowmain"><span className="title">{i.summary}</span><span className="meta">{i.id}</span></span>
              <span className="pill">{v(i.kind)}</span>
              <Readout id={'st-' + i.id} className={'pill ' + (i.status === '確認済み' || i.status === 'テスト済み' ? 'ok' : i.status === '協議待ち' ? 'warn' : 'muted')} text={v(i.status) + (i.method === '整理' ? t('（整理）') : '')} />
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}

/**
 * 完了・持ち越し・強制・中止と、閉じた変更要求の開き直し（0.78A、拡張サイクル周 1b。CLI の cr close / cancel / reopen と同じ CrOps）。
 * 完了判定は台帳から導出（cr.list の blockers）。満たしていれば「完了にする」だけ、満たさなければ止めているものを出し、持ち越すか強制するかを選ぶ。
 */
function CloseTab({ cr, onChanged }: { cr: CrInfo; onChanged: () => void }) {
  const { t, v } = useLang();
  const { run, busy } = useCommand();
  const [carryTo, setCarryTo] = useState('');
  const [reason, setReason] = useState('');
  const [cancelReason, setCancelReason] = useState('');
  const [reopenReason, setReopenReason] = useState('');
  const closed = cr.status === '完了' || cr.status === '中止';
  const done = (r: unknown) => { if (r) { setCarryTo(''); setReason(''); setCancelReason(''); setReopenReason(''); onChanged(); } };
  if (closed) {
    const reopen = async () => done(await run('cr.reopen', { id: cr.id, reason: reopenReason }, t('{id} を開き直しました', { id: cr.id })));
    return (
      <div data-testid="cr-closed" id="cr-closed">
        <Readout block id="cr-closed-state" text={cr.status === '中止' ? t('中止しました（{at}）', { at: (cr.closedAt ?? '').slice(0, 10) }) : cr.closedForced ? t('強制して閉じました（{at}）', { at: (cr.closedAt ?? '').slice(0, 10) }) : t('完了しました（{at}）', { at: (cr.closedAt ?? '').slice(0, 10) })} />
        {cr.closedNote && <p className="muted">{cr.closedNote}</p>}
        <div className="accept" data-testid="cr-reopen" id="cr-reopen">
          <p className="muted">{t('開き直すと「対応中」に戻ります（理由が履歴に残ります）。')}</p>
          <div className="toolbar">
            <input value={reopenReason} onChange={(e) => setReopenReason(e.target.value)} placeholder={t('開き直す理由（必須）')} aria-label={t('開き直す理由')} data-field="cr-reopen-reason" id="fld-cr-reopen-reason" className="wide" />
            <button className="btn" disabled={busy || !reopenReason.trim()} onClick={reopen} data-action="cr-reopen" id="act-cr-reopen">{t('開き直す')}</button>
          </div>
        </div>
      </div>
    );
  }
  const ok = cr.blockers.length === 0;
  const close = async () => done(await run('cr.close', { id: cr.id, mode: 'close', carryTo: null, reason: reason.trim() || null }, t('{id} を完了にしました', { id: cr.id })));
  const carry = async () => done(await run('cr.close', { id: cr.id, mode: 'carry', carryTo: carryTo.trim(), reason: null }, t('{id} を閉じ、残りを持ち越しました', { id: cr.id })));
  const force = async () => done(await run('cr.close', { id: cr.id, mode: 'force', carryTo: null, reason: reason.trim() }, t('{id} を強制して閉じました', { id: cr.id })));
  const cancel = async () => done(await run('cr.cancel', { id: cr.id, reason: cancelReason }, t('{id} を中止しました', { id: cr.id })));
  return (
    <div data-testid="cr-close" id="cr-close">
      <Readout block id="cr-close-check" className={ok ? 'ok' : 'muted'} text={ok ? t('完了の条件を満たしています。') : t('完了の条件を満たしていません（{n} 件）', { n: cr.blockers.length })} />
      {!ok && <ul className="list" data-list="cr-blockers" id="cr-blockers">{cr.blockers.map((b) => <li key={b} className="row"><span className="rowmain">{b}</span></li>)}</ul>}
      {ok ? (
        <div className="accept">
          <div className="toolbar">
            <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={t('メモ（任意）')} aria-label={t('メモ')} data-field="cr-close-reason" id="fld-cr-close-reason" className="wide" />
            <button className="btn primary" disabled={busy} onClick={close} data-action="cr-close" id="act-cr-close">{t('完了にする')}</button>
          </div>
        </div>
      ) : (
        <>
          <div className="accept">
            <p className="muted">{t('終わっていないアイテムと決まっていない協議を、別の変更要求に移して閉じます（移したアイテムは元で「対象外」になります）。')}</p>
            <div className="toolbar">
              <input value={carryTo} onChange={(e) => setCarryTo(e.target.value)} placeholder={t('変更要求の ID か新しい題名')} aria-label={t('持ち越し先')} data-field="cr-carry-to" id="fld-cr-carry-to" className="wide" />
              <button className="btn primary" disabled={busy || !carryTo.trim()} onClick={carry} data-action="cr-carry" id="act-cr-carry">{t('持ち越して閉じる')}</button>
            </div>
          </div>
          <div className="accept">
            <p className="muted">{t('残したまま閉じるときは理由を残します（強制の印が付き、点検で拾えます）。')}</p>
            <div className="toolbar">
              <input value={reason} onChange={(e) => setReason(e.target.value)} placeholder={t('強制して閉じる理由（必須）')} aria-label={t('強制して閉じる理由')} data-field="cr-force-reason" id="fld-cr-force-reason" className="wide" />
              <button className="btn" disabled={busy || !reason.trim()} onClick={force} data-action="cr-force" id="act-cr-force">{t('強制して閉じる')}</button>
            </div>
          </div>
        </>
      )}
      <div className="accept">
        <p className="muted">{t('やめるときは中止にします（アイテムと協議はそのまま残ります）。')}</p>
        <div className="toolbar">
          <input value={cancelReason} onChange={(e) => setCancelReason(e.target.value)} placeholder={t('中止の理由（必須）')} aria-label={t('中止の理由')} data-field="cr-cancel-reason" id="fld-cr-cancel-reason" className="wide" />
          <button className="btn" disabled={busy || !cancelReason.trim()} onClick={cancel} data-action="cr-cancel" id="act-cr-cancel">{t('中止する')}</button>
        </div>
      </div>
      <p className="muted">{v(cr.status)}</p>
    </div>
  );
}

function VerifyTab({ cr, onApplied }: { cr: string; onApplied: () => void }) {
  const { t, v } = useLang();
  const { client, toast } = useApp();
  const q = useQuery('verify.check', { cr }, VERIFY_DEADLINE);
  const { run, busy } = useCommand();
  if (q.loading && !q.data) return <p className="muted">{t('照合しています…')}</p>;
  if (q.error && !q.data) return <LoadError error={q.error} onRetry={q.reload} />;
  const r = q.data!;
  if (r.problem === 'not_configured') return (
    <div data-testid="verify-setup" id="verify-setup" role="region" aria-label={t('動作確認')}>
      <Banner tone="info">{t('動作確認の照合が設定されていません。台帳の local.yml の verify.statescope に、StateScope の定義の索引（index）と実行の記録のフォルダ（runs）を書いてください。')}</Banner>
      <pre className="code">{'verify:\n  statescope:\n    index: "<statescope-index.json>"\n    runs: "<StateScope runs/>"'}</pre>
    </div>
  );
  if (r.problem === 'no_targets') return (
    <div data-testid="verify-setup" id="verify-setup" role="region" aria-label={t('動作確認')}>
      <Banner tone="info">{t('「対象」に振り分けた関数がありません。洗い出し（trace impact --cr {cr}）と振り分け（trace screen {cr}）の後に照合できます。', { cr })}</Banner>
    </div>
  );
  const s = r.stats!;
  const groups = groupFindings(r.findings);
  const copy = async () => {
    if (!r.command) return;
    try { const c = await client.call('host.copy', { text: r.command }); toast(c.done ? t('コマンドをコピーしました') : t('コピーできませんでした'), c.done ? 'ok' : 'error'); }
    catch { toast(t('コピーできませんでした'), 'error'); }
  };
  const apply = async () => {
    const res = await run('verify.apply', { cr }, undefined, VERIFY_DEADLINE);
    if (res) { toast(t('開発アイテムを {n} 件足しました', { n: res.added.length }), 'ok'); q.reload(); onApplied(); }
  };
  return (
    <div data-testid="verify-result" id="verify-result" role="region" aria-label={t('動作確認')} data-plan={r.plan.join(',')}>
      <p className="muted">{t('照合 root {root}: 確認点 {pl}/{p}・要素 {el}/{e}・シナリオ {sc}・実行の記録 {runs} シナリオ分', { root: r.root ?? '', pl: s.pointsLinked, p: s.points, el: s.elementsLinked, e: s.elements, sc: s.scenarios, runs: s.runs })}</p>
      {!r.runsConfigured && <Banner tone="warn">{t('実行の記録のフォルダが設定されていません（verify.statescope.runs）。「実行の記録なし」は設定の漏れのこともあります。')}</Banner>}
      <h3>{t('変えた部品')}</h3>
      <ul className="chips">{r.units.slice(0, 12).map((u) => <li key={u} className="chip">{u}</li>)}{r.units.length > 12 && <li className="chip">{t('ほか {n}', { n: r.units.length - 12 })}</li>}</ul>
      <p className="muted">{t('影響する部品 {u}・確認点 {p}（直接 {d}）', { u: r.affectedUnits, p: r.affectedPoints, d: r.directPoints })}</p>
      <h3>{t('流すシナリオ')}</h3>
      {r.fallback.length > 0 && <Banner tone="warn">{t('判断できない変更があります（理由は下の指摘）。全シナリオ（{n} 本）を流してください。下のコマンドは全シナリオです。', { n: r.fallback.length })}</Banner>}
      {r.plan.length > 0 || r.fallback.length > 0 ? (
        <>
          <ul className="chips" data-list="plan" id="verify-plan" aria-label={t('流すシナリオ')}>{(r.fallback.length > 0 ? r.fallback : r.plan).map((x) => <li key={x} className="chip">{x}</li>)}</ul>
          <div className="toolbar"><code className="cmd">{r.command}</code><button className="btn small" onClick={copy} data-action="copy-command" id="act-copy-command">{t('コピー')}</button></div>
        </>
      ) : <p className="muted">{t('流すシナリオはありません（下の指摘を見てください）。')}</p>}
      {r.manualOnly.length > 0 && <p>{t('手で流す候補（定義で skip）')}: {r.manualOnly.join(' ')}</p>}
      {r.runsButNotObserve.length > 0 && <p className="muted">{t('実行はするが影響を見ない')}: {r.runsButNotObserve.join(' ')}</p>}
      {r.fallback.length === 0 && <p className="muted">{t('流さなくてよい: {n} 本', { n: r.excess })}</p>}
      <h3>{t('指摘')}</h3>
      {groups.length === 0 && <p className="muted">{t('指摘はありません。')}</p>}
      {groups.map((g) => (
        <div key={g.kind} className="vgroup" data-kind={g.kind}>
          <span className={'pill ' + g.tone}>{v(g.kind)} {g.items.length}</span>
          <ul className="vfind">{g.items.slice(0, 20).map((f, i) => <li key={i}>{(f.point ?? f.scenario) && <code>{f.point ?? f.scenario}</code>} {f.detail}</li>)}</ul>
        </div>
      ))}
      {r.proposals.length > 0 && (
        <div className="accept" data-testid="verify-proposals">
          <div>{t('足りない確認を、この変更要求の開発アイテムにできます（同じ要約のアイテムは足しません）。')}</div>
          <ul className="vfind">{r.proposals.map((p) => <li key={p.summary}><span className="pill">{v(p.kind)}</span> {p.summary}</li>)}</ul>
          <button className="btn primary" disabled={busy} onClick={apply} data-action="verify-apply" id="act-verify-apply">{t('開発アイテムにする（{n} 件）', { n: r.proposals.length })}</button>
        </div>
      )}
      <p className="muted small">{t('照合は下書きです（名前の文字列での静的な結び付き。推定を含みます）。')}</p>
      <button className="btn small" onClick={q.reload} data-action="verify-reload" id="act-verify-reload">{t('照合し直す')}</button>
    </div>
  );
}
