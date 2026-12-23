// Client for the Traffic API at {AdminPath}/api/traffic. Kept apart from ../api.ts so the proxy is self-contained.
import { PANE_PAGE_SIZE } from '../paging'
import { ApiError, basePath, UNREACHABLE_MESSAGE } from '../api'

const BASE = ((import.meta.env.VITE_API_BASE as string | undefined) ?? `${basePath}/api`) + '/traffic'

export type TrafficKind = 'http' | 'https' | 'tunnel' | 'replay'
export type TrafficState = 'open' | 'done' | 'failed'

export interface TrafficInfo {
  enabled: boolean
  /** Port we listen on inside the container. */
  port: number
  /** DevEcho__HttpProxy__PublicHost, when apps reach us by another name or IP (a LoadBalancer, say). */
  publicHost: string | null
  /** Port apps connect to: DevEcho__HttpProxy__PublicPort, or port. */
  publicPort: number
  listening: boolean
  error: string | null
  decrypting: boolean
  decryptUntil: string | null
  defaultDecryptMinutes: number
  maxDecryptMinutes: number
  retention: string
  maxCapturedBodyLength: number
  includeHosts: string[]
  excludeHosts: string[]
  ignoreUpstreamCertificateErrors: boolean
  ca: { subject: string; notAfter: string; thumbprint: string } | null
  caError: string | null
  openConnections: number
  serverTime: string
}

export interface TrafficSummary {
  id: string
  startedAt: string
  kind: TrafficKind
  state: TrafficState
  clientIp: string | null
  host: string
  port: number
  serverIp: string | null
  method: string | null
  url: string | null
  statusCode: number | null
  upgrade: 'websocket' | 'sse' | string | null
  responseContentType: string | null
  requestBodySize: number
  responseBodySize: number
  bytesSent: number
  bytesReceived: number
  durationMs: number | null
  frameCount: number
  error: string | null
}

export interface TrafficPage {
  items: TrafficSummary[]
  nextBeforeId: string | null
  total: number
  /** The page these are from; null unless a page number was asked for. */
  page: number | null
}

export interface TrafficHeader {
  name: string
  value: string
}

/** A recorded body. `data` is base64; `decoded` when we undid its Content-Encoding for you. */
export interface TrafficBody {
  data: string | null
  size: number
  contentType: string | null
  truncated: boolean
  encoding: string | null
  decoded: boolean
}

export interface TrafficDetail {
  id: string
  startedAt: string
  kind: TrafficKind
  state: TrafficState
  connectionId: string | null
  clientIp: string | null
  clientPort: number | null
  host: string
  port: number
  serverIp: string | null
  method: string | null
  url: string | null
  httpVersion: string | null
  statusCode: number | null
  reasonPhrase: string | null
  upgrade: string | null
  bytesSent: number
  bytesReceived: number
  connectMs: number | null
  tlsMs: number | null
  timeToFirstByteMs: number | null
  durationMs: number | null
  frameCount: number
  error: string | null
  requestHeaders: TrafficHeader[]
  responseHeaders: TrafficHeader[]
  requestBody: TrafficBody
  responseBody: TrafficBody
  newerId: string | null
  olderId: string | null
}

export interface TrafficFrame {
  id: string
  sequence: number
  at: string
  direction: 'sent' | 'received'
  type: string
  size: number
  truncated: boolean
  data: string
}

/** Only these three, on purpose: the site, where it came from, where it went. */
export interface TrafficFilter {
  host?: string
  clientIp?: string
  serverIp?: string
}

async function call<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response
  try {
    response = await fetch(BASE + path, {
      ...init,
      headers: init?.body ? { 'Content-Type': 'application/json', ...init?.headers } : init?.headers,
    })
  } catch (e) {
    if (e instanceof DOMException && e.name === 'AbortError') throw e
    throw new ApiError(0, UNREACHABLE_MESSAGE)
  }
  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`
    try {
      const body = await response.json()
      message = body.errorMessage ?? body.title ?? message
    } catch {
      // Not JSON; keep the status text.
    }
    throw new ApiError(response.status, message)
  }
  if (response.status === 204) return undefined as T
  return (await response.json()) as T
}

export function filterParams(filter: TrafficFilter): Record<string, string> {
  const params: Record<string, string> = {}
  for (const key of ['host', 'clientIp', 'serverIp'] as const) {
    const value = filter[key]?.trim()
    if (value) params[key] = value
  }
  return params
}

function query(params: Record<string, string | number | undefined>): string {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== '') search.set(key, String(value))
  }
  const text = search.toString()
  return text ? `?${text}` : ''
}

export const trafficApi = {
  info: () => call<TrafficInfo>('/info'),
  decrypt: (minutes: number) => call<TrafficInfo>('/decrypt', { method: 'POST', body: JSON.stringify({ minutes }) }),
  stopDecrypting: () => call<TrafficInfo>('/decrypt', { method: 'DELETE' }),
  regenerateCa: () => call<{ message: string }>('/ca/regenerate', { method: 'POST' }),
  saveHosts: (includeHosts: string[], excludeHosts: string[]) =>
    call<TrafficInfo>('/hosts', { method: 'PUT', body: JSON.stringify({ includeHosts, excludeHosts }) }),
  list: (filter: TrafficFilter, page: number, upToId?: string) =>
    call<TrafficPage>('/sessions' + query({ ...filterParams(filter), page, upToId, take: PANE_PAGE_SIZE })),
  session: (id: string, filter: TrafficFilter) => call<TrafficDetail>(`/sessions/${id}${query(filterParams(filter))}`),
  frames: (id: string, after?: number) =>
    call<{ items: TrafficFrame[]; nextAfter: number | null }>(`/sessions/${id}/frames${query({ after, take: 2000 })}`),
  replay: (id: string) => call<{ id: string; statusCode: number | null; errorMessage: string | null }>(`/sessions/${id}/replay`, { method: 'POST' }),
  clear: () => call<{ deleted: number }>('/sessions', { method: 'DELETE' }),
}

export const trafficUrls = {
  ca: () => `${BASE}/ca.crt`,
  body: (id: string, part: 'request' | 'response') => `${BASE}/sessions/${id}/body/${part}`,
}

/** An encrypted tunnel or a socket has no request we can send again. */
export const canReplay = (call: Pick<TrafficSummary, 'kind' | 'method' | 'upgrade'>) =>
  call.kind !== 'tunnel' && call.method !== 'CONNECT' && call.upgrade !== 'websocket'

/** 512 B, 3.4 KB, 1.2 MB. */
export function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

/** 85 ms, 1.24 s, 2 min 5 s. */
export function formatDuration(ms: number | null): string {
  if (ms === null) return '…'
  if (ms < 1000) return `${Math.round(ms)} ms`
  if (ms < 60_000) return `${(ms / 1000).toFixed(2)} s`
  const minutes = Math.floor(ms / 60_000)
  return `${minutes} min ${Math.round((ms % 60_000) / 1000)} s`
}

/** The path and query of a URL, or the URL itself when it isn't one (a tunnel's host:port). */
export function pathOf(url: string | null): string {
  if (!url) return ''
  try {
    const parsed = new URL(url)
    return parsed.pathname + parsed.search
  } catch {
    return url
  }
}

/** Where to point HTTP_PROXY / HTTPS_PROXY. */
export function proxyAddress(info: TrafficInfo): string {
  return `http://${info.publicHost ?? 'localhost'}:${info.publicPort}`
}
