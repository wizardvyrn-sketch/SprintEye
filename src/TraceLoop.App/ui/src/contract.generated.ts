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
export const KINDS: Record<string, Kind> = { "app.info": "query", "cr.cancel": "command", "cr.close": "command", "cr.list": "query", "cr.reopen": "command", "features.accept": "command", "features.candidates": "query", "features.list": "query", "features.rename": "command", "host.copy": "query", "host.pick_files": "query", "host.pick_folder": "query", "host.save_text": "query", "impact.hits": "query", "impact.run": "command", "impact.suggest": "query", "item.apply": "command", "map.model": "query", "qa.add": "command", "qa.alt_add": "command", "qa.answer": "command", "qa.decide": "command", "qa.defer": "command", "qa.link": "command", "qa.list": "query", "qa.proceed": "command", "qa.reflect": "command", "qa.relate": "command", "qa.release": "command", "qa.reopen": "command", "qa.wait": "command", "qa.withdraw": "command", "ripple.get": "query", "screen.decide": "command", "screen.list": "query", "screen.undo": "command", "sweep.run": "query", "verify.apply": "command", "verify.check": "query", "wf.check": "query", "wf.import": "command", "wf.init": "command", "wf.open": "command", "wf.prompt": "query", "wf.state": "query" };

export interface Empty {
}
export interface AppInfoResult {
  ledger: string;
  system: string;
  schema: number;
  version: string;
  roots: RootInfo[];
  counts: CountsInfo;
}
export interface CrCancelRequest {
  id: string;
  reason: string;
}
export interface DoneResult {
  done: boolean;
}
export interface CrCloseRequest {
  id: string;
  mode: string;
  carryTo?: string | null;
  reason?: string | null;
}
export interface CrCloseResult {
  status: string;
  forced: boolean;
  note?: string | null;
}
export interface CrListResult {
  items: CrInfo[];
}
export interface CrReopenRequest {
  id: string;
  reason: string;
}
export interface AcceptRequest {
  keys: string[];
  name: string;
  summary?: string | null;
  root?: string | null;
}
export interface AcceptResult {
  id: string;
  name: string;
  entries: number;
}
export interface CandidatesRequest {
  root?: string | null;
  min?: number | null;
}
export interface CandidatesResult {
  root: string;
  total: number;
  accepted: number;
  level: string;
  items: CandidateInfo[];
}
export interface FeatureListResult {
  items: FeatureInfo[];
}
export interface RenameRequest {
  id: string;
  name: string;
}
export interface HostCopyRequest {
  text: string;
}
export interface HostPickFilesRequest {
  purpose: string;
  multi: boolean;
}
export interface HostPathsResult {
  paths: string[];
}
export interface HostPickFolderRequest {
  purpose: string;
}
export interface HostPathResult {
  path?: string | null;
}
export interface HostSaveRequest {
  suggestedName: string;
  text: string;
}
export interface ImpactHitsRequest {
  words: string[];
  features: string[];
}
export interface ImpactHitsResult {
  words: WordHitInfo[];
  features: FeatureHitInfo[];
  tooBroadAt: number;
  warnAt: number;
  recommendedMax: number;
}
export interface ImpactRunRequest {
  cr: string;
  starts?: StartInfo[] | null;
}
export interface ImpactRunResult {
  run: number;
  total: number;
  budget: number;
  stored: number;
  level: string;
  cochange: string;
}
export interface ImpactSuggestRequest {
  text: string;
}
export interface ImpactSuggestResult {
  words: WordHitInfo[];
  candidates: number;
  noMatch: number;
  tooBroad: number;
}
export interface ItemApplyRequest {
  action: string;
  ids: string[];
  to?: string | null;
  method?: string | null;
  reason?: string | null;
  note?: string | null;
}
export interface ItemApplyResult {
  count: number;
  ids: string[];
}
export interface MapRequest {
  root?: string | null;
}
export interface MapResult {
  system: string;
  hasAnalysis: boolean;
  root?: string | null;
  level?: string | null;
  features: MapFeature[];
  data: MapData[];
  edges: MapEdge[];
  items: MapItem[];
  talks: MapTalk[];
  crs: MapCr[];
  dataTotal: number;
}
export interface QaAddRequest {
  title: string;
  question?: string | null;
  parent?: string | null;
  refs?: string[] | null;
}
export interface QaAddResult {
  id: string;
}
export interface QaAltAddRequest {
  id: string;
  summary: string;
  pros?: string | null;
  cons?: string | null;
}
export interface QaAltAddResult {
  id: string;
  alt: string;
  letter: string;
}
export interface QaAnswerRequest {
  id: string;
  answer: string;
  by?: string | null;
  at?: string | null;
}
export interface QaStatusResult {
  id: string;
  status: string;
}
export interface DecideRequest {
  id: string;
  alt: string;
  by?: string | null;
  at?: string | null;
  note?: string | null;
}
export interface DecideResult {
  id: string;
  alternative: string;
  repointed: string[];
}
export interface QaDeferRequest {
  id: string;
  reason: string;
  until?: string | null;
}
export interface QaLinkRequest {
  cr: string;
  q: string;
}
export interface QaListResult {
  items: QaItem[];
  counts: Record<string, number>;
}
export interface QaProceedRequest {
  id: string;
  reason?: string | null;
}
export interface QaReflectRequest {
  id: string;
  cr?: string | null;
  summary?: string | null;
}
export interface QaReflectResult {
  item: string;
  cr: string;
}
export interface QaRelateRequest {
  id: string;
  to: string;
  kind: string;
  note?: string | null;
}
export interface QaReleaseRequest {
  q?: string | null;
  item?: string | null;
}
export interface QaReleaseResult {
  released: string[];
}
export interface QaReopenRequest {
  id: string;
  reason: string;
}
export interface QaWaitRequest {
  item: string;
  q: string;
}
export interface QaWithdrawRequest {
  id: string;
  reason: string;
}
export interface RippleRequest {
  id: string;
}
export interface RippleResult {
  id: string;
  direction: string;
  pairs: RipplePairInfo[];
  items: RippleItemInfo[];
  analysed: boolean;
}
export interface ScreenDecideRequest {
  cr: string;
  run: number;
  ranks: number[];
  decision: string;
  reason?: string | null;
  summary?: string | null;
  kind?: string | null;
}
export interface ScreenDecideResult {
  outcomes: ScreenOutcomeInfo[];
}
export interface ScreenListRequest {
  cr: string;
}
export interface ScreenListResult {
  cr: string;
  status: string;
  closed: boolean;
  canRun: boolean;
  hint?: string | null;
  run?: number | null;
  runs: number;
  problem?: string | null;
  level?: string | null;
  budget: number;
  decided: number;
  candidates: ScreenCandidateInfo[];
  starts: StartInfo[];
}
export interface ScreenUndoRequest {
  cr: string;
  run: number;
  ranks: number[];
}
export interface ScreenUndoResult {
  count: number;
}
export interface SweepResult {
  findings: SweepFindingInfo[];
  analysed: boolean;
  warnings: number;
  infos: number;
}
export interface VerifyCrRequest {
  cr: string;
}
export interface VerifyApplyResult {
  added: VerifyAddedInfo[];
}
export interface VerifyCrResult {
  cr: string;
  problem?: string | null;
  root?: string | null;
  stats?: VerifyStatsInfo | null;
  runsConfigured: boolean;
  at?: string | null;
  units: string[];
  affectedUnits: number;
  affectedPoints: number;
  directPoints: number;
  plan: string[];
  manualOnly: string[];
  runsButNotObserve: string[];
  excess: number;
  fallback: string[];
  findings: VerifyFindingInfo[];
  proposals: VerifyProposalInfo[];
  command?: string | null;
}
export interface WfCheckRequest {
  file: string;
}
export interface WfCheckResult {
  fileName: string;
  diags: WfDiag[];
  errors: number;
  warnings: number;
  contents?: WfCounts | null;
  created: WfRef[];
  skipped: WfRef[];
  importable: boolean;
}
export interface WfImportRequest {
  file: string;
}
export interface WfImportResult {
  created: WfRef[];
  skipped: WfRef[];
}
export interface WfInitRequest {
  system: string;
  rootPath: string;
  rootName?: string | null;
  user?: string | null;
}
export interface WfLedgerResult {
  ledger: string;
  system: string;
}
export interface WfOpenRequest {
  dir: string;
}
export interface WfPromptRequest {
  kind: string;
  manualFiles: string[];
  outFile?: string | null;
  viewpoints: string[];
  source?: string | null;
}
export interface WfPromptResult {
  text: string;
  fileName: string;
  outFile: string;
}
export interface WfState {
  ledger?: string | null;
  system?: string | null;
  roots: WfRootInfo[];
  ledgers: WfLedgerRef[];
  imported: WfCounts;
  features: number;
  changes: number;
  version: string;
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
export interface RootInfo {
  name: string;
  analysis?: AnalysisInfo | null;
}
export interface CountsInfo {
  features: number;
  tests: number;
  changes: number;
  discussions: number;
  openDiscussions: number;
}
export interface CrInfo {
  id: string;
  title: string;
  status: string;
  items: CrItemInfo[];
  blockers: string[];
  closedAt?: string | null;
  closedForced: boolean;
  closedNote?: string | null;
}
export interface CandidateInfo {
  key: string;
  name: string;
  type: string;
  split: boolean;
  functions: number;
  files: string[];
  entries: EntryInfo[];
  members: string[];
  acceptedBy?: string | null;
  coveredBy?: string | null;
}
export interface FeatureInfo {
  id: string;
  name: string;
  status: string;
  summary?: string | null;
  entries: number;
  include: number;
  exclude: number;
  fromAnalysis: boolean;
}
export interface WordHitInfo {
  word: string;
  total: number;
  name: number;
  body: number;
  samples: string[];
  tooBroad: boolean;
  narrower: NarrowerWord[];
}
export interface FeatureHitInfo {
  id: string;
  name: string;
  functions: number;
}
export interface StartInfo {
  kind: string;
  value: string;
  label: string;
}
export interface MapFeature {
  id: string;
  name: string;
  status: string;
  functions: number;
  entries: number;
  items: number;
  openItems: number;
  talks: number;
  openTalks: number;
  health: string;
  ring: MapRing[];
  primaryData?: string | null;
  layer: number;
  scopeNotes?: MapScopeNote[];
  scopeMore?: number;
  scopeNotAnalysed?: boolean;
}
export interface MapData {
  id: string;
  name: string;
  kind: string;
  readers: number;
  writers: number;
}
export interface MapEdge {
  feature: string;
  data: string;
  access: string;
  weight: number;
  certainty: string;
}
export interface MapItem {
  id: string;
  cr: string;
  summary: string;
  status: string;
  kind: string;
  feature?: string | null;
}
export interface MapTalk {
  id: string;
  title: string;
  status: string;
  features: string[];
  blocks: string[];
  elapsed?: number | null;
}
export interface MapCr {
  id: string;
  title: string;
  status: string;
  done: number;
  total: number;
  cleaned?: number;
}
export interface QaItem {
  id: string;
  title: string;
  status: string;
  question?: string | null;
  answer?: string | null;
  askedBy?: string | null;
  askedAt?: string | null;
  answeredBy?: string | null;
  answeredAt?: string | null;
  elapsedDays?: number | null;
  parent?: string | null;
  alternatives: AltInfo[];
  decision?: DecisionInfo | null;
  refs: string[];
  changes: string[];
  blockingItems: string[];
  needsReview?: string | null;
  sourceFile?: string | null;
  sourceSheet?: string | null;
  related: RelatedInfo[];
  reflectedBy: string[];
  deferredUntil?: string | null;
  deferredReason?: string | null;
  withdrawnReason?: string | null;
  statusNote?: string | null;
}
export interface RipplePairInfo {
  subject: string;
  source: string;
  via: string;
  feature: string;
  viaFeature?: string | null;
  sourceStatus: string;
  sourceOn: string;
}
export interface RippleItemInfo {
  item: string;
  cr: string;
  via: string;
  feature: string;
  viaFeature?: string | null;
  status: string;
}
export interface ScreenOutcomeInfo {
  rank: number;
  decision: string;
  item?: string | null;
  replaced: boolean;
}
export interface ScreenCandidateInfo {
  rank: number;
  name: string;
  file: string;
  score: number;
  dist: number;
  inBudget: boolean;
  why: string;
  decision?: string | null;
  item?: string | null;
  reason?: string | null;
  prev?: string | null;
  prevItem?: string | null;
  prevRun?: number | null;
}
export interface SweepFindingInfo {
  code: string;
  label: string;
  severity: string;
  subject: string;
  related?: string | null;
  message: string;
  suggest?: string | null;
}
export interface VerifyAddedInfo {
  id: string;
  kind: string;
  summary: string;
}
export interface VerifyStatsInfo {
  units: number;
  elements: number;
  elementsLinked: number;
  points: number;
  pointsLinked: number;
  scenarios: number;
  runs: number;
}
export interface VerifyFindingInfo {
  kind: string;
  point?: string | null;
  scenario?: string | null;
  detail: string;
}
export interface VerifyProposalInfo {
  kind: string;
  summary: string;
  reason: string;
}
export interface WfDiag {
  severity: string;
  code: string;
  path: string;
  line: number;
  message: string;
}
export interface WfCounts {
  features: number;
  changes: number;
  items: number;
  questions: number;
}
export interface WfRef {
  kind: string;
  key: string;
  id: string;
  label: string;
}
export interface WfRootInfo {
  name: string;
  path?: string | null;
  reachable: boolean;
}
export interface WfLedgerRef {
  dir: string;
  system: string;
}
export interface HelloLimits {
  maxMessageBytes: number;
  progressIntervalMs: number;
  queryDeadlineMs: number;
  commandDeadlineMs: number;
}
export interface AnalysisInfo {
  level: string;
  symbols: number;
  at: string;
}
export interface CrItemInfo {
  id: string;
  summary: string;
  status: string;
  kind: string;
  method?: string | null;
}
export interface EntryInfo {
  name: string;
  kind: string;
}
export interface NarrowerWord {
  word: string;
  total: number;
}
export interface MapRing {
  key: string;
  label: string;
  state: string;
}
export interface MapScopeNote {
  label: string;
  reason: string;
}
export interface AltInfo {
  id: string;
  letter: string;
  summary: string;
  pros?: string | null;
  cons?: string | null;
  outcome: string;
  rejectedReason?: string | null;
}
export interface DecisionInfo {
  alternative: string;
  by: string;
  at: string;
}
export interface RelatedInfo {
  to: string;
  kind: string;
  by: string;
  at: string;
  note?: string | null;
}

export interface ErrorBody { code: ErrorCode; message: string; retryable: boolean; details?: unknown }
export interface Response<T = unknown> { id: string | null; ok: boolean; result?: T; error?: ErrorBody }
export interface ProgressMessage { type: "progress"; id: string; payload: Progress }
export interface EventMessage { type: "event"; name: string; payload: unknown }
export type Incoming = Response | ProgressMessage | EventMessage;

/** 登録された要求。キー = type。kind は並行・時間切れの規則(C# の Kind) */
export interface Methods {
  "app.info": { kind: "query"; in: Empty; out: AppInfoResult };
  "cr.cancel": { kind: "command"; in: CrCancelRequest; out: DoneResult };
  "cr.close": { kind: "command"; in: CrCloseRequest; out: CrCloseResult };
  "cr.list": { kind: "query"; in: Empty; out: CrListResult };
  "cr.reopen": { kind: "command"; in: CrReopenRequest; out: DoneResult };
  "features.accept": { kind: "command"; in: AcceptRequest; out: AcceptResult };
  "features.candidates": { kind: "query"; in: CandidatesRequest; out: CandidatesResult };
  "features.list": { kind: "query"; in: Empty; out: FeatureListResult };
  "features.rename": { kind: "command"; in: RenameRequest; out: AcceptResult };
  "host.copy": { kind: "query"; in: HostCopyRequest; out: DoneResult };
  "host.pick_files": { kind: "query"; in: HostPickFilesRequest; out: HostPathsResult };
  "host.pick_folder": { kind: "query"; in: HostPickFolderRequest; out: HostPathResult };
  "host.save_text": { kind: "query"; in: HostSaveRequest; out: HostPathResult };
  "impact.hits": { kind: "query"; in: ImpactHitsRequest; out: ImpactHitsResult };
  "impact.run": { kind: "command"; in: ImpactRunRequest; out: ImpactRunResult };
  "impact.suggest": { kind: "query"; in: ImpactSuggestRequest; out: ImpactSuggestResult };
  "item.apply": { kind: "command"; in: ItemApplyRequest; out: ItemApplyResult };
  "map.model": { kind: "query"; in: MapRequest; out: MapResult };
  "qa.add": { kind: "command"; in: QaAddRequest; out: QaAddResult };
  "qa.alt_add": { kind: "command"; in: QaAltAddRequest; out: QaAltAddResult };
  "qa.answer": { kind: "command"; in: QaAnswerRequest; out: QaStatusResult };
  "qa.decide": { kind: "command"; in: DecideRequest; out: DecideResult };
  "qa.defer": { kind: "command"; in: QaDeferRequest; out: QaStatusResult };
  "qa.link": { kind: "command"; in: QaLinkRequest; out: DoneResult };
  "qa.list": { kind: "query"; in: Empty; out: QaListResult };
  "qa.proceed": { kind: "command"; in: QaProceedRequest; out: QaStatusResult };
  "qa.reflect": { kind: "command"; in: QaReflectRequest; out: QaReflectResult };
  "qa.relate": { kind: "command"; in: QaRelateRequest; out: QaStatusResult };
  "qa.release": { kind: "command"; in: QaReleaseRequest; out: QaReleaseResult };
  "qa.reopen": { kind: "command"; in: QaReopenRequest; out: QaStatusResult };
  "qa.wait": { kind: "command"; in: QaWaitRequest; out: DoneResult };
  "qa.withdraw": { kind: "command"; in: QaWithdrawRequest; out: QaStatusResult };
  "ripple.get": { kind: "query"; in: RippleRequest; out: RippleResult };
  "screen.decide": { kind: "command"; in: ScreenDecideRequest; out: ScreenDecideResult };
  "screen.list": { kind: "query"; in: ScreenListRequest; out: ScreenListResult };
  "screen.undo": { kind: "command"; in: ScreenUndoRequest; out: ScreenUndoResult };
  "sweep.run": { kind: "query"; in: Empty; out: SweepResult };
  "verify.apply": { kind: "command"; in: VerifyCrRequest; out: VerifyApplyResult };
  "verify.check": { kind: "query"; in: VerifyCrRequest; out: VerifyCrResult };
  "wf.check": { kind: "query"; in: WfCheckRequest; out: WfCheckResult };
  "wf.import": { kind: "command"; in: WfImportRequest; out: WfImportResult };
  "wf.init": { kind: "command"; in: WfInitRequest; out: WfLedgerResult };
  "wf.open": { kind: "command"; in: WfOpenRequest; out: WfLedgerResult };
  "wf.prompt": { kind: "query"; in: WfPromptRequest; out: WfPromptResult };
  "wf.state": { kind: "query"; in: Empty; out: WfState };
}
