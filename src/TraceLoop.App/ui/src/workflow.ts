// ワークフロー（「はじめる」）の純粋なロジック（DOM・通信に依存しない。Node のテストで確かめる）。
// 注意: Node の型除去(--experimental-strip-types)でそのまま動くよう、enum・コンストラクターの引数プロパティを使わない。
import type { WfCheckResult, WfDiag, WfState } from './contract.generated.ts';

export type StepId = 'project' | 'prompt' | 'check' | 'import' | 'done';
/** 見出しは日本語の原文（表示のとき t() で言語に合わせる） */
export const STEPS: { id: StepId; label: string }[] = [
  { id: 'project', label: '1. プロジェクトを作る' },
  { id: 'prompt', label: '2. 別の Claude に渡す指示' },
  { id: 'check', label: '3. ファイルを検査する' },
  { id: 'import', label: '4. 取り込む' },
  { id: 'done', label: '5. 確かめる' },
];

/** パスの最後の名前（\ と / のどちらの区切りでも） */
export function baseName(path: string): string {
  const p = path.replace(/[\\/]+$/, '');
  return p.slice(Math.max(p.lastIndexOf('\\'), p.lastIndexOf('/')) + 1);
}

/** ソースのフォルダ名から、プロジェクト名の初期案（フォルダ名そのまま。人が直せる） */
export function suggestProject(folder: string): string {
  return baseName(folder).trim();
}

/** 取り込みファイルの名前の初期案（相手に作ってもらうファイル名） */
export function suggestOutFile(state: WfState | undefined): string {
  return `${state?.roots[0]?.name ?? 'app'}-import.yml`;
}

export function hasImported(state: WfState | undefined): boolean {
  const i = state?.imported;
  return !!i && i.features + i.changes + i.items + i.questions > 0;
}

/**
 * 手順に進めるか。台帳が無ければ「プロジェクトを作る」だけ。取り込むには、エラーの無い検査の結果が要る（取り込み済みなら確かめるへ進める）。
 * 検査の結果が古くならないよう、ファイルを選び直したら呼び出し側が結果を捨てる。
 */
export function canEnter(step: StepId, state: WfState | undefined, check: WfCheckResult | null): boolean {
  if (step === 'project') return true;
  if (!state?.ledger) return false;
  if (step === 'prompt' || step === 'check') return true;
  if (step === 'import') return !!check?.importable;
  return hasImported(state);
}

export type StepMark = 'done' | 'current' | 'todo' | 'locked';
export function stepMark(step: StepId, current: StepId, state: WfState | undefined, check: WfCheckResult | null): StepMark {
  if (step === current) return 'current';
  if (step === 'import' && hasImported(state)) return 'done';   // 取り込み済み（もう一度入る必要はないが、済みと分かるように）
  if (!canEnter(step, state, check)) return 'locked';
  if (step === 'project') return state?.ledger ? 'done' : 'todo';
  if (step === 'check') return check?.importable || hasImported(state) ? 'done' : 'todo';
  if (step === 'import' || step === 'done') return hasImported(state) ? 'done' : 'todo';
  return 'todo';
}

export interface DiagCounts { error: number; warning: number; info: number }
export function diagCounts(diags: WfDiag[]): DiagCounts {
  const c = { error: 0, warning: 0, info: 0 };
  for (const d of diags) if (d.severity === 'error') c.error++; else if (d.severity === 'warning') c.warning++; else c.info++;
  return c;
}

/** 取り込むと増えるもの（種類ごとの件数）と、すでにあって飛ばすもの。種類の名前は台帳の語（機能・変更要求・アイテム・協議） */
export const REF_KINDS = ['機能', '変更要求', 'アイテム', '協議'] as const;
export function refCounts(res: Pick<WfCheckResult, 'created' | 'skipped'>): { kind: string; created: number; skipped: number }[] {
  return REF_KINDS.map((k) => ({ kind: k, created: res.created.filter((r) => r.kind === k).length, skipped: res.skipped.filter((r) => r.kind === k).length }));
}

/** 指示の保存先の名前（種類ごと） */
export function promptFileName(kind: 'generate' | 'check'): string {
  return kind === 'generate' ? 'prompt-generate.txt' : 'prompt-check.txt';
}

/** 1 行 1 観点の入力を、空行を除いた一覧にする */
export function parseViewpoints(text: string): string[] {
  return text.split(/\r?\n/).map((s) => s.trim()).filter((s) => s.length > 0);
}
