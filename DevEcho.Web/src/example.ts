import type { TestRequest } from './api'
import type { Draft } from './components/TestDialog'
import { fillXmlWithFakeData, isXmlType, looksLikeXml } from './xml'

/** Turns a stored or rendered request into the Test dialog's draft: body type from its Content-Type. */
export function fromTestRequest(request: TestRequest, fallbackMethod: string): Draft {
  const headers = request.headers ?? []
  const contentType = headers.find((h) => h.name.toLowerCase() === 'content-type')?.value ?? ''
  const body = request.body ?? ''
  const bodyType: Draft['bodyType'] = body === '' ? 'none'
    : contentType.includes('x-www-form-urlencoded') ? 'form'
    : contentType.includes('json') || (!contentType && /^\s*[[{]/.test(body)) ? 'json'
    : isXmlType(contentType) || (!contentType && looksLikeXml(body)) ? 'xml'
    : 'text'
  // The Body tab sets JSON and form Content-Types itself; keep any other (e.g. text/xml; action=...) as a header.
  const keep = (name: string) => !(name.toLowerCase() === 'content-type' && (bodyType === 'json' || bodyType === 'form'))
  return {
    method: request.method || fallbackMethod,
    path: request.path ?? '/',
    query: (request.query ?? []).map(({ name, value }) => ({ name, value, enabled: true })),
    headers: headers.filter((h) => keep(h.name)).map(({ name, value }) => ({ name, value, enabled: true })),
    bodyType,
    body: bodyType === 'form' ? '' : body,
    form: bodyType === 'form'
      ? [...new URLSearchParams(body).entries()].map(([name, value]) => ({ name, value, enabled: true }))
      : [],
  }
}

/** The headers that ask us for one flow, or for the flows of one group. */
export const FLOW_ID_HEADER = 'X-DevEcho-Flow-Id'
export const GROUP_NAME_HEADER = 'X-DevEcho-Group-Name'
export const isPickHeader = (name: string) => [FLOW_ID_HEADER, GROUP_NAME_HEADER].some((h) => h.toLowerCase() === name.trim().toLowerCase())

/** The request as Test and Debug send it: asking for the flow being tested, whatever else would match. An unsaved flow has no id to ask for. */
export function askFor(request: TestRequest, flowId?: string): TestRequest {
  const headers = (request.headers ?? []).filter((h) => !isPickHeader(h.name))
  return { ...request, headers: flowId ? [...headers, { name: FLOW_ID_HEADER, value: flowId }] : headers }
}

const quote = (text: string) => `'${text.replace(/'/g, `'\\''`)}'`

/** A cURL command for the request, against the server this UI is served from. Postman and Insomnia can import it. */
export function toCurl(request: TestRequest, origin = window.location.origin): string {
  const query = new URLSearchParams((request.query ?? []).map((q) => [q.name, q.value])).toString()
  const path = request.path.startsWith('/') ? request.path : `/${request.path}`
  const url = origin + path + (query ? (path.includes('?') ? '&' : '?') + query : '')
  const lines = [`curl -X ${request.method} ${quote(url)}`]
  for (const header of request.headers ?? []) lines.push(`  -H ${quote(`${header.name}: ${header.value}`)}`)
  if (request.body) lines.push(`  --data-raw ${quote(request.body)}`)
  return lines.join(' \\\n')
}

/** Which fake value a JSON field gets, by its name. Names are compared without case, "_" or "-". */
const FAKE_FIELDS: [RegExp, string][] = [
  [/email/, '{{ fake.email }}'],
  [/^(firstname|givenname|forename)$/, '{{ fake.first_name }}'],
  [/^(lastname|surname|familyname)$/, '{{ fake.last_name }}'],
  [/^(name|fullname|displayname|customername|contactname)$/, '{{ fake.name }}'],
  [/^(username|login)$/, '{{ fake.username }}'],
  [/^(city|town)$/, '{{ fake.city }}'],
  [/^(postcode|postalcode|zip|zipcode)$/, '{{ fake.postcode }}'],
  [/^(street|address1|addressline1|line1|streetaddress)$/, '{{ fake.street }}'],
  [/^(subject|title|summary)$/, '{{ fake.sentence }}'],
  [/^(text|message|body|description|comment|note|notes|textcontent|textbody|htmlcontent)$/, '{{ fake.paragraph }}'],
  [/^(url|website|homepage|callbackurl|webhookurl)$/, '{{ fake.url }}'],
  [/^(uuid|guid|requestid|idempotencykey|reference)$/, '{{ fake.uuid }}'],
]

/** The fake data template for a field or element name, or null when the name isn't a well-known one. */
function fakeFor(name: string): string | null {
  const normal = name.toLowerCase().replace(/[_-]/g, '')
  return FAKE_FIELDS.find(([pattern]) => pattern.test(normal))?.[1] ?? null
}

/**
 * Swaps the text values of well-known JSON fields or XML elements (email, name, subject, city…) for fake data
 * templates, so each send gets new values. Numbers, codes and anything unrecognised are left alone. Returns null when
 * the body is neither JSON nor XML.
 */
export function fillWithFakeData(body: string): { body: string; changed: number } | null {
  if (looksLikeXml(body)) {
    // XML text is escaped, so a fake "O'Brien & Co" can't break the document.
    return fillXmlWithFakeData(body, (name) => fakeFor(name)?.replace(/ \}\}$/, ' | xml.escape }}') ?? null)
  }
  let parsed: unknown
  try {
    parsed = JSON.parse(body)
  } catch {
    return null
  }

  let changed = 0
  const visit = (node: unknown): unknown => {
    if (Array.isArray(node)) return node.map(visit)
    if (node && typeof node === 'object') {
      return Object.fromEntries(Object.entries(node as Record<string, unknown>).map(([key, value]) => {
        if (typeof value === 'string' && !value.includes('{{')) {
          const fake = fakeFor(key)
          if (fake) {
            changed++
            return [key, fake]
          }
        }
        return [key, visit(value)]
      }))
    }
    return node
  }
  const result = visit(parsed)
  return { body: JSON.stringify(result, null, 2), changed }
}

/** True when a request has nothing in it worth keeping. */
export function isEmptyExample(request: TestRequest | null | undefined): boolean {
  return !request || (!request.path && !request.body && (request.headers?.length ?? 0) === 0 && (request.query?.length ?? 0) === 0)
}
