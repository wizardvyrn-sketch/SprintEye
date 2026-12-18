// システムマップの純粋なロジック（選択の近傍・絞り込みの減光・全体の指標・要注意の一覧）。DOM に依存しない。Node のテストで確かめる。
import type { MapResult } from './contract.generated.ts';

export type SelKind = 'f' | 'd' | 'i' | 'q';
export interface Sel { kind: SelKind; id: string }
export interface Layers { data: boolean; items: boolean; talks: boolean }
export const DEFAULT_LAYERS: Layers = { data: true, items: true, talks: true };

const OPEN_ITEM = ['未着手', '協議待ち', '実装済み', 'テスト済み'];
/** 範囲の食い違いの見出し（原文。表示のとき t()）。関数が当たっている機能では「当たる関数が無い」と言わない（spec 05 §5.5.12） */
export function scopeHeading(f: { functions: number; scopeNotAnalysed?: boolean; scopeNotes?: unknown[] }): string | null {
  if (f.scopeNotAnalysed) return 'C# 以外のファイルだけの範囲です（解析の対象外）';
  if (!f.scopeNotes?.length) return null;
  return f.functions === 0 ? '範囲の指定に当たる C# の関数がありません' : '関数に当たらない指定があります';
}

/** 理由の語（原文） */
export const SCOPE_REASON: Record<string, string> = {
  notAnalysed: '解析の対象外（C# 以外）',
  missing: 'ディスクに見つからない',
  noHit: '当たらない（解析に該当する関数が無い）',
  excluded: '「除く」指定で全部外れている',
  entryMissing: '入口のファイルがディスクに見つからない',
  entryNoHit: '入口の関数が解析に見つからない（改名・削除の可能性）',
  noScope: '範囲の指定（入口・含める）がありません',
};

export const isOpenItem = (status: string) => OPEN_ITEM.includes(status);
export const isExcludedItem = (status: string) => status === '対象外';

/** 衛星（地図の機能の周りの小さい丸）の最大数。超えた分は「ほか n」で数だけ示す */
export const SAT_MAX = 10;

/** アイテムを「未完了 → 完了 → 対象外」に分ける（それぞれ元の順を保つ）。対象外は一覧では畳み、衛星には出さない */
export function groupItems<T extends { status: string }>(items: T[]): { open: T[]; done: T[]; excluded: T[] } {
  return {
    open: items.filter((i) => isOpenItem(i.status)),
    done: items.filter((i) => !isOpenItem(i.status) && !isExcludedItem(i.status)),
    excluded: items.filter((i) => isExcludedItem(i.status)),
  };
}

/** 地図の衛星に出すアイテム: 未完了を先に、足りなければ完了。対象外は出さない。未完了が 1 件でもあれば必ず先頭に出る。more = 出しきれなかった数（対象外は数えない） */
export function orbitItems<T extends { status: string }>(items: T[], max = SAT_MAX): { shown: T[]; more: number } {
  const g = groupItems(items);
  const ordered = [...g.open, ...g.done];
  return { shown: ordered.slice(0, max), more: Math.max(0, ordered.length - max) };
}

/** 機能に紐づかないアイテム（仕様書・テスト・検証の定義など。地図の泡には出ない）。未完了を先に、最大 max 件まで一覧に出す。G */
export function unlinkedItems(m: MapResult, max = 20): { total: number; open: number; shown: MapResult['items']; more: number } {
  const all = m.items.filter((i) => !i.feature);
  const g = groupItems(all);
  const ordered = [...g.open, ...g.done];
  return { total: all.length, open: g.open.length, shown: ordered.slice(0, max), more: Math.max(0, ordered.length - max) };
}

export const isOpenTalk = (status: string) => status === '未回答' || status === '案提示・決定待ち';

/** 選んだ要素に連なる要素の ID の集合（自分を含む）。何も選ばなければ null（全部が明るい）。 */
export function neighbors(m: MapResult, sel: Sel | null): Set<string> | null {
  if (!sel) return null;
  const s = new Set<string>([sel.id]);
  if (sel.kind === 'f') {
    m.edges.filter((e) => e.feature === sel.id).forEach((e) => s.add(e.data));
    m.items.filter((i) => i.feature === sel.id).forEach((i) => s.add(i.id));
    m.talks.filter((t) => t.features.includes(sel.id)).forEach((t) => s.add(t.id));
  } else if (sel.kind === 'd') {
    m.edges.filter((e) => e.data === sel.id).forEach((e) => s.add(e.feature));
  } else if (sel.kind === 'i') {
    const it = m.items.find((i) => i.id === sel.id);
    if (it?.feature) s.add(it.feature);
    m.talks.filter((t) => t.blocks.includes(sel.id)).forEach((t) => { s.add(t.id); t.features.forEach((f) => s.add(f)); });
  } else {
    const t = m.talks.find((q) => q.id === sel.id);
    t?.features.forEach((f) => s.add(f));
    t?.blocks.forEach((i) => s.add(i));
  }
  return s;
}

/** 変更要求での絞り込み: その変更要求のアイテム・属する機能・アイテムを止める協議だけ明るい。null なら絞らない。 */
export function crFocus(m: MapResult, cr: string | null): Set<string> | null {
  if (!cr) return null;
  const s = new Set<string>();
  const its = m.items.filter((i) => i.cr === cr);
  its.forEach((i) => { s.add(i.id); if (i.feature) s.add(i.feature); });
  m.talks.filter((t) => t.blocks.some((b) => its.some((i) => i.id === b))).forEach((t) => s.add(t.id));
  m.edges.filter((e) => s.has(e.feature)).forEach((e) => s.add(e.data));
  return s;
}

/** 「未完了だけ」: 未了の機能・アイテム・未決の協議と、それらに連なるデータだけ明るい。 */
export function openFocus(m: MapResult): Set<string> {
  const s = new Set<string>();
  m.features.filter((f) => f.openItems > 0 || f.openTalks > 0).forEach((f) => s.add(f.id));
  m.items.filter((i) => isOpenItem(i.status)).forEach((i) => { s.add(i.id); if (i.feature) s.add(i.feature); });
  m.talks.filter((t) => isOpenTalk(t.status)).forEach((t) => { s.add(t.id); t.features.forEach((f) => s.add(f)); });
  m.edges.filter((e) => s.has(e.feature)).forEach((e) => s.add(e.data));
  return s;
}

/** 要素が明るいか。複数の絞り込みは「すべてを満たす」ものだけ明るい。 */
export function lit(id: string, ...sets: (Set<string> | null)[]): boolean {
  return sets.every((s) => s === null || s.has(id));
}

export interface Metrics { features: number; items: number; openItems: number; talks: number; openTalks: number; need: number; check: number; ok: number; attention: number }
export function metrics(m: MapResult): Metrics {
  return {
    features: m.features.length, items: m.items.length, openItems: m.items.filter((i) => isOpenItem(i.status)).length,
    talks: m.talks.length, openTalks: m.talks.filter((t) => isOpenTalk(t.status)).length,
    need: m.features.filter((f) => f.health === '要対応').length, check: m.features.filter((f) => f.health === '要確認').length, ok: m.features.filter((f) => f.health === '良好').length,
    attention: m.features.filter((f) => f.health !== '良好').length,
  };
}

/** 要注意（重い順）: 要対応 → 要確認、同じなら未完了の多い順。 */
export function attentionList(m: MapResult) {
  const rank = (h: string) => (h === '要対応' ? 0 : h === '要確認' ? 1 : 2);
  return m.features.filter((f) => f.health !== '良好')
    .sort((a, b) => rank(a.health) - rank(b.health) || (b.openItems + b.openTalks) - (a.openItems + a.openTalks) || a.id.localeCompare(b.id));
}

/** 変更要求ごとの進み具合（完了／全体） */
export const crProgress = (done: number, total: number) => (total === 0 ? 0 : Math.round((done / total) * 100));

export function healthTone(h: string): 'ok' | 'warn' | 'err' { return h === '要対応' ? 'err' : h === '要確認' ? 'warn' : 'ok'; }
export function itemTone(status: string): 'muted' | 'warn' | 'info' | 'ok' { return status === '協議待ち' ? 'warn' : status === '未着手' ? 'muted' : status === '実装済み' || status === 'テスト済み' ? 'info' : 'ok'; }
