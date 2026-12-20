/** Languages the code editor knows. Monaco highlights each; anything else shows as plain text. */
export type EditorLanguage =
  | 'json' | 'scriban' | 'yaml' | 'plaintext' | 'xml' | 'html' | 'javascript' | 'css' | 'markdown' | 'graphql'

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
 * Scriban-in-JSON language with {{ }} suggestions; other types get their own highlighting.
 */
export function templateLanguage(contentType: string | null | undefined): EditorLanguage {
  if (typeof contentType !== 'string' || !contentType.trim() || isJsonType(contentType)) return 'scriban'
  return languageForContentType(contentType)
}
