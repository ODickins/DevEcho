import { request } from '../api'

/** The scope of a store every flow shares; any other scope is the id of the flow it belongs to. */
export const ALL_FLOWS = '*'

export interface StoreSummary {
  scope: string
  storeName: string
  /** The flow it belongs to; null for a shared store, or when the flow is gone. */
  flowName: string | null
  count: number
  updatedAt: string
}

export interface StoreOverview {
  /** A transaction is open, so changes wait for it. */
  locked: boolean
  stores: StoreSummary[]
}

export interface StoreEntryRow {
  key: string
  /** The start of the value's JSON. */
  preview: string
  size: number
  updatedAt: string
  expiresAt: string | null
}

export interface StoreEntryPage {
  items: StoreEntryRow[]
  total: number
  nextAfterKey: string | null
  /** The page these are from; null unless a page number was asked for. */
  page: number | null
}

export interface StoreEntryValue {
  key: string
  /** The value as text, never parsed on the way, so 12345678901234567890 stays that number. */
  json: string
  updatedAt: string
  expiresAt: string | null
}

export interface StoreEntryChange {
  scope: string
  storeName: string
  key: string
  /** Must be valid JSON; check it first. */
  json: string
  /** A time span such as "01:00:00", '' for never, or null to keep the current expiry. */
  forgetAfter: string | null
  /** Refuses the save when the entry was changed after this. */
  ifUpdatedAt?: string
}

const query = (values: Record<string, string | undefined>) => {
  const params = new URLSearchParams()
  for (const [key, value] of Object.entries(values)) if (value !== undefined) params.set(key, value)
  return params.toString()
}

/** Puts the value in as the text it is: JSON.parse and back would round large numbers. */
function changeBody({ json, forgetAfter, ...rest }: StoreEntryChange) {
  JSON.parse(json)
  const envelope = JSON.stringify(forgetAfter === null ? rest : { ...rest, forgetAfter })
  return `${envelope.slice(0, -1)},"data":${json}}`
}

export const storesApi = {
  overview: () => request<StoreOverview>('/stores/overview'),
  entries: (scope: string, name: string, search: string, page: number, take: number) =>
    request<StoreEntryPage>(`/stores/entries?${query({ scope, name, search: search || undefined, page: String(page), take: String(take) })}`),
  entry: (scope: string, name: string, key: string) => request<StoreEntryValue>(`/stores/entry?${query({ scope, name, key })}`),
  add: (change: StoreEntryChange) => request<StoreEntryValue>('/stores/entry', { method: 'POST', body: changeBody(change) }),
  save: (change: StoreEntryChange) => request<StoreEntryValue>('/stores/entry', { method: 'PUT', body: changeBody(change) }),
  remove: (scope: string, name: string, key: string) =>
    request<void>(`/stores/entry?${query({ scope, name, key })}`, { method: 'DELETE' }),
  clear: (scope: string, name: string) => request<{ deleted: number }>(`/stores?${query({ scope, name })}`, { method: 'DELETE' }),
}

export const scopeLabel = (store: { scope: string; flowName: string | null }) =>
  store.scope === ALL_FLOWS ? 'All flows' : store.flowName ?? 'Deleted flow'

/** How a template reads this entry, e.g. store.sms["447700900123"]. */
export const templatePath = (storeName: string, key: string) =>
  `store${/^[A-Za-z_]\w*$/.test(storeName) ? `.${storeName}` : `[${JSON.stringify(storeName)}]`}[${JSON.stringify(key)}]`

/** "in 52 min", for an expiry. */
export function timeLeft(expiresAt: string): string {
  const seconds = Math.max(0, (new Date(expiresAt).getTime() - Date.now()) / 1000)
  if (seconds < 90) return `in ${Math.ceil(seconds)} s`
  if (seconds < 90 * 60) return `in ${Math.round(seconds / 60)} min`
  if (seconds < 36 * 3600) return `in ${Math.round(seconds / 3600)} hours`
  return `in ${Math.round(seconds / 86400)} days`
}
