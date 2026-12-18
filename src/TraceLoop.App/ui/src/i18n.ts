// 画面の言語（日本語・英語）の切り替え（純粋な部分。DOM・React に依存しない。Node のテストで確かめる）。
// 設計（spec 05 §5.8）:
//  1. 画面の文言は **日本語の原文そのものをキー**にして `t('台帳の概要')` と書く。日本語では原文がそのまま出る。英語は下の辞書（i18n-en.ts）から引き、
//     辞書に無ければ日本語の原文にする（落ちない）。`{n}` のような差し込みは `t('{n} 件', { n: 3 })`。辞書の抜け・差し込みの食い違いはテストが見つける。
//  2. 台帳に保存されている語（状態・種類・健全度など。値は日本語で保存する [仮案-10]）は、表示のときだけ英語にする（`vocab`）。保存する値は変えない。
//  3. 台帳の記載事項（機能名・説明・質問・回答・案・メモなど、人が入力した文）は翻訳しない。どの言語でも入力・保存・表示できる（UTF-8）。
//  4. 言語は利用者ごとの設定（localStorage）。`?lang=ja|en` が最優先、なければ保存した値、なければ OS の言語。
// 注意: Node の型除去(--experimental-strip-types)でそのまま動くよう、enum・コンストラクターの引数プロパティを使わない。
import { EN, EN_VOCAB } from './i18n-en.ts';

export type Lang = 'ja' | 'en';
export const LANGS: { id: Lang; label: string }[] = [{ id: 'ja', label: '日本語' }, { id: 'en', label: 'English' }];
export const STORAGE_KEY = 'traceloop.lang';

export type Params = Record<string, string | number>;
export type T = (msgid: string, params?: Params) => string;

const fill = (s: string, p?: Params) => (p ? s.replace(/\{(\w+)\}/g, (m, k) => (k in p ? String(p[k]) : m)) : s);

/** 翻訳。日本語は原文のまま、英語は辞書（無ければ原文）。差し込みを埋める */
export function translate(lang: Lang, msgid: string, params?: Params): string {
  return fill(lang === 'en' ? (EN[msgid] ?? msgid) : msgid, params);
}

export const makeT = (lang: Lang): T => (msgid, params) => translate(lang, msgid, params);

/** 台帳に保存された語の表示。英語のときだけ辞書で引き、無ければそのまま（未知の語・人が入力した語は変えない） */
export function vocab(lang: Lang, word: string): string {
  return lang === 'en' ? (EN_VOCAB[word] ?? word) : word;
}

/** 言語の決め方: URL の ?lang= → 保存した値 → OS の言語（日本語なら ja、それ以外は en） */
export function detectLang(search: string, stored: string | null | undefined, navLang: string | undefined): Lang {
  const q = new URLSearchParams(search).get('lang');
  if (q === 'ja' || q === 'en') return q;
  if (stored === 'ja' || stored === 'en') return stored;
  return (navLang ?? '').toLowerCase().startsWith('ja') ? 'ja' : 'en';
}
