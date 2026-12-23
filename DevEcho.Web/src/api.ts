// Typed client for the DevEcho admin API at {AdminPath}/api. The DevEcho server serves this UI
// under {AdminPath}/ too; under the Vite dev server, /api is proxied there instead.
/**
 * Where the UI is mounted, without a trailing slash: '/admin' when the DevEcho server serves it,
 * '' under the Vite dev server. Read from the <base href> the server writes into index.html.
 */
export const basePath = new URL(document.baseURI).pathname.replace(/\/+$/, '')

const BASE = (import.meta.env.VITE_API_BASE as string | undefined) ?? `${basePath}/api`

export type JsonObject = Record<string, unknown>

export interface ProcessorStep {
  type: string
  /** Optional label for the pill and traces, e.g. "Fake customer". Empty shows the processor type's name. */
  name?: string | null
  enabled: boolean
  settings: JsonObject | null
}

export type ConditionSource = 'header' | 'query' | 'route' | 'form' | 'json' | 'xml' | 'soapOperation' | 'body' | 'template'
export type ConditionOperator = 'equals' | 'notEquals' | 'contains' | 'startsWith' | 'regex' | 'exists' | 'notExists'

/** One test on the request. All conditions in a branch must pass; a branch with none is "everything else". */
export interface Condition {
  source: ConditionSource
  key: string | null
  operator: ConditionOperator
  value: string | null
  ignoreCase: boolean
}

/** A scenario inside a flow. Its processors always start with Response Setup. */
export interface Branch {
  name: string
  enabled: boolean
  /** The permanent last branch: no conditions, can't be deleted or moved. */
  isCatchAll: boolean
  conditions: Condition[]
  processors: ProcessorStep[]
  /** Recorded by a Proxy step: off until someone keeps it. */
  isDraft?: boolean
}

export interface Flow {
  id: string
  name: string
  description: string | null
  method: string
  pathTemplate: string
  priority: number
  enabled: boolean
  createdAt: string
  updatedAt: string
  branches: Branch[]
  /** A request that works against this flow. Values can be templates, such as {{ fake.email }}. */
  exampleRequest?: TestRequest | null
  /** The name of its group; empty or null for none. Leave it out of a save to keep the current one. */
  group?: string | null
  /** Whether that group is on. A flow answers only while both are. */
  groupEnabled?: boolean | null
}

export interface FlowGroup {
  id: string
  name: string
  enabled: boolean
  flows: number
}

/** What a flow looked like before a change. */
export interface FlowVersion {
  id: string
  /** When a newer version took its place. */
  replacedAt: string
  replacedBy: 'edit' | 'import' | 'seed' | 'restore'
  /** What that change touched, e.g. "Catch-all: Scriban body". */
  summary: string
}

export interface FlowVersions {
  /** Newest first. */
  items: FlowVersion[]
  /** How many we keep; 0 when versions are switched off. */
  limit: number
}

/** One thing that differs between two versions of a flow. */
export interface FlowChange {
  kind: 'added' | 'removed' | 'changed'
  /** null for the flow itself. */
  branch: string | null
  /** null when it's about the branch or the flow. */
  stepNumber: number | null
  step: string | null
  fields: FlowFieldChange[]
}

export interface FlowFieldChange {
  label: string
  /** null when it wasn't there (a step uses its default then), empty when it was blank. */
  before: string | null
  after: string | null
  format: 'text' | 'template' | 'code' | 'json'
  /** A password in it changed. Passwords never leave the server, so before and after can look the same. */
  hiddenChanged: boolean
}

/** The server's rule for group names: only the case of A to Z is ignored. */
export const sameGroupName = (a: string, b: string) => foldCase(a) === foldCase(b)
const foldCase = (name: string) => name.trim().replace(/[A-Z]/g, (c) => c.toLowerCase())

export type FlowInput = Omit<Flow, 'id' | 'createdAt' | 'updatedAt' | 'groupEnabled'>

export type FieldKind =
  | 'text' | 'template' | 'code' | 'longText' | 'number' | 'expression' | 'headers' | 'select' | 'groupedSelect' | 'switch' | 'password' | 'file' | 'flow' | 'rows'

export interface ProcessorField {
  key: string
  label: string
  kind: FieldKind
  default: unknown
  help: string | null
  options: string[] | null
  optionLabels: string[] | null
  /** "key=a|b": show only when another setting has one of these values. */
  visibleWhen: string | null
  /** For 'rows': the fields of each row. */
  columns: ProcessorField[] | null
  /** For 'number': the allowed range (whole numbers only). */
  min?: number | null
  max?: number | null
  /** Must not be left empty. */
  required?: boolean
  /** A text field that runs as a Scriban template: one line (a URL, a key) or a block (a body). */
  scriban?: 'line' | 'block' | null
  /** For 'headers' sent to other systems: a row with secret: true is stored encrypted and never shown again. */
  canBeSecret?: boolean
}

export type ProcessorCategory = 'setup' | 'body' | 'calls' | 'checks' | 'data' | 'timing' | 'protocols' | 'response' | 'other'

/** Steps in the Other group that the editor treats specially. */
export const SECTION = 'section'
export const CALL_FLOW = 'call-flow'
export const TODO = 'todo'
export const BREAKPOINT = 'breakpoint'
export const LINK = 'link'

export interface ProcessorType {
  type: string
  name: string
  description: string
  category: ProcessorCategory
  isBodyWriter: boolean
  /** Stands at the end of the branch, so new steps go in front of it. */
  runsLast: boolean
  fields: ProcessorField[]
  /** What the step uses for settings a saved flow leaves out. */
  defaults?: JsonObject | null
}

/** A file in the fixtures folder. */
export interface FixtureFile {
  path: string
  size: number
  modifiedAt: string
}

export interface HistorySummary {
  id: string
  timestamp: string
  flowId: string | null
  flowName: string | null
  branchName: string | null
  method: string
  path: string
  queryString: string | null
  statusCode: number
  durationMs: number
  hasError: boolean
  /** 'request' for incoming calls, 'callback' for calls DevEcho made later. */
  kind: 'request' | 'callback'
  parentRequestId: string | null
  /** Labels from Tag request steps. */
  tags: string[]
}

export interface HistoryPage {
  items: HistorySummary[]
  nextBeforeId: string | null
  /** How many requests match, over all pages. Only set when a page number was asked for. */
  total: number | null
  /** The page these are from: the last one when the number asked for is past the end. */
  page: number | null
}

export interface StepLog {
  type: string
  name: string
  success: boolean
  durationMs: number
  error: string | null
  /** What the step did, e.g. "Saved vars.carrier". */
  note?: string | null
  /** Response as it stood after this step (what the next step saw as `previous`). */
  statusCode: number | null
  headers: Record<string, string> | null
  contentType: string | null
  body: string | null
  /** What a Snapshot step saved: vars, response and (optionally) store. */
  snapshot?: JsonObject | null
  /** What Check response found that doesn't match the spec. */
  problems?: string[] | null
  /** It didn't run: an earlier step had answered, but a later step that always runs did. */
  skipped?: boolean
  /** 0 for the flow that answered, 1 for the steps of a flow it called, and so on. Left out in history from before Call flow. */
  depth?: number
  /** For a Call flow step: the flow it ran. Its steps come right after. */
  calledFlowId?: string | null
  calledFlow?: string | null
}

/** A body kept in history. `data` is base64 and holds at most MaxCapturedBodyLength bytes; `size` is the full size. */
export interface StoredBody {
  data: string | null
  size: number
  contentType: string | null
  truncated: boolean
}

export interface HistoryDetail {
  id: string
  timestamp: string
  flowId: string | null
  flowName: string | null
  branchName: string | null
  method: string
  path: string
  queryString: string | null
  remoteIp: string | null
  requestHeaders: Record<string, string> | null
  requestBody: StoredBody
  statusCode: number
  responseHeaders: Record<string, string> | null
  responseBody: StoredBody
  durationMs: number
  error: string | null
  steps: StepLog[] | null
  newerId: string | null
  olderId: string | null
  kind: 'request' | 'callback'
  requestId: string | null
  /** For a callback: the history entry of the request that scheduled it. */
  parentId: string | null
  callbacks: HistorySummary[]
  tags: string[]
}

export interface HistoryFlowChoices {
  /** Match any id where the path had one. */
  anyId: boolean
  /** Answer the way the flow behind the request did, when that can be copied. */
  copyAnswer: boolean
}

/** A flow made from a recorded request, not saved yet. */
export interface HistoryFlow {
  flow: FlowInput
  hasIds: boolean
  canCopyAnswer: boolean
  /** Names of the values left out of the path and the example request. */
  hiddenInRequest: string[]
  /** Names in the copied answer that look like secrets; they are still in it. */
  secretsInAnswer: string[]
  /** Why part of the request isn't in the example. */
  exampleNote: string | null
  /** Another flow that matches the same request. */
  overlap: { id: string; name: string; newFlowFirst: boolean } | null
}

export interface ServerInfo {
  adminPath: string
  redirectRootToAdmin: boolean
  historyRetention: string
  historyCleanupInterval: string
  maxCapturedBodyLength: number
  methods: string[]
  conditionSources: ConditionSource[]
  conditionOperators: ConditionOperator[]
  requiredFirstProcessor: string
}

export interface HistoryFilter {
  flowId?: string
  unmatched?: boolean
  search?: string
  status?: number
  errorsOnly?: boolean
  /** Only requests a Tag request step gave this tag (any case). */
  tag?: string
  beforeId?: string
  /** Leaves out requests newer than this one, so numbered pages hold still while new requests arrive. */
  upToId?: string
  /** From 1. */
  page?: number
  take?: number
}

export interface KeyValue {
  name: string
  value: string
}

export interface TestRequest {
  method: string
  path: string
  query: KeyValue[]
  headers: KeyValue[]
  body: string
}

export interface FlowTestResult {
  methodMatched: boolean
  pathMatched: boolean
  route: Record<string, string | null>
  branchName: string | null
  branchIndex: number | null
  statusCode: number
  headers: Record<string, string>
  body: string | null
  durationMs: number
  error: string | null
  steps: StepLog[]
  storeOutcome?: string | null
  /** The request's entry in History; null for paths flows never see. */
  historyId: string | null
  /** The tested flow when it answered; null when it didn't. */
  flowName: string | null
  /** The flow that answers this request when it doesn't ask for the tested one by id, when that is another one. */
  usualFlowName: string | null
  /** The flow closed the connection instead of finishing its answer. */
  connectionClosed: boolean
  /** The body as base64 when it isn't text. */
  bodyData: string | null
}

export interface StoredFile {
  id: string
  fileName: string
  contentType: string
  size: number
  createdAt: string
}

export interface StoreEntry {
  scope: string
  storeName: string
  key: string
  data: JsonObject
  updatedAt: string
  expiresAt: string | null
}

export interface EmailTestResult {
  sent: boolean
  messageId: string | null
  to: string[]
  error: string | null
}

export interface DebugProcessor {
  type: string
  name: string
  settings: JsonObject | null
  /** Says which step it is in every run. Its place in the list changes when a flow is called, as that flow's steps join in. */
  key: string
  depth: number
  /** The flow the step belongs to. */
  flowName: string
}

export interface DebugSession {
  sessionId: string | null
  methodMatched: boolean
  pathMatched: boolean
  route: Record<string, string | null>
  branchName: string | null
  branchIndex: number | null
  processors: DebugProcessor[]
  /** Index of the next processor to run. */
  position: number
  finished: boolean
  error: string | null
  stopReason: string | null
  storeOutcome: string | null
  fakeOutsideCalls: boolean
  steps: StepLog[]
  state: JsonObject
  elapsedMs: number
  /** The step that just ran was a Breakpoint that asked to pause. */
  paused: boolean
  /** Set once the run is finished and recorded. */
  historyId: string | null
  flowName: string | null
  /** The flow that answers this request when it doesn't ask for the one in the editor by id, when that is another one. */
  usualFlowName: string | null
  /** The request and the answer the caller received. Set once the run is finished; null for paths flows never see. */
  exchange: DebugExchange | null
}

export interface DebugExchange {
  method: string
  path: string
  queryString: string | null
  requestHeaders: Record<string, string>
  requestBody: StoredBody
  statusCode: number
  responseHeaders: Record<string, string>
  responseBody: StoredBody
  /** The flow closed the connection instead of finishing its answer. */
  connectionClosed: boolean
}

export interface DebugStateInput {
  vars?: JsonObject
  response?: { statusCode?: number; headers?: Record<string, string>; contentType?: string; body?: string }
}

export type StatsRange = '1h' | '24h' | '7d'

export interface StatsTotals {
  requests: number
  avgMs: number
  p95Ms: number
  /** 4xx and 5xx as a share of requests, 0 to 1. */
  errorRate: number
  fallbackHits: number
  activeFlows: number
}

export interface StatsBucket {
  start: string
  requests: number
  avgMs: number | null
  errors: number
}

export interface Stats {
  range: StatsRange
  from: string
  to: string
  bucketMinutes: number
  current: StatsTotals
  previous: StatsTotals
  buckets: StatsBucket[]
  status: { success: number; redirect: number; clientError: number; serverError: number }
  busiestFlows: { flowId: string; name: string; requests: number; avgMs: number; errorRate: number }[]
}

export interface MailStatsTotals {
  received: number
  /** Delivered straight to the inbox by a Send email step. */
  fromSteps: number
  withAttachments: number
  avgSizeBytes: number
  /** Distinct recipient addresses. */
  recipients: number
}

/** Inbox numbers for the Dashboard. `unread` and `stored` are the whole inbox now, whatever the range. */
export interface MailStats {
  range: StatsRange
  from: string
  to: string
  bucketMinutes: number
  enabled: boolean
  listening: boolean
  unread: number
  stored: number
  current: MailStatsTotals
  previous: MailStatsTotals
  buckets: { start: string; received: number }[]
  topRecipients: { address: string; received: number }[]
}

export interface TrafficStatsTotals {
  calls: number
  decrypted: number
  tunnelled: number
  plainHttp: number
  /** Never answered: couldn't connect, TLS failed, or the connection broke. */
  failed: number
  /** Answered 4xx or 5xx. */
  errorResponses: number
  /** (failed + errorResponses) / calls, 0 to 1. */
  errorRate: number
  /** Mean time of finished requests; tunnels aren't timed. */
  avgMs: number
  bytes: number
  hosts: number
}

/** HTTP proxy numbers for the Dashboard. Replays from the Traffic page aren't counted. */
export interface TrafficStats {
  range: StatsRange
  from: string
  to: string
  bucketMinutes: number
  enabled: boolean
  listening: boolean
  decrypting: boolean
  current: TrafficStatsTotals
  previous: TrafficStatsTotals
  buckets: { start: string; calls: number; avgMs: number | null; errors: number }[]
  busiestHosts: { host: string; calls: number; avgMs: number | null; errorRate: number; bytes: number }[]
}

/** Thrown for non-2xx responses. `errors` holds field errors from validation problems. */
export class ApiError extends Error {
  readonly status: number
  readonly errors: Record<string, string[]>

  constructor(status: number, message: string, errors: Record<string, string[]> = {}) {
    super(message)
    this.status = status
    this.errors = errors
  }
}

/** Shown when the browser gets no answer at all, e.g. the DevEcho server is stopped. */
export const UNREACHABLE_MESSAGE = "Can't reach the DevEcho server. Check that it's running, then try again."

/** fetch, but a network failure ("Failed to fetch") becomes an ApiError with status 0 and a clear message. */
async function send(url: string, init?: RequestInit): Promise<Response> {
  try {
    return await fetch(url, init)
  } catch (e) {
    if (e instanceof DOMException && e.name === 'AbortError') throw e
    throw new ApiError(0, UNREACHABLE_MESSAGE)
  }
}

/**
 * The words to show for an error answer: the field messages themselves when there are any (not the generic
 * "One or more validation errors occurred."), else our errorMessage, else the problem title.
 */
function problemMessage(problem: { errorMessage?: string; title?: string } | null, errors: Record<string, string[]>): string | null {
  const messages = [...new Set(Object.values(errors).flat())]
  if (messages.length > 0) {
    const shown = messages.slice(0, 3).join(' ')
    return messages.length > 3 ? `${shown} (and ${messages.length - 3} more)` : shown
  }

  return problem?.errorMessage ?? problem?.title ?? null
}

export async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await send(BASE + path, {
    ...init,
    headers: { 'Content-Type': 'application/json', ...init?.headers },
  })

  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`
    let errors: Record<string, string[]> = {}
    try {
      const problem = await response.json()
      errors = problem.errors ?? {}
      message = problemMessage(problem, errors) ?? message
    } catch {
      // Body was not JSON; keep the status text.
    }
    throw new ApiError(response.status, message, errors)
  }

  return response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

function queryString(filter: HistoryFilter): string {
  const params = new URLSearchParams()
  for (const [key, value] of Object.entries(filter)) {
    if (value !== undefined && value !== '' && value !== false) params.set(key, String(value))
  }
  const text = params.toString()
  return text ? `?${text}` : ''
}

export interface FlowExport {
  text: string
  fileName: string
  /** Secrets travel as {{ env.NAME }}; these variables must be set where the file is used. */
  envNames: string[]
  /** Flows in the file: the picked ones and the ones they call. */
  count: number
}

/** What to do when an imported flow has the same method and path as one that exists. */
export type ImportConflict = 'skip' | 'replace' | 'keep'

export interface FlowImportResult {
  created: string[]
  replaced: string[]
  skipped: string[]
  /** Not used, because a later flow in the file has the same method and path. */
  repeated?: string[]
  problems: { index: number; name: string | null; errors: Record<string, string[]> }[]
}

/** An operation in an OpenAPI spec. */
export interface OpenApiEndpoint {
  /** Names it in an import, e.g. "GET /pets/{petId}". */
  id: string
  method: string
  /** The flow's path, without the prefix. */
  path: string
  name: string
  tag: string | null
  deprecated: boolean
}

export interface OpenApiSpec {
  title: string
  version: string
  /** e.g. "OpenAPI 3.1" */
  format: string
  /** The path of the spec's first server, e.g. "/api/v3", or empty. */
  basePath: string
  endpoints: OpenApiEndpoint[]
  /** Problems in the spec that didn't stop us reading it. */
  warnings: string[]
  /** The spec itself, when the server fetched it. */
  text: string | null
}

export interface OpenApiImportInput {
  text: string
  endpoints: string[]
  pathPrefix: string
  /** Answer with the spec's examples where it has them, instead of fake data. */
  useExamples: boolean
  /** End every branch with a Check response step that holds its part of the spec. */
  checkAnswers: boolean
  onConflict: ImportConflict
  /** Group for the new flows, made if it doesn't exist. Empty for none. */
  group: string
}

/** What POST /flows/validate says about a draft: the same error keys a save would return, without saving. */
export interface FlowValidation {
  valid: boolean
  errorMessage: string | null
  errors: Record<string, string[]>
}

export function flowToInput(flow: Flow): FlowInput {
  const { name, description, method, pathTemplate, priority, enabled, branches, exampleRequest, group } = flow
  return { name, description: description ?? '', method, pathTemplate, priority, enabled, branches, exampleRequest: exampleRequest ?? null, group: group ?? '' }
}

/** A file a Capture upload step kept. */
export interface CapturedUpload {
  id: string
  capturedAt: string
  bucket: string
  flowId: string | null
  flowName: string | null
  requestId: string
  fieldName: string | null
  fileName: string
  contentType: string
  size: number
}

/** One call an Expectations step recorded. */
export interface RecordedCall {
  at: string
  method: string
  path: string
  query: string | null
  requestId: string
  flowId: string
  flowName: string
  value: string | null
}

export interface Expectation {
  name: string
  value: string | null
  count: number
  calls: RecordedCall[]
}

/** URL that downloads a kept upload (inline shows it in the browser instead). */
export function uploadContentUrl(id: string, inline = false): string {
  return `${BASE}/uploads/${id}/content${inline ? '?inline=true' : ''}`
}

/** Absolute URL a test calls to check an expectation, e.g. ?times=3. */
export function expectationVerifyUrl(name: string): string {
  return new URL(`${BASE}/expectations/${encodeURIComponent(name)}/verify`, window.location.href).toString()
}

/** URL of a stored body's raw bytes (served with its original content type). */
export function historyBodyUrl(id: string, part: 'request' | 'response'): string {
  return `${BASE}/history/${id}/body/${part}`
}

/** A problem in a template, with its 1-based line and column. */
export interface TemplateMessage {
  message: string
  line: number
  column: number
}

/** A path the template read that had no value in the sample. */
export interface MissingPath {
  path: string
  line: number
  column: number
}

export interface TemplateCheck {
  parseErrors: TemplateMessage[]
  output: string | null
  renderError: string | null
  /** null when the output isn't meant to be JSON. */
  isJson: boolean | null
  jsonError: string | null
  /** Set when the content type is XML (text/xml, application/soap+xml...). */
  isXml?: boolean | null
  xmlError?: string | null
  missing: MissingPath[]
}

export interface TemplatePreviewInput {
  flow: FlowInput
  branch: Branch
  /** The processor being written: every enabled step before it runs first. */
  processorIndex: number
  request?: TestRequest
  template?: string
  contentType?: string
  fakeOutsideCalls?: boolean
  flowId?: string
  /** The setting being written ("url", "rules.reply"), so names only it sees get sample values. */
  field?: string
  /** The template is an expression without braces; the output is its value as JSON. */
  expression?: boolean
}

/** A function templates can call, for the function picker and suggestions. */
export interface TemplateFunction {
  name: string
  group: string
  summary: string
  parameters: { name: string; type: 'text' | 'number' | 'boolean' | 'list' | 'value'; required: boolean; description: string | null }[]
  /** Reads best as value | function. */
  piped: boolean
  example: string | null
  output: string | null
}

export interface TemplatePreview {
  /** What the template sees: request, response, previous, steps, flow, branch, vars, store. */
  state: JsonObject
  /** For each name in vars, the step that set it. */
  varSources: Record<string, string>
  steps: { type: string; name: string; success: boolean; note: string | null }[]
  /** Set when a step before this one failed or stopped the branch. */
  problem: string | null
  check: TemplateCheck | null
  durationMs: number
}

export interface FlowTemplate {
  /** Path inside the templates folder without ".json", e.g. "email/sendgrid". */
  id: string
  category: string
  categoryLabel: string
  service: string
  name: string
  description?: string | null
  method: string
  path: string
}

/** A template whose route a flow already answers: open that flow, or keep both. */
export class TemplateConflictError extends ApiError {
  readonly flowId: string

  constructor(message: string, flowId: string) {
    super(409, message)
    this.flowId = flowId
  }
}

export const api = {
  info: () => request<ServerInfo>('/info'),
  processors: () => request<ProcessorType[]>('/processors'),
  flows: () => request<Flow[]>('/flows'),
  flow: (id: string) => request<Flow>(`/flows/${id}`),
  createFlow: (input: FlowInput) => request<Flow>('/flows', { method: 'POST', body: JSON.stringify(input) }),
  updateFlow: (id: string, input: FlowInput) =>
    request<Flow>(`/flows/${id}`, { method: 'PUT', body: JSON.stringify(input) }),
  /** Checks a draft with the same rules as a save, without saving it. */
  /** flowId is the saved flow being edited, so a call that leads back to it is caught. */
  validateFlow: (input: FlowInput, flowId?: string, signal?: AbortSignal) =>
    request<FlowValidation>(`/flows/validate${queryString({ flowId })}`, { method: 'POST', body: JSON.stringify(input), signal }),
  /** Sends a request through the server like a real one, with this flow (unsaved edits included) in place of its saved version. */
  testFlow: (flow: FlowInput, testRequest: TestRequest, flowId?: string) =>
    request<FlowTestResult>('/flows/test', { method: 'POST', body: JSON.stringify({ flow, request: testRequest, flowId }) }),
  /** The template helper: runs the steps before a processor (outside calls faked, store untouched) and renders a draft. */
  templatePreview: (input: TemplatePreviewInput, signal?: AbortSignal) =>
    request<TemplatePreview>('/templates/preview', { method: 'POST', body: JSON.stringify(input), signal }),
  /** Renders a template that isn't in a branch (an example request's value): helpers and fake data only. */
  templateRender: (input: { template: string; contentType?: string; expression?: boolean }, signal?: AbortSignal) =>
    request<TemplateCheck>('/templates/render', { method: 'POST', body: JSON.stringify(input), signal }),
  templateFunctions: () => request<TemplateFunction[]>('/templates/functions'),
  /** Lists the endpoints in an OpenAPI spec, sent as text or fetched by the server. Changes nothing. */
  readOpenApi: (input: { text?: string; url?: string }) =>
    request<OpenApiSpec>('/openapi/read', { method: 'POST', body: JSON.stringify(input) }),
  importOpenApi: (input: OpenApiImportInput) =>
    request<FlowImportResult>('/openapi/import', { method: 'POST', body: JSON.stringify(input) }),
  uploadFile: async (file: File) => {
    const form = new FormData()
    form.append('file', file)
    const response = await send(`${BASE}/files`, { method: 'POST', body: form })
    if (!response.ok) {
      let message = `${response.status} ${response.statusText}`
      try {
        const problem = await response.json()
        message = problemMessage(problem, problem.errors ?? {}) ?? message
      } catch { /* not JSON */ }
      throw new ApiError(response.status, message)
    }
    return (await response.json()) as StoredFile
  },
  file: (id: string) => request<StoredFile>(`/files/${id}`),
  /** Files in the fixtures folder that Static file steps serve. */
  fixtures: () => request<{ root: string; files: FixtureFile[] }>('/fixtures'),
  /** Puts a file into the fixtures folder (optionally in a sub-folder). A 409 means it exists; send overwrite to replace it. */
  uploadFixture: async (file: File, folder: string, overwrite: boolean) => {
    const form = new FormData()
    form.append('file', file)
    form.append('folder', folder)
    form.append('overwrite', String(overwrite))
    const response = await send(`${BASE}/fixtures`, { method: 'POST', body: form })
    if (!response.ok) {
      let message = `${response.status} ${response.statusText}`
      try {
        const problem = await response.json()
        message = problemMessage(problem, problem.errors ?? {}) ?? message
      } catch { /* not JSON */ }
      throw new ApiError(response.status, message)
    }
    return (await response.json()) as FixtureFile
  },
  deleteFixture: (path: string) =>
    request<{ deleted: string }>(`/fixtures?path=${encodeURIComponent(path)}`, { method: 'DELETE' }),
  storeEntries: (name?: string) => request<StoreEntry[]>(`/stores${name ? `?name=${encodeURIComponent(name)}` : ''}`),
  resetStore: (name?: string) =>
    request<{ deleted: number }>(`/stores${name ? `?name=${encodeURIComponent(name)}` : ''}`, { method: 'DELETE' }),
  uploads: (bucket: string) => request<CapturedUpload[]>(`/uploads?bucket=${encodeURIComponent(bucket)}`),
  clearUploads: (bucket: string) =>
    request<{ deleted: number }>(`/uploads?bucket=${encodeURIComponent(bucket)}`, { method: 'DELETE' }),
  expectation: (name: string) => request<Expectation>(`/expectations/${encodeURIComponent(name)}`),
  resetExpectation: (name: string) =>
    request<{ reset: boolean }>(`/expectations/${encodeURIComponent(name)}`, { method: 'DELETE' }),
  testEmail: (settings: JsonObject, testRequest?: TestRequest) =>
    request<EmailTestResult>('/processors/send-email/test', { method: 'POST', body: JSON.stringify({ settings, request: testRequest }) }),
  debugStart: (flow: FlowInput, testRequest: TestRequest, flowId: string | undefined, fakeOutsideCalls: boolean) =>
    request<DebugSession>('/debug', { method: 'POST', body: JSON.stringify({ flow, request: testRequest, flowId, fakeOutsideCalls }) }),
  debugStep: (id: string) => request<DebugSession>(`/debug/${id}/step`, { method: 'POST' }),
  debugSetState: (id: string, state: DebugStateInput) =>
    request<DebugSession>(`/debug/${id}/state`, { method: 'PUT', body: JSON.stringify(state) }),
  debugFake: (id: string, fake: boolean) => request<DebugSession>(`/debug/${id}/fake?fake=${fake}`, { method: 'PUT' }),
  debugEnd: (id: string) => request<void>(`/debug/${id}`, { method: 'DELETE' }),
  duplicateFlow: (id: string) => request<Flow>(`/flows/${id}/duplicate`, { method: 'POST' }),
  deleteFlow: (id: string) => request<void>(`/flows/${id}`, { method: 'DELETE' }),
  deleteFlows: (ids: string[]) => request<{ deleted: number }>('/flows/delete', { method: 'POST', body: JSON.stringify({ ids }) }),
  flowVersions: (id: string) => request<FlowVersions>(`/flows/${id}/versions`),
  /** What changed from a version to another one, or to the flow as it is now. */
  flowVersionChanges: (id: string, versionId: string, to?: string) =>
    request<FlowChange[]>(`/flows/${id}/versions/${versionId}/changes${to ? `?to=${to}` : ''}`),
  /** Saves the flow as it was. What it replaces is kept as a version too. */
  restoreFlowVersion: (id: string, versionId: string) => request<Flow>(`/flows/${id}/versions/${versionId}/restore`, { method: 'POST' }),
  deleteFlowVersion: (id: string, versionId: string) => request<void>(`/flows/${id}/versions/${versionId}`, { method: 'DELETE' }),
  deleteFlowVersions: (id: string) => request<{ deleted: number }>(`/flows/${id}/versions`, { method: 'DELETE' }),
  flowGroups: () => request<FlowGroup[]>('/flow-groups'),
  createFlowGroup: (name: string) => request<FlowGroup>('/flow-groups', { method: 'POST', body: JSON.stringify({ name }) }),
  /** Changes only what is sent. */
  updateFlowGroup: (id: string, change: { name?: string; enabled?: boolean }) =>
    request<FlowGroup>(`/flow-groups/${id}`, { method: 'PATCH', body: JSON.stringify(change) }),
  /** Its flows stay, in no group. */
  deleteFlowGroup: (id: string) => request<void>(`/flow-groups/${id}`, { method: 'DELETE' }),
  /** Into a group by name, made if it doesn't exist; an empty name takes them out of any. */
  moveFlows: (ids: string[], group: string) =>
    request<{ moved: number }>('/flows/group', { method: 'POST', body: JSON.stringify({ ids, group }) }),
  /** The seed-file format: a JSON array of flows. */
  exportFlows: async (which: { ids: string[] } | { groupId: string }): Promise<FlowExport> => {
    const response = await send(`${BASE}/flows/export`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(which),
    })
    if (!response.ok) throw new ApiError(response.status, `${response.status} ${response.statusText}`)
    const text = await response.text()
    const fileName = /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'devecho-flows.json'
    const envNames = [...new Set([...text.matchAll(/\{\{\s*env\.([A-Za-z_][A-Za-z0-9_]*)\s*\}\}/g)].map((m) => m[1]))]
    return { text, fileName, envNames, count: (JSON.parse(text) as unknown[]).length }
  },
  /** `group` puts every flow in that group ('' for none), and only flows already in it can clash. Undefined goes by the file. */
  importFlows: (flows: unknown, onConflict: ImportConflict, group?: string) =>
    request<FlowImportResult>(`/flows/import?onConflict=${onConflict}${group === undefined ? '' : `&group=${encodeURIComponent(group)}`}`, { method: 'POST', body: JSON.stringify(flows) }),
  /** Renders an example request's templates (fake data and so on) into a request that can be sent. */
  renderExample: (example: TestRequest, signal?: AbortSignal) =>
    request<TestRequest>('/flows/example', { method: 'POST', body: JSON.stringify(example), signal }),
  flowTemplates: () => request<FlowTemplate[]>('/flow-templates'),
  createFromTemplate: async (id: string, keepBoth = false): Promise<Flow> => {
    const response = await send(`${BASE}/flow-templates/create`, {
      method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ id, keepBoth }),
    })
    if (response.status === 409) {
      const body = await response.json().catch(() => ({}))
      if (body.flowId) throw new TemplateConflictError(body.errorMessage ?? 'A flow already answers this route.', body.flowId)
    }
    if (!response.ok) {
      const body = await response.json().catch(() => null)
      throw new ApiError(response.status, problemMessage(body, body?.errors ?? {}) ?? `${response.status} ${response.statusText}`, body?.errors ?? {})
    }
    return (await response.json()) as Flow
  },
  history: (filter: HistoryFilter) => request<HistoryPage>(`/history${queryString(filter)}`),
  /** `scope` keeps Newer/Older inside the flow filter the list was showing. */
  historyEntry: (id: string, scope: { flowId?: string; unmatched?: boolean } = {}) =>
    request<HistoryDetail>(`/history/${id}${queryString(scope)}`),
  /** A flow that answers a recorded request, with secrets left out. Send it to createFlow to keep it. */
  historyFlow: (id: string, choices: HistoryFlowChoices) =>
    request<HistoryFlow>(`/history/${id}/flow?anyId=${choices.anyId}&copyAnswer=${choices.copyAnswer}`),
  stats: (range: StatsRange, flowId?: string) =>
    request<Stats>(`/stats?range=${range}${flowId ? `&flowId=${flowId}` : ''}`),
  mailStats: (range: StatsRange) => request<MailStats>(`/stats/mail?range=${range}`),
  trafficStats: (range: StatsRange) => request<TrafficStats>(`/stats/traffic?range=${range}`),
  clearHistory: (flowId?: string) =>
    request<{ deleted: number }>(`/history${flowId ? `?flowId=${flowId}` : ''}`, { method: 'DELETE' }),
}

export const HTTP_METHODS = ['ANY', 'GET', 'POST', 'PUT', 'PATCH', 'DELETE', 'QUERY', 'HEAD', 'OPTIONS'] as const

export const RESPONSE_SETUP = 'response-setup'

/** URL of an uploaded file's bytes. */
export function fileContentUrl(id: string): string {
  return `${BASE}/files/${id}/content`
}

export const PROCESSOR_GROUPS: { category: ProcessorCategory; label: string; hint?: string }[] = [
  { category: 'body', label: 'Body writers', hint: 'One per branch: these write the response body.' },
  { category: 'protocols', label: 'Protocols', hint: 'GraphQL, SOAP, WebSocket, gRPC and sign-in. Steps that answer count as the body writer.' },
  { category: 'response', label: 'Response tweaks', hint: 'Change the response another step wrote: cookies and compression.' },
  { category: 'calls', label: 'Calls', hint: 'Call other flows and systems, now or later.' },
  { category: 'checks', label: 'Checks', hint: 'Check the request, or fail on purpose.' },
  { category: 'data', label: 'Data', hint: 'Variables, stores, tokens, fake data and logging.' },
  { category: 'timing', label: 'Timing', hint: 'Delays.' },
  { category: 'other', label: 'Other', hint: 'Help for whoever works on the flow: notes, to dos, links, sections, breakpoints, tags and snapshots.' },
]

export const CONDITION_SOURCES: { value: ConditionSource; label: string; keyLabel?: string }[] = [
  { value: 'header', label: 'Header', keyLabel: 'key' },
  { value: 'query', label: 'Query', keyLabel: 'page' },
  { value: 'route', label: 'Route value', keyLabel: 'id' },
  { value: 'json', label: 'JSON body', keyLabel: 'order.items[0].id' },
  { value: 'xml', label: 'XML body (XPath)', keyLabel: '//Body/*[1]/Id' },
  { value: 'soapOperation', label: 'SOAP operation' },
  { value: 'form', label: 'Form field', keyLabel: 'username' },
  { value: 'body', label: 'Raw body' },
  { value: 'template', label: 'Scriban' },
]

export const CONDITION_OPERATORS: { value: ConditionOperator; label: string; needsValue: boolean }[] = [
  { value: 'equals', label: 'equals', needsValue: true },
  { value: 'notEquals', label: 'does not equal', needsValue: true },
  { value: 'contains', label: 'contains', needsValue: true },
  { value: 'startsWith', label: 'starts with', needsValue: true },
  { value: 'regex', label: 'matches regex', needsValue: true },
  { value: 'exists', label: 'exists', needsValue: false },
  { value: 'notExists', label: 'is missing', needsValue: false },
]
