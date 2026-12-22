// Builds a mock flow from a recorded exchange: same method and path, answering with the status, content type and body we saw.
import { base64ToBytes, tryDecodeUtf8 } from '../body'
import { HTTP_METHODS, RESPONSE_SETUP, type FlowInput } from '../api'
import type { TrafficDetail } from './trafficApi'

/** Why a session can't become a flow, or null when it can. */
export function flowProblem(detail: TrafficDetail): string | null {
  if (detail.kind === 'tunnel' || !detail.method || detail.method === 'CONNECT') return 'We only saw an encrypted tunnel, so there is no request to copy. Turn decryption on and send it again.'
  if (detail.statusCode === null) return 'There was no response to copy.'
  if (!(HTTP_METHODS as readonly string[]).includes(detail.method.toUpperCase())) return `Flows can't match ${detail.method} requests.`
  return null
}

/** Makes text render exactly as recorded: a Scriban raw block when it holds template syntax, or a string literal when even that would break. */
export function literal(text: string): string {
  if (!text.includes('{{') && !text.includes('}}') && !text.includes('{%{')) return text
  if (!text.includes('}%}')) return `{%{${text}}%}`
  return `{{ "${text.replace(/[\\"\n\r\t]/g, (c) => ({ '\\': '\\\\', '"': '\\"', '\n': '\\n', '\r': '\\r', '\t': '\\t' })[c]!)}" }}`
}

export function flowFromSession(detail: TrafficDetail): { flow: FlowInput; note: string | null } {
  let path = '/'
  try {
    path = new URL(detail.url ?? '/', 'http://x').pathname || '/'
  } catch {
    // Keep "/".
  }

  const status = detail.statusCode !== null && detail.statusCode >= 200 && detail.statusCode <= 599 ? detail.statusCode : 200
  const contentType = detail.responseBody.contentType
  const bytes = base64ToBytes(detail.responseBody.data)
  const text = bytes.length > 0 ? tryDecodeUtf8(bytes) : ''
  let note: string | null = null
  if (detail.responseBody.truncated) note = 'The response body was cut short when we recorded it, so the flow has no body yet.'
  else if (text === null) note = "The response body isn't text, so the flow has no body yet. A File download step can send it."

  const processors: FlowInput['branches'][number]['processors'] = [{
    type: RESPONSE_SETUP,
    enabled: true,
    settings: { statusCode: status, headers: contentType ? [{ name: 'Content-Type', value: literal(contentType) }] : [] }, // header values are templates too
  }]
  if (!note && text) {
    processors.push({ type: 'scriban-body', enabled: true, settings: { template: literal(text), contentType: '' } })
  }

  const name = `${detail.method} ${detail.host}${path}`
  return {
    note,
    flow: {
      name: name.length > 120 ? name.slice(0, 119) + '…' : name,
      // Without the query: it can hold keys, and the description travels with the flow when it's exported.
      description: `Made from a recorded call to ${detail.host}${path} on ${new Date(detail.startedAt).toLocaleString()}.`,
      method: detail.method!.toUpperCase(),
      pathTemplate: path.replace(/[{}]/g, '$&$&'), // Braces are route values in a template.
      priority: 0,
      enabled: true,
      branches: [{ name: 'Catch-all', enabled: true, isCatchAll: true, conditions: [], processors }],
    },
  }
}
