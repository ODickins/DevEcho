// Start from example XML: the example is read into the same shape templates see (request.xml), so the field
// matching of "Start from example JSON" works unchanged; the template is then written back as XML.

import { elementValue, parseXml, type XmlValue } from '../../xml'
import { itemName, kindOf, pathInScope, type ExampleField, type Json, type OpenLoop, type Source } from './helperModel'

/** The example as { RootName: value }, or the parser's complaint. */
export function parseXmlExample(text: string): { example: Json | null; document: Document | null; declaration: string; error: string | null } {
  const { document, error } = parseXml(text)
  const root = document?.documentElement
  if (!document || !root) return { example: null, document: null, declaration: '', error }
  const example = { [root.localName]: elementValue(root) as XmlValue } as unknown as Json
  return { example, document, declaration: /^\s*<\?xml[^>]*\?>/.exec(text)?.[0].trim() ?? '', error: null }
}

const escapeText = (text: string) => text.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
const escapeAttribute = (text: string) => escapeText(text).replace(/"/g, '&quot;')

/**
 * Writes the template for an XML example. Each element and attribute is keyed like exampleFields keys the parsed
 * example (Root.Child, Root.Child.@id, Root.List[].Name), so a field's source decides whether it becomes
 * {{ path | xml.escape }}, a loop, a whole object written with to_xml, or the example's own text.
 */
export function generateXmlTemplate(document: Document, declaration: string, fields: ExampleField[], sources: Record<string, Source>): string {
  const byKey = new Map(fields.map((f) => [f.key, f]))
  const loops: OpenLoop[] = []
  const sourceOf = (key: string): Source | undefined => (byKey.has(key) ? sources[key] ?? { kind: 'fixed' } : undefined)

  const value = (key: string, fallback: string, escape: (text: string) => string): string => {
    const source = sourceOf(key)
    if (source?.kind === 'path') return `{{ ${pathInScope(source.path, loops)} | xml.escape }}`
    if (source?.kind === 'null') return ''
    return escape(fallback)
  }

  const attributes = (element: Element, key: string): string =>
    [...element.attributes].map((a) => {
      const isNamespace = a.name === 'xmlns' || a.name.startsWith('xmlns:')
      const text = isNamespace ? escapeAttribute(a.value) : value(`${key}.@${a.localName}`, a.value, escapeAttribute)
      return ` ${a.name}="${text}"`
    }).join('')

  const write = (element: Element, key: string, indent: string): string => {
    const source = sourceOf(key)
    const children = [...element.children]
    const open = `<${element.tagName}${attributes(element, key)}`

    // A whole element matched to an object in the state is written from it.
    if (source?.kind === 'path' && children.length && kindOf(byKey.get(key)?.example) === 'object') {
      return `${indent}{{ to_xml ${pathInScope(source.path, loops)} ${JSON.stringify(element.localName)} }}`
    }

    if (!children.length) {
      const hasAttributes = [...element.attributes].some((a) => a.name !== 'xmlns' && !a.name.startsWith('xmlns:'))
      const text = element.textContent ?? ''
      const inner = value(hasAttributes ? `${key}.#text` : key, text, escapeText)
      return inner === '' ? `${indent}${open} />` : `${indent}${open}>${inner}</${element.tagName}>`
    }

    const lines: string[] = [`${indent}${open}>`]
    const counts = new Map<string, number>()
    for (const child of children) counts.set(child.localName, (counts.get(child.localName) ?? 0) + 1)
    const done = new Set<string>()
    for (const child of children) {
      const name = child.localName
      const childKey = `${key}.${name}`
      if ((counts.get(name) ?? 0) < 2) {
        lines.push(write(child, childKey, indent + '  '))
        continue
      }
      // Repeated elements are a list: a loop when it's matched to a list, otherwise the example's elements as they are.
      const list = sourceOf(childKey)
      if (list?.kind === 'path') {
        if (done.has(name)) continue
        done.add(name)
        const variable = itemName(list.path, loops.map((l) => l.variable))
        const path = pathInScope(list.path, loops)
        loops.push({ variable, list: list.path })
        const item = child.children.length || [...child.attributes].length
          ? write(child, `${childKey}[]`, indent + '  ')
          : `${indent}  <${child.tagName}>{{ ${variable} | xml.escape }}</${child.tagName}>`
        loops.pop()
        lines.push(`${indent}  {{~ for ${variable} in ${path} ~}}`, item, `${indent}  {{~ end ~}}`)
      } else {
        lines.push(`${indent}  ${new XMLSerializer().serializeToString(child).replace(/ xmlns(:\w+)?="[^"]*"/g, '')}`)
      }
    }
    lines.push(`${indent}</${element.tagName}>`)
    return lines.join('\n')
  }

  const root = document.documentElement
  const body = write(root, root.localName, '')
  return declaration ? `${declaration}\n${body}` : body
}
