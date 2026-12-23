// Client for the Inbox API at {AdminPath}/api/mail. Kept apart from ../api.ts so the inbox is self-contained.
import { ApiError, basePath, UNREACHABLE_MESSAGE } from '../api'
import { PANE_PAGE_SIZE } from '../paging'

const API = (import.meta.env.VITE_API_BASE as string | undefined) ?? `${basePath}/api`
const BASE = API + '/mail'

export type SearchField = 'all' | 'recipient' | 'sender' | 'subject' | 'body'

export interface MailSummary {
  id: string
  receivedAt: string
  isRead: boolean
  from: string | null
  to: string | null
  recipients: string
  subject: string
  size: number
  hasHtml: boolean
  attachmentCount: number
  preview: string | null
}

export interface MailPage {
  items: MailSummary[]
  nextBeforeId: string | null
  total: number
  unread: number
  /** The page these are from; null unless a page number was asked for. */
  page: number | null
}

export interface MailAttachment {
  index: number
  fileName: string
  contentType: string
  size: number
  contentId: string | null
  inline: boolean
}

export interface MailDetail {
  id: string
  receivedAt: string
  from: string | null
  to: string | null
  cc: string | null
  recipients: string
  envelopeFrom: string | null
  subject: string
  messageId: string | null
  date: string | null
  source: string | null
  size: number
  textBody: string | null
  hasHtml: boolean
  headers: { name: string; value: string }[]
  attachments: MailAttachment[]
  newerId: string | null
  olderId: string | null
}

export interface MailInfo {
  enabled: boolean
  /** Port we listen on inside the container. */
  port: number
  /** DevEcho__Smtp__PublicHost, when apps reach us by another name or IP (a LoadBalancer, say). */
  publicHost: string | null
  /** Port apps connect to: DevEcho__Smtp__PublicPort, or port. */
  publicPort: number
  listening: boolean
  error: string | null
  retention: string
  maxMessageSize: number
  startTls: boolean
  tlsError: string | null
  certificate: {
    subject: string
    notAfter: string
    thumbprint: string
    selfSigned: boolean
    /** 'devecho-ca' when our development CA issued it, otherwise the mounted file's path. */
    source: string
    names: string[]
    ca: { subject: string; notAfter: string; thumbprint: string } | null
  } | null
}

export interface MailFilter {
  search?: string
  field?: SearchField
}

const call = <T,>(path: string, init?: RequestInit) => callApi<T>('/mail' + path, init)

/** Calls a path under {AdminPath}/api and reads the JSON or text it answers. Shared with the Messages tab. */
export async function callApi<T>(path: string, init?: RequestInit): Promise<T> {
  let response: Response
  try {
    response = await fetch(API + path, init)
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
  const type = response.headers.get('Content-Type') ?? ''
  return (type.includes('json') ? await response.json() : await response.text()) as T
}

export function query(params: Record<string, string | number | undefined>): string {
  const search = new URLSearchParams()
  for (const [key, value] of Object.entries(params)) {
    if (value !== undefined && value !== '') search.set(key, String(value))
  }
  const text = search.toString()
  return text ? `?${text}` : ''
}

/** Search and field, only when there is a search term. Shared by the list and Newer/Older on a message. */
export function filterParams(filter: MailFilter): Record<string, string | undefined> {
  const search = filter.search?.trim()
  return search ? { search, field: filter.field && filter.field !== 'all' ? filter.field : undefined } : {}
}

export const mailApi = {
  info: () => call<MailInfo>('/info'),
  unread: () => call<{ unread: number }>('/unread'),
  list: (filter: MailFilter, page: number, upToId?: string) =>
    call<MailPage>('/' + query({ ...filterParams(filter), page, upToId, take: PANE_PAGE_SIZE })),
  message: (id: string, filter: MailFilter) => call<MailDetail>(`/${id}${query(filterParams(filter))}`),
  raw: (id: string) => call<string>(`/${id}/raw`),
  markUnread: (id: string) => call<void>(`/${id}/unread`, { method: 'POST' }),
  markAllRead: () => call<void>('/read-all', { method: 'POST' }),
  remove: (id: string) => call<void>(`/${id}`, { method: 'DELETE' }),
  sample: () => call<{ id: string }>('/sample', { method: 'POST' }),
  clear: () => call<{ deleted: number }>('/', { method: 'DELETE' }),
}

export const mailUrls = {
  html: (id: string, remote = false) => `${BASE}/${id}/html${remote ? '?remote=true' : ''}`,
  ca: () => `${BASE}/ca.crt`,
  eml: (id: string) => `${BASE}/${id}/raw?download=true`,
  attachment: (id: string, index: number) => `${BASE}/${id}/attachments/${index}`,
}

export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

/** "Ada <ada@example.com>" becomes "Ada"; a bare address stays as it is. */
export function displayName(address: string | null): string {
  if (!address) return '(no sender)'
  const match = /^\s*"?([^"<]+?)"?\s*<[^>]+>/.exec(address)
  return match ? match[1] : address
}

/** "Ada Lovelace <ada@x>" gives "AL"; "billing@x" gives "B". */
export function initials(address: string | null): string {
  const name = displayName(address).replace(/@.*/, '')
  const parts = name.split(/[\s._-]+/).filter(Boolean)
  return ((parts[0]?.[0] ?? '?') + (parts.length > 1 ? parts[parts.length - 1][0] : '')).toUpperCase()
}

/** The address part of "Name <address>". */
export function addressOf(address: string | null): string {
  if (!address) return ''
  const match = /<([^>]+)>/.exec(address)
  return match ? match[1] : address
}

/** Today: "22:57". Earlier: "19 Dec". */
export function shortTime(iso: string): string {
  const date = new Date(iso)
  const now = new Date()
  return date.toDateString() === now.toDateString()
    ? date.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })
    : date.toLocaleDateString(undefined, { day: 'numeric', month: 'short' })
}
