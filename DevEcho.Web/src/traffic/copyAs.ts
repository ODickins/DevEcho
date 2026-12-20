// Turns a recorded request into a command to run it again: cURL (bash/zsh) and PowerShell.
// Everything in a recorded request came from whoever sent it, so every value is quoted, and anything that can't be
// quoted safely (a method or header name with odd characters) is left out rather than pasted into a shell.
import { base64ToBytes, tryDecodeUtf8 } from '../body'
import type { TrafficDetail } from './trafficApi'

/** Headers the tools set themselves, or that only make sense on the original connection. */
const SKIP = new Set(['host', 'content-length', 'connection', 'proxy-connection', 'proxy-authorization', 'keep-alive', 'transfer-encoding', 'expect', 'te', 'upgrade'])

function bodyText(detail: TrafficDetail): { text: string | null; binary: boolean } {
  const bytes = base64ToBytes(detail.requestBody.data)
  if (bytes.length === 0) return { text: null, binary: false }
  const text = tryDecodeUtf8(bytes)
  return text === null ? { text: null, binary: true } : { text, binary: false }
}

/** POSIX shell single quotes: nothing inside is special except the quote itself. */
const sh = (value: string) => `'${value.replace(/'/g, `'\\''`)}'`
/** PowerShell single quotes. PowerShell also treats the curly quotes U+2018 to U+201B as quotes, so double those too. */
const ps = (value: string) => `'${value.replace(/['\u2018-\u201B]/g, '$&$&')}'`

/** An HTTP token (RFC 9110): what a method or header name may contain. */
const TOKEN = /^[!#$%&'*+\-.^_`|~0-9A-Za-z]+$/
const STANDARD_METHODS = new Set(['GET', 'HEAD', 'POST', 'PUT', 'DELETE', 'OPTIONS', 'PATCH', 'TRACE'])

/** The method, or null when it isn't a plain token (it is quoted anyway, but a broken method is a sign of tampering). */
function safeMethod(detail: TrafficDetail): string | null {
  const method = detail.method ?? 'GET'
  return TOKEN.test(method) ? method : null
}

function safeHeaders(detail: TrafficDetail) {
  return detail.requestHeaders.filter((h) => TOKEN.test(h.name) && !SKIP.has(h.name.toLowerCase()))
}

export function asCurl(detail: TrafficDetail): string {
  const lines = [`curl --url ${sh(detail.url ?? '')}`]
  const method = safeMethod(detail)
  if (method === null) lines.push(`# the recorded method isn't a valid HTTP method, so it was left out`)
  else if (method !== 'GET') lines.push(`-X ${sh(method)}`)
  let compressed = false
  for (const h of safeHeaders(detail)) {
    const name = h.name.toLowerCase()
    if (name === 'accept-encoding') {
      compressed = true
      continue
    }
    lines.push(`-H ${sh(`${h.name}: ${h.value}`)}`)
  }
  if (compressed) lines.push('--compressed')
  const body = bodyText(detail)
  // --data-raw, not --data-binary: a body starting with @ would make curl upload a local file instead.
  if (body.text !== null) lines.push(`--data-raw ${sh(body.text)}`)
  if (body.binary) lines.push('--data-binary @request-body.bin  # download the request body first')
  return lines.join(' \\\n  ')
}

export function asPowerShell(detail: TrafficDetail): string {
  const headers = safeHeaders(detail).filter((h) => h.name.toLowerCase() !== 'content-type')
  const contentType = detail.requestHeaders.find((h) => h.name.toLowerCase() === 'content-type')?.value
  const out: string[] = []
  if (headers.length > 0) {
    out.push('$headers = @{')
    for (const h of headers) out.push(`    ${ps(h.name)} = ${ps(h.value)}`)
    out.push('}')
  }
  const method = safeMethod(detail) ?? 'GET'
  const args = [`-Uri ${ps(detail.url ?? '')}`,
    STANDARD_METHODS.has(method.toUpperCase()) ? `-Method ${ps(method)}` : `-CustomMethod ${ps(method)}`]
  if (headers.length > 0) args.push('-Headers $headers')
  if (contentType) args.push(`-ContentType ${ps(contentType)}`)
  const body = bodyText(detail)
  if (body.text !== null) args.push(`-Body ${ps(body.text)}`)
  if (body.binary) args.push(`-InFile '.\\request-body.bin'`)
  out.push(`Invoke-WebRequest ${args.join(' `\n    ')}`)
  return out.join('\n')
}
