import { createContext, useCallback, useContext, useEffect, useMemo, useState } from 'react';
import type { ReactNode } from 'react';
import { detectLang, makeT, STORAGE_KEY, vocab } from './i18n.ts';
import type { Lang, T } from './i18n.ts';

interface LangApi { lang: Lang; setLang: (l: Lang) => void; t: T; v: (word: string) => string }
const LangCtx = createContext<LangApi | null>(null);

function stored(): string | null {
  try { return localStorage.getItem(STORAGE_KEY); } catch { return null; }   // 保存できない環境でも動く
}

export function LangProvider({ children }: { children: ReactNode }) {
  const [lang, setLangState] = useState<Lang>(() => detectLang(location.search, stored(), navigator.language));
  const setLang = useCallback((l: Lang) => {
    setLangState(l);
    try { localStorage.setItem(STORAGE_KEY, l); } catch { /* 保存できなくても、この画面の間は切り替わる */ }
  }, []);
  useEffect(() => { document.documentElement.lang = lang; }, [lang]);
  const api = useMemo<LangApi>(() => ({ lang, setLang, t: makeT(lang), v: (w) => vocab(lang, w) }), [lang, setLang]);
  return <LangCtx.Provider value={api}>{children}</LangCtx.Provider>;
}

export function useLang(): LangApi {
  const c = useContext(LangCtx);
  if (!c) throw new Error('LangProvider の外では使えません');
  return c;
}
export const useT = () => useLang().t;
