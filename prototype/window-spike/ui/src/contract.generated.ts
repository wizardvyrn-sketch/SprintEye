// 生成物(gen-ts)。C# の Contract.cs と Bridge の登録から作る。手で編集しない。
export const CONTRACT_VERSION = "1.0";
export const MAX_MESSAGE_BYTES = 16777216;
export const PROGRESS_INTERVAL_MS = 2000;

export type Kind = "query" | "command" | "job";
export type ErrorCode = "E_BAD_REQUEST" | "E_UNKNOWN_TYPE" | "E_INVALID_PAYLOAD" | "E_VERSION" | "E_INTERNAL" | "E_CANCELLED" | "E_TIMEOUT" | "E_BUSY" | "E_TOO_LARGE" | "E_LEDGER_BUSY" | "E_CONFLICT" | "E_LEDGER_READONLY" | "E_LEDGER_INVALID" | "E_NOT_FOUND" | "E_DISABLED" | "E_ROOT_UNREACHABLE";
/** 再試行して意味があるか(C# の Codes.Retryable と同じ。応答の retryable が正) */
export const RETRYABLE: ReadonlySet<string> = new Set(["E_BUSY", "E_LEDGER_BUSY"]);
export const DEFAULT_DEADLINE_MS: Record<Kind, number> = { query: 10000, command: 30000, job: 0 };
/** 実行時に要る種類の表(型だけでは実行時に分からない)。Methods と同じ登録から作る */
export const KINDS: Record<string, Kind> = { "big": "query", "boom": "query", "busy": "command", "commit": "command", "conflict": "command", "echo": "query", "fail": "query", "hang": "query", "huge": "query", "ping": "query", "read": "query", "selftest.report": "query", "slow": "job", "typed": "query", "write": "command" };

export interface BigRequest {
  kb: number;
}
export interface Empty {
}
export interface WaitRequest {
  ms?: number;
}
export interface SlowRequest {
  steps: number;
  stepMs?: number;
}
export interface TypedRequest {
  name: string;
  count?: number | null;
}
export interface TypedResult {
  greeting: string;
}
export interface HelloRequest {
  contract: string;
  ui?: string | null;
}
export interface HelloResult {
  contract: string;
  app: string;
  ledgerSchema: string;
  types: string[];
  limits: HelloLimits;
}
export interface CancelRequest {
  target: string;
}
export interface CancelResult {
  cancelled: boolean;
  reason?: string | null;
}
export interface Progress {
  phase: string;
  done: number;
  total?: number | null;
}
export interface HelloLimits {
  maxMessageBytes: number;
  progressIntervalMs: number;
  queryDeadlineMs: number;
  commandDeadlineMs: number;
}

export interface ErrorBody { code: ErrorCode; message: string; retryable: boolean; details?: unknown }
export interface Response<T = unknown> { id: string | null; ok: boolean; result?: T; error?: ErrorBody }
export interface ProgressMessage { type: "progress"; id: string; payload: Progress }
export interface EventMessage { type: "event"; name: string; payload: unknown }
export type Incoming = Response | ProgressMessage | EventMessage;

/** 登録された要求。キー = type。kind は並行・時間切れの規則(C# の Kind) */
export interface Methods {
  "big": { kind: "query"; in: BigRequest; out: unknown };
  "boom": { kind: "query"; in: Empty; out: unknown };
  "busy": { kind: "command"; in: Empty; out: unknown };
  "commit": { kind: "command"; in: WaitRequest; out: unknown };
  "conflict": { kind: "command"; in: Empty; out: unknown };
  "echo": { kind: "query"; in: Empty; out: unknown };
  "fail": { kind: "query"; in: Empty; out: unknown };
  "hang": { kind: "query"; in: WaitRequest; out: unknown };
  "huge": { kind: "query"; in: Empty; out: unknown };
  "ping": { kind: "query"; in: unknown; out: unknown };
  "read": { kind: "query"; in: WaitRequest; out: unknown };
  "selftest.report": { kind: "query"; in: unknown; out: unknown };
  "slow": { kind: "job"; in: SlowRequest; out: unknown };
  "typed": { kind: "query"; in: TypedRequest; out: TypedResult };
  "write": { kind: "command"; in: WaitRequest; out: unknown };
}
