// 画面の純粋なロジック（DOM・通信に依存しない。Node のテストで確かめる）。
// 注意: Node の型除去(--experimental-strip-types)でそのまま動くよう、enum・コンストラクターの引数プロパティを使わない。
import type { CandidateInfo, CrItemInfo, ImpactHitsResult, QaItem, ScreenCandidateInfo, StartInfo, VerifyFindingInfo } from './contract.generated.ts';
import type { T } from './i18n.ts';

// ---- 機能候補 ----

export const MIN_SIZE_OPTIONS = [0, 3, 5, 10, 25] as const;

/** 候補の絞り込み。確定済みは既定で隠す。大きい順（同じ大きさは名前の順）は C# が並べた順を保つ */
export function filterCandidates(items: CandidateInfo[], opts: { min: number; showAccepted: boolean; text: string }): CandidateInfo[] {
  const t = opts.text.trim().toLowerCase();
  return items.filter((c) =>
    c.functions >= opts.min
    && (opts.showAccepted || !c.acceptedBy)
    && (t === '' || c.name.toLowerCase().includes(t) || c.type.toLowerCase().includes(t) || c.files.some((f) => f.toLowerCase().includes(t))));
}

/** 確定する候補の合計（選んだ候補の関数・入口の数）。結合の前に「どれだけ束ねるか」を見せる */
export function selectionSummary(items: CandidateInfo[], selected: ReadonlySet<string>): { count: number; functions: number; entries: number } {
  let functions = 0, entries = 0, count = 0;
  for (const c of items) if (selected.has(c.key)) { count++; functions += c.functions; entries += c.entries.length; }
  return { count, functions, entries };
}

/** 機能名の初期案。1 件なら候補の名前、複数なら最初の候補の名前に「ほか n 件」 */
export function suggestName(items: CandidateInfo[], selected: ReadonlySet<string>, t: T): string {
  const picked = items.filter((c) => selected.has(c.key));
  if (picked.length === 0) return '';
  return picked.length === 1 ? picked[0].name : t('{name} ほか {n} 件', { name: picked[0].name, n: picked.length - 1 });
}

// ---- 未決一覧 ----

export type QaTab = 'open' | 'unanswered' | 'proposed' | 'deferred' | 'decided' | 'answered' | 'withdrawn' | 'all';
export const QA_TABS: { id: QaTab; label: string }[] = [
  { id: 'open', label: '未決（未回答＋決定待ち）' },
  { id: 'unanswered', label: '未回答' },
  { id: 'proposed', label: '案提示・決定待ち' },
  { id: 'deferred', label: '保留' },
  { id: 'decided', label: '決定' },
  { id: 'answered', label: '回答済み' },
  { id: 'withdrawn', label: '取り下げ' },
  { id: 'all', label: 'すべて' },
];

const STATUS_OF: Record<QaTab, string[]> = {
  open: ['未回答', '案提示・決定待ち'],
  unanswered: ['未回答'],
  proposed: ['案提示・決定待ち'],
  deferred: ['保留'],
  decided: ['決定'],
  answered: ['回答済み（決定不要）'],
  withdrawn: ['取り下げ'],
  all: [],
};

export const LONG_DAYS = 14;

export function inTab(q: QaItem, tab: QaTab): boolean {
  const s = STATUS_OF[tab];
  return s.length === 0 || s.includes(q.status);
}

export function tabCounts(items: QaItem[]): Record<QaTab, number> {
  const r = {} as Record<QaTab, number>;
  for (const t of QA_TABS) r[t.id] = items.filter((q) => inTab(q, t.id)).length;
  return r;
}

/** 一覧の並び: 経過日数の長い順（不明は最後）→ ID */
export function sortQa(items: QaItem[]): QaItem[] {
  return [...items].sort((a, b) => (b.elapsedDays ?? -1) - (a.elapsedDays ?? -1) || a.id.localeCompare(b.id));
}

export function filterQa(items: QaItem[], tab: QaTab, text: string): QaItem[] {
  const t = text.trim().toLowerCase();
  return sortQa(items.filter((q) => inTab(q, tab) && (t === '' || q.id.toLowerCase().includes(t) || q.title.toLowerCase().includes(t) || (q.question ?? '').toLowerCase().includes(t))));
}

export function elapsedLabel(q: QaItem, t: T): string {
  if (q.elapsedDays == null) return t('日付なし');
  return q.elapsedDays >= LONG_DAYS ? t('長期（{n} 日）', { n: q.elapsedDays }) : t('{n} 日', { n: q.elapsedDays });
}

/** 状態の見た目の分類（色・強調に使う）。台帳の語のまま比べる */
export function statusTone(status: string): 'warn' | 'info' | 'ok' | 'muted' {
  if (status === '未回答') return 'warn';
  if (status === '案提示・決定待ち') return 'info';
  if (status === '決定' || status === '回答済み（決定不要）') return 'ok';
  return 'muted';
}

/** 採用の操作ができるか。取り下げ済みと、案が無いものは不可。決定済みは「決め直し」 */
export function canDecide(q: QaItem): { ok: boolean; redo: boolean } {
  return { ok: q.status !== '取り下げ' && q.alternatives.length > 0, redo: q.status === '決定' };
}

/** 点検（trace sweep）の指摘の種類と見出し（C# の LedgerSweep.Kinds と同じ並び。見出しだけ言語に合わせ、指摘の文は本体の日本語のまま出す） */
export const SWEEP_KINDS: { code: string; label: string }[] = [
  { code: 'S_PARENT_DONE', label: '親が結論済みなのに、派生した質問が未決' },
  { code: 'S_CHILDREN_DONE', label: '派生した質問がすべて解決したのに、親が未決' },
  { code: 'S_DEFER_EXPIRED', label: '保留の期限が過ぎた協議' },
  { code: 'S_LONG_OPEN', label: '長く未決の協議' },
  { code: 'S_REVIEW_STALE', label: '元の表の変更の確認が放置されている協議' },
  { code: 'S_UNLINKED', label: '機能・親・変更要求のどれにも結び付かない未決' },
  { code: 'S_ALT_OUTCOME', label: '決定と案の採否が食い違う協議' },
  { code: 'S_CR_CLOSED_OPEN_Q', label: '終わった変更要求に、未決の協議が残っている' },
  { code: 'S_WAIT_STATE', label: '開発アイテムの状態と、待っている協議の食い違い' },
  { code: 'S_Q_NOT_IN_CR', label: '待っている協議が、変更要求の協議の一覧に無い' },
  { code: 'S_NO_REFLECT', label: '決定したのに、反映する開発アイテムが無い' },
  { code: 'S_DECISION_CHANGED', label: '決定が変わったのに、確かめ直していない開発アイテム' },
  { code: 'S_RELATED_DECISION', label: '同じ機能の協議が決まった後も、確認されていない未決' },
  { code: 'S_SCOPE_MISSING', label: '機能の範囲の記号が、今のソースに見つからない' },
  { code: 'S_SCOPE_CHANGED', label: '機能の範囲の関数の本体が、確定したときから変わっている' },
  { code: 'S_RUN_STALE', label: '洗い出しの後に、ソースが変わっている' },
];

/** 台帳に書く「追加回答なしで進める」の決まり文句（Core の QaOps.ProceedReason と同じ。台帳には日本語で保存する） */
export const PROCEED_REASON = '追加回答なしで進める';

/** この協議に対して、画面で選べる「扱い」。案が無ければ「追加回答なしで進める」も選べる。決定済み・取り下げ済みは決め直し（採用案）以外は出さない */
export type Handling = 'answer' | 'proceed' | 'defer' | 'withdraw' | 'alt' | 'reopen';
export const HANDLING_LABEL: Record<Handling, string> = {
  answer: '回答を記録する', proceed: '追加回答なしで進める', defer: '保留にする', withdraw: '取り下げる', alt: '案を足す', reopen: '再協議に戻す',
};
export function handlings(q: QaItem): Handling[] {
  if (q.status === '決定') return [];
  if (q.status === '取り下げ') return ['reopen'];   // 取り下げた協議は、再協議に戻す以外はしない
  const r: Handling[] = q.status === '保留' ? ['reopen', 'answer'] : ['answer'];
  if (q.alternatives.length === 0 && q.status !== '回答済み（決定不要）') r.push('proceed');
  r.push('defer', 'withdraw', 'alt');
  return r;
}

/** 回答・取り下げなどで結論が出て、止めていたアイテムの待ちを解除できる扱いか（案のある協議の回答は結論ではない） */
export function concludes(q: QaItem, h: Handling): boolean {
  return h === 'proceed' || h === 'withdraw' || (h === 'answer' && q.alternatives.length === 0);
}

/** 履歴の理由（台帳の記載）を表示用にする。システムが書く決まり文句の部分だけ言語に合わせ、人が書いた理由はそのまま */
export function noteText(note: string, t: T): string {
  if (note === PROCEED_REASON) return t('追加回答なしで進める');
  if (note.startsWith(PROCEED_REASON + ': ')) return t('追加回答なしで進める') + ': ' + note.slice(PROCEED_REASON.length + 2);
  return note;
}

/** エラーを人が読む 1 行にする（内容は C# が入れない。コードは補助） */
export function errorLine(e: unknown, t: T): string {
  const x = e as { code?: string; message?: string } | null;
  // 本体（C#）のメッセージは日本語のまま（台帳の内容を含みうるので翻訳しない）。よくあるものは言語に合わせた定型文にする
  if (x?.code === 'E_LEDGER_BUSY') return t('台帳が別の操作で使われています。少し待ってからもう一度試してください');
  if (x?.code === 'E_TIMEOUT') return t('時間内に終わりませんでした。もう一度試してください');
  if (x && typeof x.message === 'string') return x.message;
  return t('不明なエラー');
}

/**
 * 通知のうち、その種類（成功・失敗）で最新のものの番号。画面の外（UI Automation・StateScope）から読む id
 * `toast-ok` / `toast-error` は、この 1 件にだけ付ける（id を重ねない。spec 05 §5.10 [仮案-56]）
 */
export function latestToast(toasts: readonly { id: number; tone: string }[], tone: string): number | undefined {
  for (let i = toasts.length - 1; i >= 0; i--) if (toasts[i].tone === tone) return toasts[i].id;
  return undefined;
}

/** 通知 1 件の属性。最新のものだけが id・role・aria-label を持つ（3 つは必ず一緒に付け外しする。spec 05 §5.10 [仮案-56]） */
export function toastAttrs(toasts: readonly { id: number; tone: string }[], x: { id: number; text: string; tone: string }): { id?: string; role?: 'note'; 'aria-label'?: string } {
  return x.id === latestToast(toasts, x.tone) ? { id: 'toast-' + x.tone, role: 'note', 'aria-label': x.text } : {};
}

// ---- 変更要求・動作確認（FN-14 の段 3） ----

/** 開発アイテムの進み具合（確認済み・対象外 = 済み）。完了の判定そのものは本体（trace cr close）が導出する。ここは表示の目安 */
export function itemProgress(items: CrItemInfo[]): { done: number; total: number; cleaned: number } {
  return { done: items.filter((i) => i.status === '確認済み' || i.status === '対象外').length, total: items.length, cleaned: items.filter((i) => i.status === '確認済み' && i.method === '整理').length };
}

/** 照合の指摘の種類（本体の語）。並べる順と色。シナリオが無い・通っていないものは警告、記録が無い・古いは要確認 */
export const VERIFY_KINDS: { kind: string; tone: 'warn' | 'info' }[] = [
  { kind: '判断できない', tone: 'warn' }, { kind: '確認点なし', tone: 'warn' }, { kind: '実行するシナリオなし', tone: 'warn' }, { kind: '機能を使うシナリオなし', tone: 'warn' },
  { kind: 'シナリオなし', tone: 'warn' }, { kind: '通っていない', tone: 'warn' }, { kind: '通っていない（確認点）', tone: 'warn' },
  { kind: '単体テストが届かない', tone: 'warn' },   // 0.84A
  { kind: '言語の境目の見直し', tone: 'info' },   // 0.85A（推定）
  { kind: '揺れている', tone: 'warn' }, { kind: '時間に依る変更', tone: 'info' }, { kind: '環境に依る変更', tone: 'info' },   // 0.87A
  { kind: '古い', tone: 'info' }, { kind: '実行の記録なし', tone: 'info' }, { kind: '確認点なし（直接）', tone: 'info' },
];

/** 指摘を種類ごとにまとめる（決まった順。知らない種類は最後に、出た順で） */
export function groupFindings(fs: VerifyFindingInfo[]): { kind: string; tone: 'warn' | 'info'; items: VerifyFindingInfo[] }[] {
  const known = VERIFY_KINDS.map((k) => ({ ...k, items: fs.filter((f) => f.kind === k.kind) }));
  const others = [...new Set(fs.map((f) => f.kind).filter((k) => !VERIFY_KINDS.some((x) => x.kind === k)))].map((kind) => ({ kind, tone: 'info' as const, items: fs.filter((f) => f.kind === kind) }));
  return [...known, ...others].filter((g) => g.items.length > 0);
}

// ---- 振り分け（変更要求の「振り分け」タブ、0.80A） ----

/** 振り分けの件数: 予算の中の候補・決定済み・未決・予算の外の保存分（表示の目安。決定そのものは本体の YAML が正） */
export function triageCounts(cands: ScreenCandidateInfo[]): { budget: number; decided: number; open: number; outside: number } {
  const inb = cands.filter((c) => c.inBudget);
  const decided = inb.filter((c) => c.decision).length;
  return { budget: inb.length, decided, open: inb.length - decided, outside: cands.length - inb.length };
}

/** 附番済み（対象）の候補は決め直せない（本体も断る）。それ以外（未決・対象外・要調査）は選べる */
export function triagePickable(c: ScreenCandidateInfo): boolean {
  return !c.item;
}

/** 決定が求める入力がそろっているか: 1 件以上選んでいて、対象外なら理由がある */
export function canTriage(picked: number, decision: string, reason: string): boolean {
  return picked > 0 && (decision !== '対象外' || reason.trim().length > 0);
}

/** 表示する候補: 既定は予算の中だけ、「もっと見る」で保存分すべて */
export function triageShown(cands: ScreenCandidateInfo[], more: boolean): ScreenCandidateInfo[] {
  return more ? cands : cands.filter((c) => c.inBudget);
}

// ---- 振り分けの起点・取り消し（0.81A） ----

/** 起点の並びが同じか（種類と値。語は大文字小文字を区別しない = 本体の重なりの扱いと同じ）。同じなら「やり直す」、違えば「この起点で洗い出す」 */
export function sameStarts(a: StartInfo[], b: StartInfo[]): boolean {
  const key = (s: StartInfo) => s.kind + '\u0001' + (s.kind === 'キーワード' ? s.value.toLowerCase() : s.value);
  const ka = a.map(key), kb = b.map(key);
  return ka.length === kb.length && ka.every((k, i) => k === kb[i]);
}

/** 組み立て中の起点に足す（前後の空白を除き、2 文字未満と重なりは足さない）。足せなければ null */
export function addStart(draft: StartInfo[], s: StartInfo): StartInfo[] | null {
  const value = s.value.trim();
  if (s.kind === 'キーワード' && value.length < 2) return null;
  if (!value) return null;
  const next = { ...s, value, label: s.label.trim() || value };
  return draft.some((d) => sameStarts([d], [next])) ? null : [...draft, next];
}

/** 広すぎる語を、代わりの語に入れ替える（場所はそのまま）。代わりの語がもうあれば、広い語を外すだけ（0.91A） */
export function swapStart(draft: StartInfo[], from: string, to: string): StartInfo[] {
  const next: StartInfo = { kind: 'キーワード', value: to, label: to };
  const has = draft.some((d) => sameStarts([d], [next]));
  return draft.flatMap((d) => d.kind !== 'キーワード' || d.value.toLowerCase() !== from.toLowerCase() ? [d] : has ? [] : [next]);
}

/** 起点の注意（本体の StartAdvisor と同じ目安）: 合わない語・広すぎる語・範囲に関数の無い機能・起点が多すぎる */
export function startWarnings(draft: StartInfo[], hits: ImpactHitsResult | undefined): { noMatch: string[]; tooBroad: string[]; emptyFeatures: string[]; tooMany: boolean } {
  const words = hits?.words ?? [];
  const feats = hits?.features ?? [];
  return {
    noMatch: words.filter((w) => w.total === 0).map((w) => w.word),
    tooBroad: words.filter((w) => w.tooBroad).map((w) => w.word),
    emptyFeatures: feats.filter((f) => f.functions === 0).map((f) => f.id),
    tooMany: draft.length >= (hits?.warnAt ?? 13),
  };
}

/** 選んだ候補を未決に戻せるか: 1 件以上で、どれも決めてあり、附番済みが無い（本体も同じ規則で全体を断る） */
export function canUndo(cands: ScreenCandidateInfo[], picked: number[]): boolean {
  const sel = cands.filter((c) => picked.includes(c.rank));
  return sel.length > 0 && sel.length === picked.length && sel.every((c) => c.decision && !c.item);
}
