// Client for the Identity API at {AdminPath}/api/identity: mock sign-in providers and the sign-in picker.
import { ApiError, basePath, UNREACHABLE_MESSAGE } from '../api'

const BASE = ((import.meta.env.VITE_API_BASE as string | undefined) ?? `${basePath}/api`) + '/identity'

export type GroupClaim = 'ids' | 'names' | 'none'
export type NameIdFormat = 'email' | 'persistent' | 'transient' | 'unspecified'

export interface IdentitySettings {
  tenant: string | null
  domain: string | null
  publicBaseUrl: string | null
  tokenLifetimeMinutes: number
  acceptUnknownApps: boolean
  rememberLastUser: boolean
  groupClaim: GroupClaim
  realIssuer: boolean
  samlNameIdFormat: NameIdFormat
  signSamlResponse: boolean
}

export interface MockClaim { name: string; value: string }

export interface MockUser {
  id: string
  username: string
  displayName: string
  givenName: string | null
  familyName: string | null
  email: string | null
  jobTitle: string | null
  groups: string[]
  roles: string[]
  claims: MockClaim[]
  disabled: boolean
}

export interface MockGroup { id: string; name: string }

export interface MockApp {
  clientId: string
  name: string
  clientSecret: string | null
  redirectUris: string[]
  identifierUri: string | null
  scopes: string[]
  appRoles: string[]
  accessTokenVersion: number
  samlEntityId: string | null
  samlAcsUrl: string | null
}

export interface IdentityConfig {
  settings: IdentitySettings
  users: MockUser[]
  groups: MockGroup[]
  apps: MockApp[]
}

export interface IdentityTemplate {
  id: string
  name: string
  description: string
  oidc: boolean
  saml: boolean
  tenantLabel: string | null
  defaultSlug: string
}

export interface ProviderSummary {
  id: string
  name: string
  slug: string
  template: string
  templateName: string
  enabled: boolean
  users: number
  groups: number
  apps: number
  authority: string
  createdAt: string
  updatedAt: string
}

export interface ConnectionValue { label: string; value: string; help: string | null }
export interface ConnectionGuide {
  title: string
  steps: string[]
}

export interface ConnectionGuide { title: string; steps: string[] }
export interface ConnectionSnippet { title: string; language: string; code: string }

export interface Provider {
  id: string
  name: string
  slug: string
  template: string
  templateName: string
  enabled: boolean
  createdAt: string
  updatedAt: string
  oidc: boolean
  saml: boolean
  tenantLabel: string | null
  tenant: string
  baseUrl: string
  authority: string
  config: IdentityConfig
  connection: ConnectionValue[]
  guides: ConnectionGuide[]
  snippets: ConnectionSnippet[]
  endpoints: {
    authorize: string | null
    token: string | null
    userInfo: string | null
    logout: string | null
    discovery: string | null
    samlMetadata: string | null
    samlSso: string | null
  }
  certificate: { subject: string; thumbprint: string; notAfter: string; pem: string }
}

export interface ProviderInput {
  name: string
  slug: string
  enabled: boolean
  config: IdentityConfig
}

export interface Activity {
  at: string
  providerId: string
  kind: string
  user: string | null
  app: string | null
  detail: string | null
  failed: boolean
}

export interface SignInUser {
  id: string
  displayName: string
  username: string
  email: string | null
  jobTitle: string | null
  disabled: boolean
  groups: string[]
  roles: string[]
}

export interface SignInRequest {
  id: string
  providerId: string
  providerName: string
  template: string
  templateName: string
  protocol: 'oidc' | 'saml'
  clientId: string
  appName: string | null
  knownApp: boolean
  returnTo: string
  scopes: string[]
  responseType: string | null
  users: SignInUser[]
  selectedUserId: string | null
  rememberLastUser: boolean
  isTest: boolean
}

export type Claims = Record<string, unknown>

export interface SamlAttribute { name: string; values: string[]; friendlyName: string | null }

export interface SignInPreview {
  idToken: Claims | null
  accessToken: Claims | null
  userInfo: Claims | null
  saml: { nameId: string; nameIdFormat: string; audience: string; recipient: string; attributes: SamlAttribute[] } | null
  problem: string | null
}

export interface SamlTestResult {
  status: string | null
  nameId: string | null
  attributes: SamlAttribute[]
  signatures: number
  signaturesValid: boolean
  xml: string
}

export interface ProviderExport {
  text: string
  fileName: string
  count: number
  /** Apps whose client secret is in the file, as "Provider / App". */
  secretApps: string[]
}

async function send(path: string, init?: RequestInit): Promise<Response> {
  let response: Response
  try {
    response = await fetch(BASE + path, { ...init, headers: { 'Content-Type': 'application/json', ...init?.headers } })
  } catch {
    throw new ApiError(0, UNREACHABLE_MESSAGE)
  }

  if (!response.ok) {
    let message = `${response.status} ${response.statusText}`
    let errors: Record<string, string[]> = {}
    try {
      const problem = await response.json()
      errors = problem.errors ?? {}
      const messages = [...new Set(Object.values(errors).flat())]
      message = messages.length > 0 ? messages.slice(0, 3).join(' ') : problem.errorMessage ?? problem.title ?? message
    } catch {
      // Not JSON: keep the status text.
    }
    throw new ApiError(response.status, message, errors)
  }

  return response
}

async function request<T>(path: string, init?: RequestInit): Promise<T> {
  const response = await send(path, init)
  return response.status === 204 ? (undefined as T) : ((await response.json()) as T)
}

export const identityApi = {
  templates: () => request<IdentityTemplate[]>('/templates'),
  providers: () => request<ProviderSummary[]>('/providers'),
  provider: (id: string) => request<Provider>(`/providers/${id}`),
  create: (template: string, name?: string, slug?: string, empty = false) =>
    request<Provider>('/providers', { method: 'POST', body: JSON.stringify({ template, name, slug, empty }) }),
  update: (id: string, input: ProviderInput) => request<Provider>(`/providers/${id}`, { method: 'PUT', body: JSON.stringify(input) }),
  remove: (id: string) => request<void>(`/providers/${id}`, { method: 'DELETE' }),
  importProviders: (json: string) => request<ProviderSummary[]>('/providers/import', { method: 'POST', body: json }),
  exportProviders: async (ids: string[]): Promise<ProviderExport> => {
    const response = await send('/providers/export', { method: 'POST', body: JSON.stringify({ ids }) })
    const text = await response.text()
    const providers = JSON.parse(text) as { name: string; config: IdentityConfig }[]
    return {
      text,
      fileName: /filename="?([^";]+)"?/.exec(response.headers.get('Content-Disposition') ?? '')?.[1] ?? 'devecho-identity.json',
      count: providers.length,
      secretApps: providers.flatMap((p) => p.config.apps.filter((a) => a.clientSecret).map((a) => `${p.name} / ${a.name}`)),
    }
  },
  exportUrl: (id: string) => `${BASE}/providers/${id}/export`,
  certificateUrl: (id: string) => `${BASE}/providers/${id}/certificate`,
  activity: (id: string) => request<Activity[]>(`/providers/${id}/activity`),
  signIn: (requestId: string) => request<SignInRequest>(`/sign-in/${requestId}`),
  preview: (requestId: string, userId: string) =>
    request<SignInPreview>(`/sign-in/${requestId}/preview?userId=${encodeURIComponent(userId)}`),
  choose: (requestId: string, userId: string, remember: boolean) =>
    request<{ url: string }>(`/sign-in/${requestId}`, { method: 'POST', body: JSON.stringify({ userId, remember }) }),
  cancel: (requestId: string) => request<{ url: string }>(`/sign-in/${requestId}/cancel`, { method: 'POST' }),
  trySaml: (id: string, clientId: string | null) =>
    request<{ url: string }>(`/providers/${id}/try/saml`, { method: 'POST', body: JSON.stringify({ clientId }) }),
  samlResult: (resultId: string) => request<SamlTestResult>(`/try/saml/${resultId}`),
}

export function newId(): string {
  return crypto.randomUUID()
}

export function emptyUser(): MockUser {
  return {
    id: newId(), username: '', displayName: '', givenName: null, familyName: null, email: null, jobTitle: null,
    groups: [], roles: [], claims: [], disabled: false,
  }
}

export function emptyApp(entra: boolean): MockApp {
  return {
    clientId: entra ? newId() : '', name: '', clientSecret: null, redirectUris: [], identifierUri: null, scopes: [], appRoles: [],
    accessTokenVersion: 2, samlEntityId: null, samlAcsUrl: null,
  }
}

/** Decodes a JWT's payload for display (no checks). */
export function decodeJwt(token: string): { header: Claims; payload: Claims } | null {
  const parts = token.split('.')
  if (parts.length < 2) return null
  try {
    const decode = (part: string) => {
      const base64 = part.replace(/-/g, '+').replace(/_/g, '/')
      const padded = base64 + '='.repeat((4 - (base64.length % 4)) % 4)
      const bytes = Uint8Array.from(atob(padded), (c) => c.charCodeAt(0))
      return JSON.parse(new TextDecoder().decode(bytes)) as Claims
    }
    return { header: decode(parts[0]), payload: decode(parts[1]) }
  } catch {
    return null
  }
}
