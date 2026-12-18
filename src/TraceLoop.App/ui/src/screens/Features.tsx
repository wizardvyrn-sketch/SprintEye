import { useEffect, useMemo, useState } from 'react';
import { Banner, LoadError, Readout, ScreenTitle, useApp, useCommand, useQuery } from '../hooks.tsx';
import { useLang } from '../i18n.tsx';
import { filterCandidates, MIN_SIZE_OPTIONS, selectionSummary, suggestName } from '../model.ts';
import type { CandidateInfo } from '../contract.generated.ts';

/** 機能候補の確定（spec 04 §4.2 手順 3・4）: 解析が出した下書きを、人が選び・束ね・名前を付けて機能 F にする。機能名・説明は人が入力した文で、翻訳しない */
export function Features({ onBack, backLabel }: { onBack?: () => void; backLabel?: string }) {
  const { t, v } = useLang();
  const cands = useQuery('features.candidates', {});
  const feats = useQuery('features.list', {});
  const { run, busy } = useCommand();
  const { toast } = useApp();
  const [min, setMin] = useState(0);
  const [showAccepted, setShowAccepted] = useState(false);
  const [text, setText] = useState('');
  const [selected, setSelected] = useState<ReadonlySet<string>>(new Set());
  const [focus, setFocus] = useState<string | null>(null);
  const [name, setName] = useState('');
  const [summary, setSummary] = useState('');
  const [nameTouched, setNameTouched] = useState(false);

  const items = cands.data?.items ?? [];
  const visible = useMemo(() => filterCandidates(items, { min, showAccepted, text }), [items, min, showAccepted, text]);
  const sum = useMemo(() => selectionSummary(items, selected), [items, selected]);
  // 名前の初期案は、利用者がまだ触っていないときだけ選択に追従させる
  useEffect(() => { if (!nameTouched) setName(suggestName(items, selected, t)); }, [items, selected, nameTouched, t]);

  const toggle = (c: CandidateInfo) => {
    if (c.acceptedBy) return;
    setSelected((s) => { const n = new Set(s); if (n.has(c.key)) n.delete(c.key); else n.add(c.key); return n; });
    setFocus(c.key);
  };
  const reloadAll = () => { cands.reload(); feats.reload(); };
  const accept = async () => {
    const r = await run('features.accept', { keys: [...selected], name: name.trim(), summary: summary.trim() || null }, undefined);
    if (r) {
      setSelected(new Set()); setName(''); setSummary(''); setNameTouched(false); setFocus(null);
      reloadAll();
      toast(t('{id}「{name}」を確定しました', { id: r.id, name: r.name }), 'ok');
    }
  };
  if (cands.loading && !cands.data) return <p className="muted">{t('読み込み中…')}</p>;
  if (cands.error && !cands.data) return <LoadError error={cands.error} onRetry={cands.reload} />;
  const data = cands.data!;
  const detail = items.find((c) => c.key === focus) ?? null;

  return (
    <section data-testid="features" id="features" aria-label={t('機能候補の確定')} className="split">
      <div className="pane">
        <ScreenTitle onBack={onBack} backLabel={backLabel}>{t('機能候補の確定')}</ScreenTitle>
        <p className="muted">{t('解析が出した下書きです。機能の境界と名前は人が決めます（型ごと。25 関数以上の型だけ入口の近さで分けています）。')}</p>
        {data.level !== '良好' && <Banner tone="warn">{t('解析の入力の品質が「{level}」です。候補に取りこぼしが出る可能性があります。', { level: v(data.level) })}</Banner>}
        <div className="toolbar">
          <Readout id="cand-counts" text={t('候補 {total} 件・確定済み {done} 件・表示 {shown} 件', { total: data.total, done: data.accepted, shown: visible.length })} />
          <label>{t('小さい候補を隠す')}
            <select value={min} onChange={(e) => setMin(Number(e.target.value))} id="fld-cand-min" aria-label={t('関数の数の下限')}>
              {MIN_SIZE_OPTIONS.map((m) => <option key={m} value={m}>{m === 0 ? t('すべて表示') : t('{n} 関数以上', { n: m })}</option>)}
            </select>
          </label>
          <label><input type="checkbox" checked={showAccepted} onChange={(e) => setShowAccepted(e.target.checked)} id="fld-show-accepted" /> {t('確定済みも表示')}</label>
          <input className="search" placeholder={t('名前・型・ファイルで絞り込み')} value={text} onChange={(e) => setText(e.target.value)} id="fld-cand-search" aria-label={t('絞り込み')} />
        </div>
        <ul className="list" aria-label={t('機能候補')} data-list="candidates">
          {visible.map((c) => (
            <li key={c.key} className={'row' + (selected.has(c.key) ? ' sel' : '') + (c.acceptedBy ? ' done' : '') + (focus === c.key ? ' focus' : '')} data-key={c.key}>
              <input type="checkbox" checked={selected.has(c.key)} disabled={!!c.acceptedBy} onChange={() => toggle(c)} id={'cand-' + c.key} aria-label={t('{name} を選ぶ', { name: c.name })} />
              <button className="rowmain" onClick={() => setFocus(c.key)}>
                <span className="title">{c.name}</span>
                <span className="meta">{t('関数 {f}・入口 {e}・ファイル {n}', { f: c.functions, e: c.entries.length, n: c.files.length })}</span>
              </button>
              {c.acceptedBy ? <span className="pill ok">{t('確定済み')} {c.acceptedBy}</span> : c.coveredBy ? <span className="pill warn" title={t('すでにある機能の範囲に、この候補の関数の大半が含まれています')}>{t('{f} に含まれる', { f: c.coveredBy })}</span> : c.entries.length > 0 ? <span className="pill info">{t('入口あり')}</span> : null}
            </li>
          ))}
          {visible.length === 0 && <li className="empty">{t('条件に合う候補はありません。')}</li>}
        </ul>

        <div className="accept" data-testid="accept" id="accept">
          <Readout block id="cand-selection" text={t('{n} 件を選択中（関数 {f}・入口 {e}）。複数を選ぶと 1 つの機能に束ねます。', { n: sum.count, f: sum.functions, e: sum.entries })} />
          <div className="fields">
            <input value={name} placeholder={t('機能の名前（必須）')} onChange={(e) => { setName(e.target.value); setNameTouched(true); }} aria-label={t('機能の名前')} data-field="feature-name" id="fld-feature-name" />
            <input value={summary} placeholder={t('説明（任意）')} onChange={(e) => setSummary(e.target.value)} id="fld-feature-summary" aria-label={t('説明')} />
            <button className="btn primary" disabled={busy || sum.count === 0 || name.trim() === ''} onClick={accept} data-action="accept" id="act-accept">{t('機能として確定する')}</button>
          </div>
        </div>
      </div>

      <div className="pane side">
        <h2>{t('候補の中身')}</h2>
        {detail ? (
          <div className="detail" data-testid="candidate-detail" id="candidate-detail">
            <div className="title">{detail.name}</div>
            <div className="muted">{detail.type}{detail.split ? t('（入口で分けた枝）') : ''}</div>
            <h3>{t('入口')}</h3>
            {detail.entries.length === 0 ? <p className="muted">{t('入口はありません（型のまとまりです）。')}</p> : <ul className="plain">{detail.entries.map((e) => <li key={e.name}>{e.name} <span className="pill">{v(e.kind)}</span></li>)}</ul>}
            <h3>{t('ファイル')}</h3>
            <ul className="plain">{detail.files.map((f) => <li key={f}><code>{f}</code></li>)}</ul>
            <h3>{detail.members.length < detail.functions ? t('関数（{n} 件のうち {m} 件）', { n: detail.functions, m: detail.members.length }) : t('関数（{n} 件）', { n: detail.functions })}</h3>
            <ul className="plain">{detail.members.map((m) => <li key={m}><code>{m}</code></li>)}</ul>
          </div>
        ) : <p className="muted">{t('左の候補を選ぶと、入口・ファイル・関数を見られます。')}</p>}

        <h2>{t('確定済みの機能')}</h2>
        <FeatureTable items={feats.data?.items ?? []} onRenamed={reloadAll} />
      </div>
    </section>
  );
}

function FeatureTable({ items, onRenamed }: { items: { id: string; name: string; status: string; entries: number; include: number; exclude: number; fromAnalysis: boolean }[]; onRenamed: () => void }) {
  const t = useLang().t;
  const { run, busy } = useCommand();
  const [editing, setEditing] = useState<string | null>(null);
  const [draft, setDraft] = useState('');
  const save = async (id: string) => {
    const r = await run('features.rename', { id, name: draft.trim() }, t('名前を付け直しました'));
    if (r) { setEditing(null); onRenamed(); }
  };
  if (items.length === 0) return <p className="muted">{t('まだありません。')}</p>;
  return (
    <table className="table" aria-label={t('確定済みの機能')} data-table="features">
      <thead><tr><th>ID</th><th>{t('名前')}</th><th>{t('入口')}</th><th /></tr></thead>
      <tbody>
        {items.map((f) => (
          <tr key={f.id}>
            <td><code>{f.id}</code></td>
            <td>{editing === f.id
              ? <input autoFocus value={draft} onChange={(e) => setDraft(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') void save(f.id); if (e.key === 'Escape') setEditing(null); }} id="fld-rename" aria-label={t('新しい名前')} />
              : f.name}</td>
            <td>{f.entries}</td>
            <td>{editing === f.id
              ? <><button className="btn small primary" disabled={busy || draft.trim() === '' || draft.trim() === f.name} onClick={() => save(f.id)} id="act-rename-save">{t('保存')}</button> <button className="btn small" onClick={() => setEditing(null)} id="act-rename-cancel">{t('やめる')}</button></>
              : <button className="btn small" onClick={() => { setEditing(f.id); setDraft(f.name); }} data-rename={f.id} id={'rename-' + f.id}>{t('名前を直す')}</button>}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
