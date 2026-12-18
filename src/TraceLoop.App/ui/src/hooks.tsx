import { createContext, useCallback, useContext, useEffect, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { BridgeClient, BridgeError } from './client.ts';
import type { CallOptions } from './client.ts';
import type { Methods } from './contract.generated.ts';
import { errorLine } from './model.ts';
import { useT } from './i18n.tsx';

// ---- 通信の文脈 ----
/** changed: 台帳に書き込んだことを知らせる（上の帯の件数など、画面をまたぐ表示を読み直す） */
export const Ctx = createContext<{ client: BridgeClient; toast: (text: string, tone?: 'ok' | 'error') => void; changed: () => void } | null>(null);
export function useApp() {
  const c = useContext(Ctx);
  if (!c) throw new Error('App の外では使えません');
  return c;
}

/** 読み取り（Query）を呼んで、読み込み中・失敗・再読込を持つ。payload は JSON 文字列で比べ、変わったら読み直す */
/** opts: 時間のかかる照合などは deadlineMs を長くする（既定は読み取り 10 秒） */
export function useQuery<K extends keyof Methods & string>(type: K, payload: Methods[K]['in'], opts?: CallOptions) {
  const { client } = useApp();
  const [state, setState] = useState<{ loading: boolean; data?: Methods[K]['out']; error?: BridgeError | Error }>({ loading: true });
  const key = JSON.stringify(payload);
  const seq = useRef(0);
  const reload = useCallback(() => {
    const my = ++seq.current;
    setState((s) => ({ ...s, loading: true }));
    client.call(type, JSON.parse(key), opts ?? {}).then(
      (data) => { if (my === seq.current) setState({ loading: false, data }); },
      (error) => { if (my === seq.current) setState({ loading: false, error }); },
    );
  }, [client, type, key, opts?.deadlineMs]);
  useEffect(() => { reload(); return () => { seq.current++; }; }, [reload]);
  return { ...state, reload };
}

/** 書き込み（Command）を呼ぶ。成功・失敗を通知にする。二重の実行を防ぐ */
export function useCommand() {
  const { client, toast, changed } = useApp();
  const t = useT();
  const [busy, setBusy] = useState(false);
  const run = useCallback(async <K extends keyof Methods & string>(type: K, payload: Methods[K]['in'], okText?: string, opts?: CallOptions): Promise<Methods[K]['out'] | undefined> => {
    if (busy) return undefined;
    setBusy(true);
    try {
      const r = await client.call(type, payload, opts ?? {});
      changed();
      if (okText) toast(okText, 'ok');
      return r;
    } catch (e) {
      toast(errorLine(e, t), 'error');
      return undefined;
    } finally { setBusy(false); }
  }, [client, toast, changed, busy, t]);
  return { run, busy };
}


export function Banner({ tone, children }: { tone: 'warn' | 'error' | 'info'; children: ReactNode }) {
  return <div className={'banner ' + tone} role={tone === 'error' ? 'alert' : undefined}>{children}</div>;
}

/** 通信の失敗を画面の中に出す（E_NOT_FOUND は「先にやること」の案内） */
export function LoadError({ error, onRetry }: { error: unknown; onRetry?: () => void }) {
  const t = useT();
  const code = error instanceof BridgeError ? error.code : '';
  return (
    <Banner tone={code === 'E_NOT_FOUND' ? 'info' : 'error'}>
      <div>{errorLine(error, t)}</div>
      {onRetry && <button className="btn" onClick={onRetry}>{t('読み直す')}</button>}
    </Banner>
  );
}

/**
 * 画面の外（UI Automation・StateScope）から読める短い文（件数・選択の要約など。spec 05 §5.10 [仮案-56]）。
 * Chromium は役割も名前も無い span / div を UI Automation の木から省くので、id だけでは見えない。
 * `role="status"` と、表示と同じ文の `aria-label` を付けて、AutomationId = id・Name = 文として出す。
 */
export function Readout({ testid, id, text, className, block, title }: { testid?: string; id?: string; text: string; className?: string; block?: boolean; title?: string }) {
  const p = { className, title, 'data-testid': testid, id: id ?? testid, role: 'status', 'aria-label': text };
  return block ? <div {...p}>{text}</div> : <span {...p}>{text}</span>;
}

/** 画面の見出し。ドリルダウンで来たときは、見出しの左に「戻る」ボタンを出す */
export function ScreenTitle({ children, onBack, backLabel }: { children: ReactNode; onBack?: () => void; backLabel?: string }) {
  const t = useT();
  return (
    <div className="titlebar">
      {onBack && <button className="btn back" onClick={onBack} data-action="back" id="act-back" title={t('{name}に戻る', { name: backLabel ?? t('前の画面') })}>← {backLabel ?? t('戻る')}</button>}
      <h1>{children}</h1>
    </div>
  );
}
