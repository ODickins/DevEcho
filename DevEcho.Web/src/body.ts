// Helpers for showing stored request/response bodies of any type.

export type BodyKind = 'empty' | 'json' | 'xml' | 'html' | 'text' | 'form' | 'multipart' | 'image' | 'binary'

export function base64ToBytes(base64: string | null): Uint8Array {
  if (!base64) return new Uint8Array()
  const binary = atob(base64)
  const bytes = new Uint8Array(binary.length)
  for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i)
  return bytes
}

export function bytesToBase64(bytes: Uint8Array): string {
  let binary = ''
  for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000))
  return btoa(binary)
}

/** Decodes UTF-8, or returns null when the bytes aren't valid UTF-8 text. */
export function tryDecodeUtf8(bytes: Uint8Array): string | null {
  try {
    const text = new TextDecoder('utf-8', { fatal: true }).decode(bytes)
    // Control characters other than whitespace suggest binary data.
    return /[\u0000-\u0008\u000E-\u001F]/.test(text) ? null : text
  } catch {
    return null
  }
}

export function decodeLossy(bytes: Uint8Array): string {
  return new TextDecoder('utf-8').decode(bytes)
}

export function mediaType(contentType: string | null | undefined): string {
  return (contentType ?? '').split(';')[0].trim().toLowerCase()
}

export function contentTypeParam(contentType: string | null | undefined, name: string): string | null {
  const match = new RegExp(`;\\s*${name}=("?)([^";]+)\\1`, 'i').exec(contentType ?? '')
  return match ? match[2] : null
}

/** Pictures a browser shows without running anything. SVG is left out: it can carry script. */
const RASTER_IMAGES = new Set(['image/png', 'image/jpeg', 'image/gif', 'image/webp', 'image/avif', 'image/bmp', 'image/x-icon', 'image/vnd.microsoft.icon'])

export function isRasterImage(type: string): boolean {
  return RASTER_IMAGES.has(type)
}

/**
 * Type for an object URL of captured bytes. Blob URLs share the admin UI's origin, so anything a browser could run
 * (HTML, SVG, XML) becomes plain bytes; pictures keep their type so they still show.
 */
export function blobType(type: string): string {
  return isRasterImage(type) || type === 'application/pdf' || type.startsWith('audio/') || type.startsWith('video/')
    ? type
    : 'application/octet-stream'
}

/** Picks how to show a body from its content type, falling back to sniffing the bytes. */
export function detectKind(contentType: string | null | undefined, bytes: Uint8Array): BodyKind {
  if (bytes.length === 0) return 'empty'
  const type = mediaType(contentType)
  if (type === 'application/json' || type.endsWith('+json')) return 'json'
  if (type === 'text/html' || type === 'application/xhtml+xml') return 'html'
  if (type === 'application/xml' || type === 'text/xml' || type.endsWith('+xml')) return 'xml'
  if (type === 'application/x-www-form-urlencoded') return 'form'
  if (type.startsWith('multipart/')) return 'multipart'
  if (isRasterImage(type)) return 'image'
  if (type.startsWith('text/') || type === 'application/javascript') return 'text'

  const text = tryDecodeUtf8(bytes)
  if (text === null) return 'binary'
  const trimmed = text.trim()
  if (/^[[{]/.test(trimmed)) {
    try { JSON.parse(trimmed); return 'json' } catch { /* not JSON */ }
  }
  if (/^<!doctype html|^<html/i.test(trimmed)) return 'html'
  if (trimmed.startsWith('<')) return 'xml'
  return 'text'
}

export function formatSize(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

/** Classic hex dump: offset, 16 bytes, ASCII. */
export function hexDump(bytes: Uint8Array, limit = 4096): string {
  const lines: string[] = []
  const end = Math.min(bytes.length, limit)
  for (let offset = 0; offset < end; offset += 16) {
    const row = bytes.subarray(offset, Math.min(offset + 16, end))
    const hex = [...row].map((b) => b.toString(16).padStart(2, '0')).join(' ').padEnd(47, ' ')
    const ascii = [...row].map((b) => (b >= 0x20 && b < 0x7f ? String.fromCharCode(b) : '.')).join('')
    lines.push(`${offset.toString(16).padStart(8, '0')}  ${hex}  ${ascii}`)
  }
  return lines.join('\n')
}

/** Indents XML/HTML one element per line, with an element's text on its line. Good enough for reading; not a full parser. */
export function prettyMarkup(text: string): string {
  const tokens = text.replace(/>\s*</g, '><').split(/(?=<)|(?<=>)/).filter((t) => t.trim() !== '')
  let depth = 0
  const out: string[] = []
  for (let i = 0; i < tokens.length; i++) {
    const token = tokens[i]
    // <a>text</a> stays on one line, so values read next to their element.
    const text = tokens[i + 1]
    const close = tokens[i + 2]
    if (/^<[^/!?]/.test(token) && !/\/>$/.test(token) && text !== undefined && !text.startsWith('<') && close !== undefined && /^<\//.test(close)) {
      out.push('  '.repeat(depth) + token.trim() + text.trim() + close.trim())
      i += 2
      continue
    }
    const isClose = /^<\//.test(token)
    const isSelfClosing = /\/>$/.test(token) || /^<(!|\?)/.test(token) || /^<(br|hr|img|input|meta|link)\b/i.test(token)
    const isOpen = /^<[^/!?]/.test(token) && !isSelfClosing
    if (isClose) depth = Math.max(0, depth - 1)
    out.push('  '.repeat(depth) + token.trim())
    if (isOpen) depth++
  }
  return out.join('\n')
}

export interface MultipartPart {
  name: string | null
  fileName: string | null
  contentType: string | null
  bytes: Uint8Array
}

function indexOf(haystack: Uint8Array, needle: Uint8Array, from = 0): number {
  outer: for (let i = from; i <= haystack.length - needle.length; i++) {
    for (let j = 0; j < needle.length; j++) if (haystack[i + j] !== needle[j]) continue outer
    return i
  }
  return -1
}

/** Splits a multipart body into its parts (fields and files). */
export function parseMultipart(bytes: Uint8Array, boundary: string): MultipartPart[] {
  const encoder = new TextEncoder()
  const delimiter = encoder.encode(`--${boundary}`)
  const headerEnd = encoder.encode('\r\n\r\n')
  const parts: MultipartPart[] = []
  let start = indexOf(bytes, delimiter)
  while (start >= 0) {
    const afterDelimiter = start + delimiter.length
    if (bytes[afterDelimiter] === 0x2d && bytes[afterDelimiter + 1] === 0x2d) break // closing "--"
    const next = indexOf(bytes, delimiter, afterDelimiter)
    const partBytes = bytes.subarray(afterDelimiter + 2, next < 0 ? bytes.length : next - 2) // skip CRLFs
    const split = indexOf(partBytes, headerEnd)
    if (split >= 0) {
      const headers = decodeLossy(partBytes.subarray(0, split))
      const disposition = /content-disposition:([^\r\n]*)/i.exec(headers)?.[1] ?? ''
      parts.push({
        name: /\bname="([^"]*)"/i.exec(disposition)?.[1] ?? null,
        fileName: /\bfilename="([^"]*)"/i.exec(disposition)?.[1] ?? null,
        contentType: /content-type:\s*([^\r\n]*)/i.exec(headers)?.[1]?.trim() ?? null,
        bytes: partBytes.subarray(split + 4),
      })
    }
    start = next
  }
  return parts
}
