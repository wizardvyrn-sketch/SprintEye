// 画面側の契約 v1 のクライアント(R-09、spec 05 §5.7)。型は C# から生成した contract.generated.ts だけを見る。
// 責務: 要求 id・時間切れ・中断・進捗・再試行・版の確認・切断時の後始末。Promise が永久に待たないことを保証する。
// 注意: Node の型除去(--experimental-strip-types)でもそのまま動くよう、enum・コンストラクターの引数プロパティを使わない。
import type { ErrorBody, ErrorCode, HelloResult, Incoming, Methods, Progress, CancelResult } from './contract.generated.ts';
import { CONTRACT_VERSION, DEFAULT_DEADLINE_MS, KINDS, PROGRESS_INTERVAL_MS } from './contract.generated.ts';

export interface Transport {
  send(message: unknown): void;
  onMessage(handler: (message: Incoming) => void): void;
}

/** 契約のエラー。source: server = C# が返した、ui = 画面側で決めた(時間切れ・切断・版の不一致) */
export class BridgeError extends Error {
  code: ErrorCode;
  retryable: boolean;
  details: unknown;
  source: 'server' | 'ui';
  constructor(code: ErrorCode, message: string, opts: { retryable?: boolean; details?: unknown; source?: 'server' | 'ui' } = {}) {
    super(message);
    this.name = 'BridgeError';
    this.code = code;
    this.retryable = opts.retryable ?? false;
    this.details = opts.details;
    this.source = opts.source ?? 'server';
  }
}

export interface CallOptions {
  /** 省略時は種類の既定(クエリ 10 秒・コマンド 30 秒・ジョブはなし)。C# にも渡り、C# 側でも打ち切る */
  deadlineMs?: number;
  /** abort すると C# に cancel を送る。結果は C# の答え(コミット点を過ぎていれば成功のまま)に従う */
  signal?: AbortSignal;
  onProgress?: (p: Progress) => void;
  /** E_LEDGER_BUSY の自動再試行(まだ何も書いていないので安全)。既定 3 回・200ms から倍々。false で無効 */
  retry?: false | { max?: number; backoffMs?: number };
}

export interface ClientOptions {
  ui?: string;
  newId?: () => string;
  /** C# の deadline を過ぎてから画面側が諦めるまでの猶予 */
  graceMs?: number;
  /** ジョブの無音の上限(進捗・ハートビートが来ない)。既定は進捗の間隔の 5 倍 */
  stallMs?: number;
  /** abort 後、C# の答えを待つ上限 */
  cancelWaitMs?: number;
}

interface Pending {
  type: string;
  t0: number;
  resolve: (v: unknown) => void;
  reject: (e: unknown) => void;
  onProgress?: (p: Progress) => void;
  timers: ReturnType<typeof setTimeout>[];
  touch: () => void;
  cleanup: () => void;
}

export class BridgeClient {
  private pending = new Map<string, Pending>();
  private seq = 0;
  private eventHandlers: Array<(name: string, payload: unknown) => void> = [];
  private disposed = false;
  private recent: Array<{ type: string; outcome: string; code?: string; ms: number }> = [];
  private opts: Required<Omit<ClientOptions, 'ui'>> & { ui?: string };
  private transport: Transport;
  hello_: HelloResult | null = null;   // hello の結果(debugState が読む)

  constructor(transport: Transport, opts: ClientOptions = {}) {
    this.transport = transport;
    this.opts = {
      ui: opts.ui,
      newId: opts.newId ?? (() => String(++this.seq)),
      graceMs: opts.graceMs ?? 2000,
      stallMs: opts.stallMs ?? PROGRESS_INTERVAL_MS * 5,
      cancelWaitMs: opts.cancelWaitMs ?? 2000,
    };
    transport.onMessage((m) => this.receive(m));
  }

  /** 最初に 1 回(画面の読み込みごと)。C# は前のページの要求を中断する。major が違えば E_VERSION */
  async hello(): Promise<HelloResult> {
    const r = (await this.raw('hello', { contract: CONTRACT_VERSION, ui: this.opts.ui }, { deadlineMs: 5000 })) as HelloResult;
    if (r.contract.split('.')[0] !== CONTRACT_VERSION.split('.')[0])
      throw new BridgeError('E_VERSION', 'contract major version differs', { source: 'ui', details: { server: r.contract, client: CONTRACT_VERSION } });
    this.hello_ = r;
    return r;
  }

  onEvent(h: (name: string, payload: unknown) => void): void { this.eventHandlers.push(h); }

  call<K extends keyof Methods & string>(type: K, payload: Methods[K]['in'], opts: CallOptions = {}): Promise<Methods[K]['out']> {
    const retry = opts.retry === false ? null : { max: opts.retry?.max ?? 3, backoffMs: opts.retry?.backoffMs ?? 200 };
    const attempt = async (n: number): Promise<Methods[K]['out']> => {
      try {
        return (await this.raw(type, payload, opts)) as Methods[K]['out'];
      } catch (e) {
        // 再試行は台帳のロックの競合だけ(コマンドは何も書かずに戻っている。E_BUSY・E_TIMEOUT は利用者の判断)
        if (retry && n < retry.max && e instanceof BridgeError && e.code === 'E_LEDGER_BUSY' && !opts.signal?.aborted) {
          await new Promise((r) => setTimeout(r, retry.backoffMs * 2 ** n));
          return attempt(n + 1);
        }
        throw e;
      }
    };
    return attempt(0);
  }

  /** 窓が閉じる・切れる: 待っている要求をすべて失敗にする(永久に待たない) */
  dispose(reason = 'disposed'): void {
    this.disposed = true;
    for (const [id, p] of [...this.pending]) { p.cleanup(); p.reject(new BridgeError('E_CANCELLED', reason, { source: 'ui' })); this.pending.delete(id); }
  }

  get inflight(): number { return this.pending.size; }

  /** 開発用の調査(CDP プローブの `bridge`。spec 08 §8.4)。種類・結果・コード・所要だけで、payload・結果の中身は持たない */
  debugState() {
    const now = Date.now();
    return {
      contract: this.hello_?.contract ?? null,
      app: this.hello_?.app ?? null,
      inflight: [...this.pending].map(([id, p]) => ({ id, type: p.type, ageMs: now - p.t0 })),
      recent: [...this.recent],
    };
  }

  // ---- 内部 ----
  private raw(type: string, payload: unknown, opts: CallOptions): Promise<unknown> {
    if (this.disposed) return Promise.reject(new BridgeError('E_CANCELLED', 'client disposed', { source: 'ui' }));
    const id = this.opts.newId();
    const kind = type === 'hello' || type === 'cancel' ? 'query' : (KINDS[type] ?? 'query');
    const deadlineMs = opts.deadlineMs ?? DEFAULT_DEADLINE_MS[kind];
    const t0 = Date.now();
    const done = (outcome: string, code?: string) => {
      this.recent.push({ type, outcome, code, ms: Date.now() - t0 });
      if (this.recent.length > 30) this.recent.shift();
    };
    return new Promise((resolve0, reject0) => {
      const resolve = (v: unknown) => { done('ok'); resolve0(v); };
      const reject = (e: unknown) => { done('error', e instanceof BridgeError ? e.code : 'E_UNKNOWN'); reject0(e); };
      const timers: ReturnType<typeof setTimeout>[] = [];
      let stallTimer: ReturnType<typeof setTimeout> | undefined;
      let onAbort: (() => void) | undefined;
      const cleanup = () => {
        timers.forEach(clearTimeout); if (stallTimer) clearTimeout(stallTimer);
        if (onAbort) opts.signal?.removeEventListener('abort', onAbort);
      };
      const giveUp = (e: BridgeError) => { if (this.pending.delete(id)) { cleanup(); this.sendCancel(id); reject(e); } };
      // 時間切れ: C# の deadline(C# 側でも打ち切る)に猶予を足して、画面側も諦める
      if (deadlineMs > 0) timers.push(setTimeout(() => giveUp(new BridgeError('E_TIMEOUT', 'no response before the deadline', { source: 'ui', details: { source: 'ui' } })), deadlineMs + this.opts.graceMs));
      // ジョブ(deadline なし)は無音で見張る。進捗・応答のどれかが来るたびに延長
      const touch = () => {
        if (deadlineMs > 0) return;
        if (stallTimer) clearTimeout(stallTimer);
        stallTimer = setTimeout(() => giveUp(new BridgeError('E_TIMEOUT', 'no progress', { source: 'ui', details: { source: 'ui', stalled: true } })), this.opts.stallMs);
      };
      touch();
      if (opts.signal) {
        onAbort = () => {
          this.sendCancel(id);
          // C# の答え(E_CANCELLED か、コミット点を過ぎていれば成功)に従う。来なければ画面側で打ち切る
          timers.push(setTimeout(() => giveUp(new BridgeError('E_CANCELLED', 'cancelled', { source: 'ui' })), this.opts.cancelWaitMs));
        };
        if (opts.signal.aborted) { reject(new BridgeError('E_CANCELLED', 'cancelled before sending', { source: 'ui' })); cleanup(); return; }
        opts.signal.addEventListener('abort', onAbort, { once: true });
      }
      this.pending.set(id, { type, t0: Date.now(), resolve, reject, onProgress: opts.onProgress, timers, touch, cleanup });
      const msg: Record<string, unknown> = { id, type, payload };
      if (opts.deadlineMs !== undefined) msg.deadlineMs = opts.deadlineMs;
      else if (deadlineMs > 0) msg.deadlineMs = deadlineMs;
      this.transport.send(msg);
    });
  }

  private sendCancel(target: string): void {
    // cancel 自体の応答は捨てる(結果は元の要求の応答で分かる)
    const id = this.opts.newId();
    this.transport.send({ id, type: 'cancel', payload: { target } });
  }

  private receive(m: Incoming): void {
    if ('ok' in m) {
      const p = m.id ? this.pending.get(m.id) : undefined;
      if (!p) return; // 時間切れ・中断のあとに届いた応答、cancel の応答は捨てる
      this.pending.delete(m.id!);
      p.cleanup();
      if (m.ok) p.resolve(m.result);
      else {
        const e = m.error as ErrorBody;
        p.reject(new BridgeError(e.code, e.message, { retryable: e.retryable, details: e.details, source: 'server' }));
      }
    } else if (m.type === 'progress') {
      const p = this.pending.get(m.id);
      if (p) { p.touch(); p.onProgress?.(m.payload); }
    } else if (m.type === 'event') {
      for (const h of this.eventHandlers) h(m.name, m.payload);
    }
  }
}

export type { CancelResult };
