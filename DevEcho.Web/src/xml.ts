// XML and SOAP helpers for the UI: envelopes to start from, content types, parsing XML into the same shape templates
// see (request.xml), and swapping well-known values for fake data.

export const SOAP11 = 'http://schemas.xmlsoap.org/soap/envelope/'
export const SOAP12 = 'http://www.w3.org/2003/05/soap-envelope'

export type SoapVersion = '1.1' | '1.2'

/** A SOAP request to start from: an Envelope whose Body holds one operation. */
export function soapEnvelope(version: SoapVersion, operation = 'Operation', namespace = 'urn:example'): string {
  const [prefix, ns] = version === '1.2' ? ['env', SOAP12] : ['soap', SOAP11]
  return `<?xml version="1.0" encoding="utf-8"?>
<${prefix}:Envelope xmlns:${prefix}="${ns}" xmlns:m="${namespace}">
  <${prefix}:Header />
  <${prefix}:Body>
    <m:${operation}>
      <m:Id>1</m:Id>
    </m:${operation}>
  </${prefix}:Body>
</${prefix}:Envelope>`
}

/** A SOAP response template: the operation's Response element, wrapped with soap.envelope so it matches the request's version. */
export const SOAP_RESPONSE_SNIPPET = `{{~ capture inner ~}}
<m:{{ request.soap.operation }}Response xmlns:m="{{ request.soap.namespace }}">
  <m:Result>{{ request.soap.body.Id | xml.escape }}</m:Result>
</m:{{ request.soap.operation }}Response>
{{~ end ~}}
{{ soap.envelope inner }}`

/** A SOAP fault template, in the request's SOAP version. Pair it with status 500. */
export const SOAP_FAULT_SNIPPET = `{{ soap.fault "Something went wrong" "client" }}`

/** The SOAP version of an envelope, or null when the text isn't one. */
export function soapVersionOf(text: string): SoapVersion | null {
  if (text.includes(SOAP12)) return '1.2'
  if (text.includes(SOAP11)) return '1.1'
  return null
}

/** Content-Type for an XML body: application/soap+xml for SOAP 1.2, text/xml otherwise (what SOAP 1.1 expects). */
export function xmlContentType(body: string): string {
  return soapVersionOf(body) === '1.2' ? 'application/soap+xml; charset=utf-8' : 'text/xml; charset=utf-8'
}

export function isXmlType(contentType: string | null | undefined): boolean {
  const type = (contentType ?? '').split(';')[0].trim().toLowerCase()
  return type.endsWith('/xml') || type.endsWith('+xml')
}

export function looksLikeXml(text: string): boolean {
  return /^\s*</.test(text)
}

/** Parses XML; returns the document, or the parser's complaint. */
export function parseXml(text: string): { document: Document | null; error: string | null } {
  if (!text.trim()) return { document: null, error: null }
  const document = new DOMParser().parseFromString(text, 'application/xml')
  const problem = document.getElementsByTagName('parsererror')[0]
  if (problem) return { document: null, error: (problem.textContent ?? 'Not valid XML').replace(/\s+/g, ' ').trim() }
  return { document, error: null }
}

export type XmlValue = string | XmlObject | XmlValue[]
export interface XmlObject { [key: string]: XmlValue }

/**
 * An element as the server shows it to templates: its text when it has only text, otherwise an object with
 * "@attribute" keys, child elements by local name (repeated ones as a list) and "#text" for its own text.
 */
export function elementValue(element: Element): XmlValue {
  const attributes = [...element.attributes].filter((a) => a.name !== 'xmlns' && !a.name.startsWith('xmlns:'))
  const children = [...element.children]
  if (!attributes.length && !children.length) return element.textContent ?? ''
  const result: XmlObject = {}
  for (const attribute of attributes) result[`@${attribute.localName}`] = attribute.value
  for (const child of children) {
    const name = child.localName
    const value = elementValue(child)
    if (name in result) {
      const existing = result[name]
      result[name] = Array.isArray(existing) ? [...existing, value] : [existing, value]
    } else {
      result[name] = value
    }
  }
  const text = [...element.childNodes].filter((n) => n.nodeType === Node.TEXT_NODE || n.nodeType === Node.CDATA_SECTION_NODE)
    .map((n) => n.textContent ?? '').join('').trim()
  if (text) result['#text'] = text
  return result
}

/** Element names compared without case, "_" or "-", like the JSON fake data matcher. */
export function fillXmlWithFakeData(body: string, pick: (name: string) => string | null): { body: string; changed: number } | null {
  const { document } = parseXml(body)
  if (!document) return null
  let changed = 0
  const visit = (element: Element) => {
    const children = [...element.children]
    if (!children.length) {
      const text = element.textContent ?? ''
      const fake = text.includes('{{') ? null : pick(element.localName)
      if (fake) {
        element.textContent = fake
        changed++
      }
      return
    }
    children.forEach(visit)
  }
  if (document.documentElement) visit(document.documentElement)
  const declaration = /^\s*<\?xml[^>]*\?>\s*/.exec(body)?.[0] ?? ''
  const serialized = new XMLSerializer().serializeToString(document).replace(/^<\?xml[^>]*\?>\s*/, '')
  return { body: declaration + serialized, changed }
}
