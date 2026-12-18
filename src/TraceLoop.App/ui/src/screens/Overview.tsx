import { Banner, LoadError, Readout, useQuery } from '../hooks.tsx';
import { useLang } from '../i18n.tsx';
import { SWEEP_KINDS } from '../model.ts';

type Go = (s: 'features' | 'discussions', id?: string) => void;

export function Overview({ go }: { go: Go }) {
  const { t, v } = useLang();
  const info = useQuery('app.info', {});
  if (info.loading && !info.data) return <p className="muted">{t('読み込み中…')}</p>;
  if (info.error) return <LoadError error={info.error} onRetry={info.reload} />;
  const d = info.data!;
  const unanalysed = d.roots.filter((r) => !r.analysis);
  return (
    <section data-testid="overview" id="overview" aria-label={t('台帳の概要')}>
      <h1>{t('台帳の概要')}</h1>
      <p className="muted path" title={d.ledger}>{d.ledger}</p>
      <div className="cards">
        <Card id="card-features" n={d.counts.features} label={t('機能')} />
        <Card id="card-tests" n={d.counts.tests} label={t('検査事項')} />
        <Card id="card-changes" n={d.counts.changes} label={t('変更要求')} />
        <Card id="card-discussions" n={d.counts.discussions} label={t('協議事項')} sub={t('未決 {n}', { n: d.counts.openDiscussions })} warn={d.counts.openDiscussions > 0} />
      </div>
      <h2>{t('ソースの解析')}</h2>
      <table className="table" aria-label={t('解析の状況')}>
        <thead><tr><th>root</th><th>{t('入力の品質')}</th><th>{t('記号')}</th><th>{t('解析した日時')}</th></tr></thead>
        <tbody>
          {d.roots.map((r) => (
            <tr key={r.name}>
              <td>{r.name}</td>
              {r.analysis ? <><td><span className={'pill ' + (r.analysis.level === '良好' ? 'ok' : 'warn')}>{v(r.analysis.level)}</span></td><td>{r.analysis.symbols}</td><td>{r.analysis.at}</td></>
                : <td colSpan={3} className="muted">{t('まだ解析していません')}（<code>trace scan --reverse</code>）</td>}
            </tr>
          ))}
        </tbody>
      </table>
      {unanalysed.length > 0 && <Banner tone="info"><span>{t('機能候補を出すには、先にソースを解析してください')}: <code>trace scan --reverse</code></span></Banner>}
      <Sweep go={go} />
      <h2>{t('次にすること')}</h2>
      <div className="actions">
        <button className="btn primary" onClick={() => go('features')} data-go="features" id="go-features">{t('機能候補を確定する')}</button>
        <button className="btn" onClick={() => go('discussions')} data-go="discussions" id="go-discussions">{t('未決の協議を見る（{n}）', { n: d.counts.openDiscussions })}</button>
      </div>
    </section>
  );
}

function Card({ id, n, label, sub, warn }: { id: string; n: number; label: string; sub?: string; warn?: boolean }) {
  return <div className={'card' + (warn ? ' warn' : '')}><Readout block className="num" id={id} text={String(n)} /><div className="label">{label}</div>{sub && <div className="sub">{sub}</div>}</div>;
}

const SWEEP_SHOW = 50;   // 1 種類で出す件数の上限（残りは trace sweep で見る）

/** 台帳の点検（trace sweep と同じ計算。何も書かない）。記録どうしの食い違い・放置・やり忘れを種類ごとに出す。指摘の文は本体の日本語のまま */
function Sweep({ go }: { go: Go }) {
  const { t, v } = useLang();
  const sw = useQuery('sweep.run', {});
  const d = sw.data;
  return (
    <section data-testid="sweep" id="sweep" aria-label={t('点検')}>
      <h2>{t('点検')}</h2>
      {sw.loading && !d && <p className="muted">{t('読み込み中…')}</p>}
      {sw.error && !d && <LoadError error={sw.error} onRetry={sw.reload} />}
      {d && (
        <>
          <p className="muted" data-testid="sweep-summary" id="sweep-summary">
            {d.findings.length === 0 ? t('指摘はありません。') : t('指摘 {n} 件（警告 {w}・情報 {i}）', { n: d.findings.length, w: d.warnings, i: d.infos })}
            {!d.analysed && ' ' + t('ソースとの照合は、先に解析してください（trace sweep --reverse）。')}
            {' '}<button className="btn small" onClick={sw.reload} data-action="sweep-again" id="act-sweep-again">{t('点検し直す')}</button>
          </p>
          {SWEEP_KINDS.map((k) => {
            const rows = d.findings.filter((f) => f.code === k.code);
            if (rows.length === 0) return null;
            return (
              <details key={k.code} className="sweepgroup" data-kind={k.code} open={rows.some((r) => r.severity === '警告')}>
                <summary>{t(k.label)}（{rows.length}）</summary>
                <ul className="list">
                  {rows.slice(0, SWEEP_SHOW).map((f, i) => (
                    <li key={i} className="row" data-subject={f.subject}>
                      <span className="rowmain">
                        <span className="title"><span className={'pill ' + (f.severity === '警告' ? 'warn' : 'info')}>{v(f.severity)}</span> {f.message}</span>
                        {f.suggest && <span className="meta">→ {f.suggest}</span>}
                      </span>
                      {f.subject.startsWith('Q') && <button className="btn small" onClick={() => go('discussions', f.subject)} data-action="sweep-open">{t('未決一覧で開く')}</button>}
                    </li>
                  ))}
                  {rows.length > SWEEP_SHOW && <li className="empty">{t('ほか {n} 件（全部は trace sweep）', { n: rows.length - SWEEP_SHOW })}</li>}
                </ul>
              </details>
            );
          })}
        </>
      )}
    </section>
  );
}
