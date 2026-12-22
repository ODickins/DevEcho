/** Languages the code editor knows. Monaco highlights each; anything else shows as plain text. */
export type EditorLanguage =
  | 'json' | 'scriban' | 'scriban-xml' | 'scriban-text' | 'scriban-expression' | 'yaml' | 'plaintext' | 'xml' | 'html' | 'javascript' | 'css' | 'markdown' | 'graphql'

/** True for application/json, text/json and +json types such as application/problem+json. */
export function isJsonType(contentType: string | null | undefined): boolean {
  return /(^|[/+])json\b/i.test(contentType ?? '')
}

/** The Monaco language for a body of this content type. Unknown types fall back to plain text. */
export function languageForContentType(contentType: string | null | undefined): EditorLanguage {
  const type = (contentType ?? '').split(';')[0].trim().toLowerCase()
  if (!type) return 'plaintext'
  if (isJsonType(type)) return 'json'
  if (type.endsWith('/xml') || type.endsWith('+xml')) return 'xml'
  if (type === 'text/html' || type === 'application/xhtml+xml') return 'html'
  if (type.includes('yaml')) return 'yaml'
  if (type.includes('javascript') || type === 'text/ecmascript') return 'javascript'
  if (type === 'text/css') return 'css'
  if (type === 'text/markdown') return 'markdown'
  if (type === 'application/graphql') return 'graphql'
  return 'plaintext'
}

/**
 * The editor language for a body template. JSON bodies (or no content type, which keeps an earlier step's) get the
 * Scriban-in-JSON language with {{ }} suggestions, XML bodies Scriban-in-XML; other types get their own highlighting.
 * Plain text gets {{ }} highlighting and suggestions only. With no content type, a template that starts with "<" (a SOAP fault detail, say) is taken as XML.
 */
export function templateLanguage(contentType: string | null | undefined, text?: string): EditorLanguage {
  if (typeof contentType !== 'string' || !contentType.trim()) return text && looksLikeXmlTemplate(text) ? 'scriban-xml' : 'scriban'
  if (isJsonType(contentType)) return 'scriban'
  const language = languageForContentType(contentType)
  return language === 'xml' ? 'scriban-xml' : language === 'plaintext' ? 'scriban-text' : language
}

/** A template that writes XML: it starts with "<", or uses the SOAP / XML writers (soap.envelope, soap.fault, to_xml). */
export function looksLikeXmlTemplate(text: string): boolean {
  return /^\s*</.test(text) || /\b(soap\.(envelope|fault)|to_xml|xml\.to_xml)\b/.test(text)
}
