import { useCallback, useEffect, useRef, useState } from 'react';
import type { BridgeClient } from './client.ts';
import { Ctx, Readout } from './hooks.tsx';
import { LangProvider, useLang } from './i18n.tsx';
import { LANGS } from './i18n.ts';
import { toastAttrs } from './model.ts';
import { Overview } from './screens/Overview.tsx';
import { Features } from './screens/Features.tsx';
import { Discussions } from './screens/Discussions.tsx';
import { Changes } from './screens/Changes.tsx';
import { SystemMap } from './screens/SystemMap.tsx';
import { Workflow } from './screens/Workflow.tsx';
import type { MapMemo } from './screens/SystemMap.tsx';
import type { AppInfoResult, WfState } from './contract.generated.ts';

type Screen = 'workflow' | 'map' | 'overview' | 'features' | 'changes' | 'discussions';
// 見出しは日本語の原文（表示のとき t() で言語に合わせる）
const NAV: { id: Screen; label: string }[] = [
  { id: 'workflow', label: 'はじめる' },
  { id: 'map', label: 'システムマップ' },
  { id: 'overview', label: '台帳の概要' },
  { id: 'features', label: '機能候補の確定' },
  { id: 'changes', label: '変更要求' },
  { id: 'discussions', label: '未決一覧' },
];

export function App({ client }: { client: BridgeClient }) {
  return <LangProvider><Shell client={client} /></LangProvider>;
}

function Shell({ client }: { client: BridgeClient }) {
  const { t, v, lang, setLang } = useLang();
  const initial = (new URLSearchParams(location.search).get('screen') as Screen | null) ?? 'map';
  const [screen, setScreen] = useState<Screen>(NAV.some((n) => n.id === initial) ? initial : 'map');
  // 台帳がまだ無い（はじめての起動）ときは「はじめる」だけ。台帳が決まったら、ほかの画面が使える
  const wf = useWf(client);
  const hasLedger = !!wf.state?.ledger;
  const noLedger = !!wf.state && !wf.state.ledger;
  useEffect(() => { if (noLedger) setScreen('workflow'); }, [noLedger]);
  const shownNav = noLedger ? NAV.filter((n) => n.id === 'workflow') : NAV;
  const [focusId, setFocusId] = useState<string | undefined>(undefined);
  const [back, setBack] = useState<Screen | null>(null);
  const mapMemo = useRef<MapMemo>({});   // 地図の選択・絞り込みを、ほかの画面へ行って戻っても残す
  const nav = useCallback((s: Screen) => { setBack(null); setFocusId(undefined); setScreen(s); }, []);
  /** 画面の中のボタンから別の画面へ（ドリルダウン）。戻り先を覚える */
  const goFrom = useCallback((from: Screen) => (s: Screen, id?: string) => { setBack(from); setFocusId(id); setScreen(s); }, []);
  const goBack = useCallback(() => { if (back) { setScreen(back); setBack(null); setFocusId(undefined); } }, [back]);
  const backLabel = back ? t(NAV.find((n) => n.id === back)!.label) : undefined;
  const backProps = back && back !== screen ? { onBack: goBack, backLabel } : {};
  const [toasts, setToasts] = useState<{ id: number; text: string; tone: 'ok' | 'error' }[]>([]);
  const toast = useCallback((text: string, tone: 'ok' | 'error' = 'ok') => {
    const id = Date.now() + Math.random();
    setToasts((x) => [...x.slice(-3), { id, text, tone }]);
    setTimeout(() => setToasts((x) => x.filter((y) => y.id !== id)), tone === 'error' ? 8000 : 3500);
  }, []);
  // 書き込みのたび（useCommand）と、ワークフローの状態を読み直したとき（取り込みのあと）に、上の帯の件数を読み直す
  const [rev, setRev] = useState(0);
  const changed = useCallback(() => setRev((n) => n + 1), []);
  const info = useInfo(client, wf.state?.ledger, rev, wf.state, screen);
  useEffect(() => { document.title = info ? `${info.system} — TraceLoop` : 'TraceLoop'; }, [info]);
  return (
    <Ctx.Provider value={{ client, toast, changed }}>
      <div className="shell">
        <aside className="nav" aria-label={t('画面')}>
          <div className="brand">TraceLoop</div>
          {shownNav.map((n) => (
            <button key={n.id} className={'navitem' + (screen === n.id ? ' on' : '')} onClick={() => nav(n.id)} data-nav={n.id} id={'nav-' + n.id}>{t(n.label)}</button>
          ))}
          <div className="langsw" role="group" aria-label={t('言語')}>
            {LANGS.map((l) => (
              <button key={l.id} className={'langbtn' + (lang === l.id ? ' on' : '')} onClick={() => setLang(l.id)} data-lang={l.id} id={'lang-' + l.id} aria-pressed={lang === l.id} lang={l.id}>{l.label}</button>
            ))}
          </div>
          <div className="navfoot">{t('契約')} v{client.hello_?.contract ?? '?'}・{client.hello_?.app ?? ''}</div>
        </aside>
        <main className="main" data-screen={screen} key={wf.state?.ledger ?? 'none'}>
          <header className="project" data-testid="project" id="project" aria-label={t('プロジェクト')}>
            <span className="plabel">{t('プロジェクト')}</span>
            <span className="pname" title={info?.ledger}>{info?.system ?? (noLedger ? t('台帳がありません') : '…')}</span>
            {info?.roots.map((r) => (
              <Readout key={r.name} className="pchip" id={'source-' + r.name} title={r.analysis ? t('解析した日時 {at}', { at: r.analysis.at }) : t('まだ解析していません')}
                text={`${t('ソース')} ${r.name}${r.analysis ? t('・記号 {n}・入力 {level}', { n: r.analysis.symbols, level: v(r.analysis.level) }) : t('（未解析）')}`} />
            ))}
            {info && <Readout className="pchip" testid="project-counts" text={t('機能 {f}・変更要求 {c}・未決 {q}', { f: info.counts.features, c: info.counts.changes, q: info.counts.openDiscussions })} />}
            <span className="ppath">{info?.ledger}</span>
          </header>
          {!wf.state && <p className="muted">{t('読み込み中…')}</p>}
          {screen === 'workflow' && wf.state && (
            <Workflow state={wf.state} reload={wf.reload} go={(s) => nav(s)} onLedger={() => wf.reload()} />
          )}
          {hasLedger && screen === 'map' && <SystemMap go={goFrom('map')} memo={mapMemo} />}
          {hasLedger && screen === 'overview' && <Overview go={(s, id) => goFrom('overview')(s, id)} />}
          {hasLedger && screen === 'features' && <Features {...backProps} />}
          {hasLedger && screen === 'changes' && <Changes focusId={focusId} {...backProps} />}
          {hasLedger && screen === 'discussions' && <Discussions focusId={focusId} {...backProps} />}
        </main>
        <div className="toasts" role="status" aria-live="polite">
          {/* 最新の成功・失敗の通知にだけ id・role・aria-label（画面の外からの確認用。spec 05 §5.10）。
              WebView2 は id だけを外しても UI Automation に伝えず、古い通知が消えるまで同じ id に見えるので、role と aria-label も一緒に外す */}
          {toasts.map((x) => <div key={x.id} className={'toast ' + x.tone} {...toastAttrs(toasts, x)}>{x.text}</div>)}
        </div>
      </div>
    </Ctx.Provider>
  );
}

function useInfo(client: BridgeClient, ledger: string | null | undefined, rev: number, wfState: WfState | undefined, screen: Screen) {
  const [info, setInfo] = useState<AppInfoResult | null>(null);
  const seq = useRef(0);
  // 台帳が決まっていないときは呼ばない（app.info は台帳に結び付いた要求）。
  // 台帳が切り替わったとき・書き込んだとき（rev。地図の「読み直す」も）・ワークフローの状態を読み直したとき（取り込みのあと）・
  // 画面を移ったとき（画面の外で台帳が変わると、移った先の画面と帯が食い違う）に読み直す。
  // 古い応答が新しい応答を上書きしないよう、最後に出した要求の結果だけを使う
  useEffect(() => {
    const my = ++seq.current;
    if (!ledger) { setInfo(null); return; }
    client.call('app.info', {}).then((r) => { if (my === seq.current) setInfo(r); }, () => { if (my === seq.current) setInfo(null); });
  }, [client, ledger, rev, wfState, screen]);
  return info;
}

/** ワークフローの状態（いまの台帳・取り込みの件数・既定の置き場所の台帳）。台帳を作る・開く・取り込むたびに読み直す */
function useWf(client: BridgeClient) {
  const [state, setState] = useState<WfState | undefined>(undefined);
  const reload = useCallback(() => { client.call('wf.state', {}).then((r) => setState(r), () => setState(undefined)); }, [client]);
  useEffect(() => { reload(); }, [reload]);
  return { state, reload };
}
