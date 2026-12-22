// The template helper's logic, kept apart from the dialog: the state tree, paths, snippets and
// "Start from example JSON" (matching an example's fields to the state and writing the template).

import type { TemplateFunction } from '../../api'

export type Json = null | boolean | number | string | Json[] | { [key: string]: Json }

export type ValueKind = 'object' | 'list' | 'text' | 'number' | 'boolean' | 'empty'

export function kindOf(value: unknown): ValueKind {
  if (value === null || value === undefined) return 'empty'
  if (Array.isArray(value)) return 'list'
  if (typeof value === 'object') return 'object'
  if (typeof value === 'number') return 'number'
  if (typeof value === 'boolean') return 'boolean'
  return 'text'
}

/** One step of a path: a member name, or a list index. */
export type Segment = string | number

const IDENTIFIER = /^[A-Za-z_][A-Za-z0-9_]*$/

/** Writes a path the way Scriban reads it: a.b, a["content-type"], a[0]. */
export function formatPath(segments: Segment[]): string {
  return segments.map((s, i) => {
    if (typeof s === 'number') return `[${s}]`
    if (IDENTIFIER.test(s)) return i === 0 ? s : `.${s}`
    return `[${JSON.stringify(s)}]`
  }).join('')
}

export interface TreeNode {
  /** Shown in the tree: the member name, or "each item" for a list's first item. */
  label: string
  path: string
  segments: Segment[]
  kind: ValueKind
  /** A short look at the sample value, e.g. "A-1042", 3 items. */
  preview: string
  children: TreeNode[]
  /** The step that set it (top-level vars only). */
  source?: string
  /** For lists: how many items the sample has. */
  count?: number
}

/** The order the tree shows the top-level names in. */
const ROOT_ORDER = ['request', 'vars', 'store', 'response', 'previous', 'steps', 'flow', 'branch']

/** Most members of one object the tree shows. */
const MAX_CHILDREN = 200

function preview(value: unknown): string {
  switch (kindOf(value)) {
    case 'empty': return 'null'
    case 'list': return `${(value as unknown[]).length} item${(value as unknown[]).length === 1 ? '' : 's'}`
    case 'object': return `{${Object.keys(value as object).length}}`
    case 'text': {
      const text = value as string
      return JSON.stringify(text.length > 40 ? `${text.slice(0, 40)}…` : text)
    }
    default: return String(value)
  }
}

function buildNode(label: string, segments: Segment[], value: unknown, depth: number): TreeNode {
  const kind = kindOf(value)
  const node: TreeNode = { label, path: formatPath(segments), segments, kind, preview: preview(value), children: [] }
  if (depth > 8) return node
  if (kind === 'object') {
    node.children = Object.entries(value as Record<string, unknown>).slice(0, MAX_CHILDREN)
      .map(([key, child]) => buildNode(key, [...segments, key], child, depth + 1))
  } else if (kind === 'list') {
    const list = value as unknown[]
    node.count = list.length
    if (list.length > 0) node.children = [buildNode('each item', [...segments, 0], list[0], depth + 1)]
  }
  return node
}

/** Turns the state the server returned into the tree on the left of the helper. */
export function buildTree(state: Record<string, unknown>, sources: Record<string, string>): TreeNode[] {
  const names = Object.keys(state).sort((a, b) => rank(a) - rank(b))
  return names.map((name) => {
    const node = buildNode(name, [name], state[name], 0)
    if (name === 'vars') {
      for (const child of node.children) {
        const source = Object.entries(sources).find(([key]) => key.toLowerCase() === child.label.toLowerCase())?.[1]
        if (source) child.source = source
      }
    }
    return node
  })
}

function rank(name: string) {
  const i = ROOT_ORDER.indexOf(name)
  return i < 0 ? ROOT_ORDER.length : i
}

/** Every node in the tree, depth first. */
export function flatten(nodes: TreeNode[]): TreeNode[] {
  return nodes.flatMap((n) => [n, ...flatten(n.children)])
}

/** Keeps nodes whose path contains the search, with their parents so they stay in place. */
export function filterTree(nodes: TreeNode[], search: string): TreeNode[] {
  const term = search.trim().toLowerCase()
  if (!term) return nodes
  return nodes.flatMap((n) => {
    if (n.path.toLowerCase().includes(term)) return [n]
    const children = filterTree(n.children, term)
    return children.length ? [{ ...n, children }] : []
  })
}

// ---------------------------------------------------------------------------------------------
// Where the cursor is: inside {{ }}, and inside which loops.

/** True when the text before the cursor has an open {{ with no }} after it. */
export function insideTemplate(before: string): boolean {
  return before.lastIndexOf('{{') > before.lastIndexOf('}}')
}

export interface OpenLoop {
  variable: string
  list: string
}

const BLOCK = /\{\{[-~]?\s*(?:for\s+([A-Za-z_]\w*)\s+in\s+(.+?)|(if|while|case|capture|func|with|end)\b.*?)\s*[-~]?\}\}/gs

/** The loops still open at the cursor, outermost first, e.g. [{ variable: 'item', list: 'vars.items' }]. */
export function openLoops(before: string): OpenLoop[] {
  const stack: (OpenLoop | null)[] = []
  for (const match of before.matchAll(BLOCK)) {
    if (match[3] === 'end') stack.pop()
    else if (match[1]) stack.push({ variable: match[1], list: match[2].trim().replace(/\s+(limit|offset|reversed)\b.*$/, '') })
    else stack.push(null)
  }
  return stack.filter((l): l is OpenLoop => l !== null)
}

/**
 * Inside "for item in vars.items", the first item's path vars.items[0].name is written item.name.
 * The innermost loop that fits wins.
 */
export function pathInScope(path: string, loops: OpenLoop[]): string {
  for (const loop of [...loops].reverse()) {
    const prefix = `${loop.list}[0]`
    if (path === prefix) return loop.variable
    if (path.startsWith(prefix + '.') || path.startsWith(prefix + '[')) return loop.variable + path.slice(prefix.length)
  }
  return path
}

/**
 * The kind of text a template writes. JSON values go through to_json, XML values through xml.escape (so &, < and
 * quotes can't break the document), anything else is written as it is. An expression (Set variables) has no braces,
 * so values go in as bare paths. true / false still mean JSON / text.
 */
export type BodyFormat = 'json' | 'xml' | 'text' | 'expression'

export function bodyFormat(format: BodyFormat | boolean): BodyFormat {
  return format === true ? 'json' : format === false ? 'text' : format
}

/** A value written for the body's format. */
function written(path: string, format: BodyFormat): string {
  return format === 'json' ? `{{ to_json ${path} }}`
    : format === 'xml' ? `{{ ${path} | xml.escape }}`
    : format === 'expression' ? path
    : `{{ ${path} }}`
}

/**
 * True when the cursor is inside a JSON string, e.g. "email": "|". A value written there must not go through to_json,
 * which would add a second pair of quotes. Text inside {{ }} isn't counted.
 */
export function insideJsonString(before: string): boolean {
  let inString = false
  for (let i = 0; i < before.length; i++) {
    if (before.startsWith('{{', i)) {
      const end = before.indexOf('}}', i + 2)
      if (end < 0) return inString
      i = end + 1
    } else if (inString && before[i] === '\\') i++
    else if (before[i] === '"') inString = !inString
  }
  return inString
}

/** The format for something inserted at the cursor: a JSON body's own strings take plain text. */
export function formatAt(before: string, format: BodyFormat): BodyFormat {
  return format === 'json' && insideJsonString(before) ? 'text' : format
}

/** What clicking a tree path inserts: the bare path inside {{ }}, a value written for the body's format outside. */
export function insertionFor(path: string, before: string, format: BodyFormat | boolean = 'json'): string {
  const scoped = pathInScope(path, openLoops(before))
  const kind = bodyFormat(format)
  return kind === 'expression' || insideTemplate(before) ? scoped : written(scoped, formatAt(before, kind))
}

/** A safe XML element name for a field or variable name. */
export function xmlName(name: string): string {
  const cleaned = name.replace(/^[@#]/, '').replace(/[^\w.-]/g, '_')
  return /^[A-Za-z_]/.test(cleaned) ? cleaned : `_${cleaned}`
}

// ---------------------------------------------------------------------------------------------
// Snippets. For JSON bodies values are written with to_json, so text is quoted and escaped and the
// output stays valid JSON; loops put commas between items with for.last. For other bodies (text,
// XML, CSV...) values are written as they are and a loop writes one line per item.

/** A name for a loop's item: "items" → "item", "people" → "person", otherwise "item". */
export function itemName(listPath: string, taken: string[] = []): string {
  const last = /([A-Za-z_]\w*)(?:\[[^\]]*\])?$/.exec(listPath)?.[1] ?? ''
  let name = last === 'people' ? 'person'
    : /ies$/.test(last) ? last.replace(/ies$/, 'y')
    : /[^s]s$/.test(last) ? last.slice(0, -1)
    : 'item'
  if (!IDENTIFIER.test(name) || ['for', 'in', 'end', 'if', 'else'].includes(name)) name = 'item'
  let candidate = name
  for (let i = 2; taken.includes(candidate); i++) candidate = `${name}${i}`
  return candidate
}

function indent(text: string, by: string): string {
  return text.split('\n').map((line) => (line ? by + line : line)).join('\n')
}

/** A JSON array built from a list. With fields, each item becomes an object of those fields; otherwise the item itself. */
export function loopSnippet(listPath: string, variable: string, fields: string[], format: BodyFormat | boolean = 'json'): string {
  const kind = bodyFormat(format)
  if (kind === 'xml') {
    const element = xmlName(variable.charAt(0).toUpperCase() + variable.slice(1))
    const inner = fields.length
      ? `<${element}>\n${fields.map((f) => `  <${xmlName(f)}>{{ ${formatPath([variable, f])} | xml.escape }}</${xmlName(f)}>`).join('\n')}\n</${element}>`
      : `<${element}>{{ ${variable} | xml.escape }}</${element}>`
    return `{{~ for ${variable} in ${listPath} ~}}\n${inner}\n{{~ end ~}}`
  }
  if (kind === 'text') {
    const line = fields.length ? fields.map((f) => `{{ ${formatPath([variable, f])} }}`).join(' ') : `{{ ${variable} }}`
    return `{{~ for ${variable} in ${listPath} ~}}\n${line}\n{{~ end ~}}`
  }
  const body = fields.length
    ? `{\n${fields.map((f) => `  ${JSON.stringify(f)}: {{ to_json ${formatPath([variable, f])} }}`).join(',\n')}\n}`
    : `{{ to_json ${variable} }}`
  return `[\n  {{~ for ${variable} in ${listPath} ~}}\n${indent(body, '  ')}{{ if !for.last }},{{ end }}\n  {{~ end ~}}\n]`
}

export type ConditionTest =
  | 'hasValue' | 'isEmpty' | 'isTrue' | 'isFalse' | 'equals' | 'notEquals' | 'contains' | 'startsWith' | 'endsWith'
  | 'greater' | 'less' | 'atLeast' | 'atMost' | 'hasItems' | 'noItems' | 'countEquals' | 'countGreater' | 'countLess'
  | 'listContains' | 'hasKey'

export interface ConditionTestOption {
  value: ConditionTest
  label: string
  /** What the test compares against, e.g. "Number of items". Absent when the test needs nothing typed. */
  input?: { label: string; placeholder: string; numeric?: boolean }
}

const VALUE = { label: 'Value', placeholder: 'Value' }
const NUMBER = { label: 'Number', placeholder: '10', numeric: true }
const COUNT = { label: 'Number of items', placeholder: '10', numeric: true }

/** The tests that make sense for each kind of value, so a list offers counts rather than "greater than". */
const TESTS: Record<ValueKind, ConditionTestOption[]> = {
  list: [
    { value: 'hasItems', label: 'has items' },
    { value: 'noItems', label: 'is missing or empty' },
    { value: 'countEquals', label: 'has exactly … items', input: COUNT },
    { value: 'countGreater', label: 'has more than … items', input: COUNT },
    { value: 'countLess', label: 'has fewer than … items', input: COUNT },
    { value: 'listContains', label: 'contains the value', input: VALUE },
  ],
  number: [
    { value: 'equals', label: 'equals', input: NUMBER },
    { value: 'notEquals', label: "doesn't equal", input: NUMBER },
    { value: 'greater', label: 'is greater than', input: NUMBER },
    { value: 'atLeast', label: 'is at least', input: NUMBER },
    { value: 'less', label: 'is less than', input: NUMBER },
    { value: 'atMost', label: 'is at most', input: NUMBER },
    { value: 'hasValue', label: 'has a value' },
    { value: 'isEmpty', label: 'is missing' },
  ],
  text: [
    { value: 'equals', label: 'equals', input: VALUE },
    { value: 'notEquals', label: "doesn't equal", input: VALUE },
    { value: 'contains', label: 'contains', input: VALUE },
    { value: 'startsWith', label: 'starts with', input: VALUE },
    { value: 'endsWith', label: 'ends with', input: VALUE },
    { value: 'hasValue', label: 'has a value' },
    { value: 'isEmpty', label: 'is missing or empty' },
  ],
  boolean: [
    { value: 'isTrue', label: 'is true' },
    { value: 'isFalse', label: 'is false' },
    { value: 'isEmpty', label: 'is missing' },
  ],
  object: [
    { value: 'hasValue', label: 'has a value' },
    { value: 'isEmpty', label: 'is missing' },
    { value: 'hasKey', label: 'has the field', input: { label: 'Field', placeholder: 'key' } },
  ],
  // No value in the sample, so we can't tell its type: offer the tests that work on anything.
  empty: [
    { value: 'hasValue', label: 'has a value' },
    { value: 'isEmpty', label: 'is missing or empty' },
    { value: 'equals', label: 'equals', input: VALUE },
    { value: 'notEquals', label: "doesn't equal", input: VALUE },
  ],
}

export function testsFor(kind: ValueKind): ConditionTestOption[] {
  return TESTS[kind]
}

/** Writes a value typed in a form as a Scriban literal: numbers, true/false and null stay as they are, the rest is quoted. */
export function literal(text: string): string {
  const trimmed = text.trim()
  if (/^-?\d+(\.\d+)?$/.test(trimmed) || ['true', 'false', 'null'].includes(trimmed)) return trimmed
  return JSON.stringify(text)
}

/** A typed number, or 0 when it isn't one (the button stays off until something is typed). */
function number(text: string): string {
  const trimmed = text.trim()
  return /^-?\d+(\.\d+)?$/.test(trimmed) ? trimmed : '0'
}

/**
 * The Scriban condition for a test. kind is the value's kind in the sample: text is always compared as text (so "10"
 * stays a string), numbers as numbers, and lists are counted with array.size.
 */
export function conditionExpression(path: string, test: ConditionTest, value: string, kind: ValueKind = 'empty'): string {
  const lit = kind === 'text' ? JSON.stringify(value) : kind === 'number' ? number(value) : literal(value)
  const blankable = kind === 'text' || kind === 'empty'
  const size = `(array.size ${path})`
  switch (test) {
    case 'hasValue': return blankable ? `${path} != null && ${path} != ""` : `${path} != null`
    case 'isEmpty': return blankable ? `${path} == null || ${path} == ""` : `${path} == null`
    case 'isTrue': return `${path} == true`
    case 'isFalse': return `${path} == false`
    case 'equals': return `${path} == ${lit}`
    case 'notEquals': return `${path} != ${lit}`
    case 'contains': return `${path} | string.contains ${lit}`
    case 'startsWith': return `${path} | string.starts_with ${lit}`
    case 'endsWith': return `${path} | string.ends_with ${lit}`
    case 'greater': return `${path} > ${lit}`
    case 'less': return `${path} < ${lit}`
    case 'atLeast': return `${path} >= ${lit}`
    case 'atMost': return `${path} <= ${lit}`
    case 'hasItems': return `${size} > 0`
    case 'noItems': return `${size} == 0`
    case 'countEquals': return `${size} == ${number(value)}`
    case 'countGreater': return `${size} > ${number(value)}`
    case 'countLess': return `${size} < ${number(value)}`
    case 'listContains': {
      // array.contains compares .NET types exactly (2 isn't 2.0), so numbers and true/false compare with == per item.
      const item = literal(value)
      return item.startsWith('"') ? `array.contains ${path} ${item}` : `${path} | array.any @(do; ret $0 == ${item}; end)`
    }
    case 'hasKey': return `object.has_key ${path} ${JSON.stringify(value.trim())}`
  }
}

/** if / else as a snippet: tab moves from the "then" text to the "else" text. */
export function ifSnippet(expression: string, withElse: boolean, format: BodyFormat | boolean = 'json'): string {
  if (bodyFormat(format) !== 'json') {
    return withElse
      ? `{{ if ${expression} }}\${1:yes}{{ else }}\${2:no}{{ end }}`
      : `{{ if ${expression} }}\${1:yes}{{ end }}`
  }
  return withElse
    ? `{{ if ${expression} }}\${1:"yes"}{{ else }}\${2:"no"}{{ end }}`
    : `{{ if ${expression} }}\${1:"yes"}{{ end }}`
}

export function valueSnippet(path: string, format: BodyFormat | boolean = 'json'): string {
  return written(path, bodyFormat(format))
}

export function defaultSnippet(path: string, fallback: string, format: BodyFormat | boolean = 'json'): string {
  const kind = bodyFormat(format)
  return kind === 'json' ? `{{ to_json (${path} ?? ${literal(fallback)}) }}`
    : kind === 'xml' ? `{{ (${path} ?? ${literal(fallback)}) | xml.escape }}`
    : kind === 'expression' ? `${path} ?? ${literal(fallback)}`
    : `{{ ${path} ?? ${literal(fallback)} }}`
}

export function snake(text: string): string {
  return text.replace(/([a-z0-9])([A-Z])/g, '$1_$2').toLowerCase()
}

/** A fake value from the Fake data catalogue key, e.g. "person.fullName" → {{ to_json fake.person.full_name }}. */
export function fakeSnippet(kind: string, format: BodyFormat | boolean = 'json'): string {
  return written(fakePath(kind), bodyFormat(format))
}

/** The template name of a Fake data catalogue key: "phone.phoneNumber" → fake.phone.phone_number. */
export function fakePath(kind: string): string {
  const [group, item] = kind.split('.')
  return `fake.${group}.${snake(item ?? '')}`
}

/** A fake value for the cursor: the bare name inside {{ }}, a whole {{ }} outside. */
export function fakeInsertion(kind: string, before: string, format: BodyFormat): string {
  return format === 'expression' || insideTemplate(before) ? fakePath(kind) : fakeSnippet(kind, formatAt(before, format))
}

/** Functions whose output is already JSON or markup (or nothing), so it isn't quoted or escaped again. */
const WRITES_ITSELF = /^(to_json|object\.to_json|to_xml|store\.set|xml\.(escape|cdata|to_xml|pretty)|soap\.(envelope|fault)|html\.escape)$/

/** Names Scriban reads as part of the language, so a placeholder can't use them. */
const KEYWORDS = new Set(['func', 'end', 'if', 'else', 'for', 'break', 'continue', 'in', 'while', 'capture', 'readonly', 'import', 'with', 'wrap',
  'include', 'ret', 'case', 'when', 'this', 'empty', 'tablerow', 'do'])

/** An argument as a tab stop, in the shape its type is written in. */
function argument(fn: TemplateFunction, parameter: TemplateFunction['parameters'][number], stop: number): string {
  // The maths functions take any kind of number, so their arguments have no type of their own.
  if (fn.name.startsWith('math.') && parameter.type !== 'text' && parameter.type !== 'boolean') return `\${${stop}:1}`
  switch (parameter.type) {
    case 'text': return `"\${${stop}:${parameter.name}}"`
    case 'number': return `\${${stop}:1}`
    case 'boolean': return `\${${stop}:true}`
    default: return `\${${stop}:${KEYWORDS.has(parameter.name) ? `${parameter.name}_value` : parameter.name}}`
  }
}

/**
 * A function as a snippet for the cursor. After a value inside {{ }} it becomes " | function"; on its own it comes with
 * a placeholder for the value. Required arguments are tab stops. Outside {{ }} the braces, and to_json or xml.escape
 * when the body needs them, are written too.
 */
export function functionSnippet(fn: TemplateFunction, before: string, format: BodyFormat): string {
  const inside = format === 'expression' || insideTemplate(before)
  const typed = inside
    ? (format === 'expression' ? before : before.slice(before.lastIndexOf('{{') + 2).replace(/^[-~]/, ''))
    : ''
  // Something to pipe from: a value, not an operator, an opening bracket or a keyword still waiting for one.
  const afterValue = typed.trim() !== '' && !/([|(,=<>!+*/%&?:;[-]|\b(if|else if|in|ret|when|case|for|while|do))\s*$/.test(typed)
  const afterPipe = /\|\s*$/.test(typed)
  const space = typed !== '' && !/\s$/.test(typed) ? ' ' : ''

  let stop = 1
  const required = fn.parameters.filter((p) => p.required)
  const lead = fn.piped && !afterValue && !afterPipe ? `\${${stop++}:value} | ` : ''
  const rest = (fn.piped ? required.slice(1) : required).map((p) => ` ${argument(fn, p, stop++)}`).join('')
  const call = `${lead}${fn.name}${rest}`
  if (inside) return fn.piped && afterValue ? `${space}| ${call}` : `${space}${call}`

  const kind = formatAt(before, format)
  const suffix = WRITES_ITSELF.test(fn.name) ? '' : kind === 'json' ? ' | to_json' : kind === 'xml' ? ' | xml.escape' : ''
  return `{{ ${call}${suffix} }}`
}

/** Snippet placeholders (${1:x}) written out as plain text, for the parts of the UI that show a snippet. */
export function stripSnippet(text: string): string {
  return text.replace(/\$\{\d+:([^}]*)\}/g, '$1').replace(/\$\d+/g, '')
}

// ---------------------------------------------------------------------------------------------
// Start from example JSON.

/** Turns a JSON Schema into an example value: example, default, const or the first enum value when given, else a blank of the type. */
export function exampleFromSchema(schema: unknown, root: unknown = schema, depth = 0): Json {
  if (!schema || typeof schema !== 'object' || depth > 12) return null
  const s = schema as Record<string, unknown>
  if (typeof s.$ref === 'string' && s.$ref.startsWith('#/')) {
    const target = s.$ref.slice(2).split('/').reduce<unknown>((node, key) =>
      node && typeof node === 'object' ? (node as Record<string, unknown>)[decodeURIComponent(key.replace(/~1/g, '/').replace(/~0/g, '~'))] : undefined, root)
    return exampleFromSchema(target, root, depth + 1)
  }
  if (s.example !== undefined) return s.example as Json
  if (Array.isArray(s.examples) && s.examples.length) return s.examples[0] as Json
  if (s.default !== undefined) return s.default as Json
  if (s.const !== undefined) return s.const as Json
  if (Array.isArray(s.enum) && s.enum.length) return s.enum[0] as Json
  for (const key of ['allOf', 'oneOf', 'anyOf']) {
    const options = s[key]
    if (Array.isArray(options) && options.length) {
      if (key !== 'allOf') return exampleFromSchema(options[0], root, depth + 1)
      return options.reduce<Json>((merged, part) => {
        const value = exampleFromSchema(part, root, depth + 1)
        return merged && typeof merged === 'object' && !Array.isArray(merged) && value && typeof value === 'object' && !Array.isArray(value)
          ? { ...merged, ...value }
          : value ?? merged
      }, null)
    }
  }
  const type = Array.isArray(s.type) ? s.type.find((t) => t !== 'null') : s.type
  if (type === 'object' || (!type && s.properties)) {
    const properties = (s.properties ?? {}) as Record<string, unknown>
    return Object.fromEntries(Object.entries(properties).map(([key, value]) => [key, exampleFromSchema(value, root, depth + 1)]))
  }
  if (type === 'array') return [exampleFromSchema(s.items, root, depth + 1)]
  if (type === 'integer' || type === 'number') return 0
  if (type === 'boolean') return false
  if (type === 'string') return s.format === 'date-time' ? '2026-01-01T00:00:00Z' : s.format === 'uuid' ? '00000000-0000-0000-0000-000000000000' : 'text'
  return null
}

/** Where one field of the example gets its value. */
export type Source =
  | { kind: 'path'; path: string }
  | { kind: 'fixed' }
  | { kind: 'null' }

/** One field of the example, in order. Fields inside a list's item have the list's path in front, then [] (items[].name). */
export interface ExampleField {
  /** Display path, e.g. items[].name. */
  key: string
  /** Parent list fields' keys, outermost first, so a row knows which loops it sits in. */
  lists: string[]
  name: string
  kind: ValueKind
  example: Json
  depth: number
}

export function exampleFields(example: Json): ExampleField[] {
  const fields: ExampleField[] = []
  const walk = (value: Json, key: string, name: string, lists: string[], depth: number) => {
    const kind = kindOf(value)
    if (key) fields.push({ key, lists, name, kind, example: value, depth })
    if (kind === 'object') {
      for (const [child, childValue] of Object.entries(value as Record<string, Json>)) {
        walk(childValue, key ? `${key}.${child}` : child, child, lists, depth + (key ? 1 : 0))
      }
    } else if (kind === 'list' && key) {
      const first = (value as Json[])[0]
      if (kindOf(first) === 'object') {
        for (const [child, childValue] of Object.entries(first as Record<string, Json>)) {
          walk(childValue, `${key}[].${child}`, child, [...lists, key], depth + 1)
        }
      }
    }
  }
  walk(example, '', '', [], 0)
  return fields
}

/** A value the state offers: a path, what kind it is, and for loop items, the loop it belongs to. */
export interface Candidate {
  path: string
  /** Last name in the path, for matching by name. */
  name: string
  kind: ValueKind
  /** For a list item's field: the list path it comes from (vars.items for vars.items[0].name). */
  list?: string
}

/** Every value in the tree that a field could take. A list item's fields are offered for fields inside that list. */
export function candidates(tree: TreeNode[]): Candidate[] {
  return flatten(tree)
    .filter((n) => n.label !== 'each item' && n.segments[0] !== 'steps')
    .map((n) => {
      const index = n.segments.lastIndexOf(0)
      const list = index > 0 && typeof n.segments[index] === 'number' ? formatPath(n.segments.slice(0, index)) : undefined
      const name = String([...n.segments].reverse().find((s) => typeof s === 'string') ?? n.label)
      return { path: n.path, name, kind: n.kind, list }
    })
}

const normalize = (name: string) => name.toLowerCase().replace(/[^a-z0-9]/g, '')

/** Where each top-level part of the state ranks when two fields match equally: the request and vars first. */
function sourceRank(path: string): number {
  if (path.startsWith('request.json') || path.startsWith('request.soap') || path.startsWith('request.xml')
    || path.startsWith('request.route') || path.startsWith('request.query')) return 0
  if (path.startsWith('vars')) return 1
  if (path.startsWith('store')) return 2
  if (path.startsWith('request')) return 3
  return 4
}

function compatible(field: ValueKind, candidate: ValueKind): boolean {
  if (field === 'list') return candidate === 'list'
  if (field === 'object') return candidate === 'object'
  if (candidate === 'list' || candidate === 'object') return false
  return true
}

/**
 * Guesses a source for each field by name and kind (orderId ↔ order_id). matchObjects false leaves objects to be written field by field. A list field takes a list; a field inside
 * a list prefers that list's items. Anything without a good match keeps its example value.
 */
export function autoMatch(fields: ExampleField[], offered: Candidate[], matchObjects = true): Record<string, Source> {
  const result: Record<string, Source> = {}
  for (const field of fields) {
    // XML wrappers (Envelope, Body, the operation) share names with the request's, so they're written element by
    // element unless someone picks an object for them.
    if (!matchObjects && field.kind === 'object') {
      result[field.key] = { kind: 'fixed' }
      continue
    }
    const parentList = field.lists.length ? result[field.lists[field.lists.length - 1]] : undefined
    const loopList = parentList?.kind === 'path' ? parentList.path : undefined
    if (field.lists.length && !loopList) {
      result[field.key] = { kind: 'fixed' }
      continue
    }
    const pool = offered.filter((c) => compatible(field.kind, c.kind) && (loopList ? c.list === loopList : !c.list))
    const wanted = normalize(field.name)
    const scored = pool
      .map((c) => {
        const name = normalize(c.name)
        const score = name === wanted ? 3
          : wanted.length > 2 && name.length > 2 && (name.endsWith(wanted) || wanted.endsWith(name)) ? 2
          : 0
        return { c, score: score && field.kind === c.kind ? score + 0.5 : score }
      })
      .filter((s) => s.score > 0)
      .sort((a, b) => b.score - a.score || sourceRank(a.c.path) - sourceRank(b.c.path) || a.c.path.length - b.c.path.length)
    if (scored.length) {
      result[field.key] = { kind: 'path', path: scored[0].c.path }
    } else {
      // Objects without a whole-object match are written field by field; values keep the example's value.
      result[field.key] = { kind: 'fixed' }
    }
  }
  return result
}

/** The paths a field may take: lists for a list, a list's item fields inside that list, plain values elsewhere. */
export function choicesFor(field: ExampleField, sources: Record<string, Source>, offered: Candidate[]): Candidate[] {
  const parent = field.lists.length ? sources[field.lists[field.lists.length - 1]] : undefined
  const loopList = parent?.kind === 'path' ? parent.path : undefined
  return offered.filter((c) => compatible(field.kind, c.kind) && (loopList ? c.list === loopList || !c.list : !c.list))
}

/**
 * Writes the template for an example and its field sources. Objects are written field by field (unless matched to a
 * whole object), lists matched to a list become a loop, everything else is a to_json value or the example's value.
 */
export function generateTemplate(example: Json, fields: ExampleField[], sources: Record<string, Source>): string {
  const byKey = new Map(fields.map((f) => [f.key, f]))
  const loops: OpenLoop[] = []

  const value = (node: Json, key: string): string => {
    const field = key ? byKey.get(key) : undefined
    const source = field ? sources[key] ?? { kind: 'fixed' } : undefined
    const kind = kindOf(node)

    if (source?.kind === 'null') return 'null'
    if (source?.kind === 'path') {
      const path = pathInScope(source.path, loops)
      if (kind === 'list' && kindOf((node as Json[])[0]) === 'object') {
        const variable = itemName(source.path, loops.map((l) => l.variable))
        loops.push({ variable, list: source.path })
        const item = (node as Json[])[0] as Record<string, Json>
        const inner = object(item, `${key}[]`)
        loops.pop()
        return `[\n  {{~ for ${variable} in ${path} ~}}\n${indent(inner, '  ')}{{ if !for.last }},{{ end }}\n  {{~ end ~}}\n]`
      }
      return `{{ to_json ${path} }}`
    }
    if (kind === 'object') return object(node as Record<string, Json>, key)
    return JSON.stringify(node)
  }

  const object = (node: Record<string, Json>, key: string): string => {
    const entries = Object.entries(node)
    if (!entries.length) return '{}'
    const lines = entries.map(([name, child]) => {
      const childKey = key ? `${key}.${name}` : name
      return `${JSON.stringify(name)}: ${value(child, childKey)}`
    })
    return `{\n${indent(lines.join(',\n'), '  ')}\n}`
  }

  return kindOf(example) === 'object' ? object(example as Record<string, Json>, '') : value(example, '')
}

/** Fields that would come out as null or their example value because nothing was matched. */
export function unmatched(fields: ExampleField[], sources: Record<string, Source>): ExampleField[] {
  return fields.filter((f) => f.kind !== 'object' && sources[f.key]?.kind !== 'path'
    && !f.lists.some((l) => sources[l]?.kind !== 'path'))
}

/** Compares a rendered output with the example: names missing, or a different kind of value. Empty when they agree. */
export function shapeProblems(example: Json, output: unknown, path = ''): string[] {
  const want = kindOf(example)
  const got = kindOf(output)
  const where = path || 'The output'
  if (want === 'empty' || got === 'empty') return []
  if (want !== got) return [`${where} is ${describe(got)}, the example has ${describe(want)}`]
  if (want === 'object') {
    const problems: string[] = []
    for (const [key, child] of Object.entries(example as Record<string, Json>)) {
      const childPath = path ? `${path}.${key}` : key
      if (!(key in (output as Record<string, unknown>))) problems.push(`${childPath} is missing`)
      else problems.push(...shapeProblems(child, (output as Record<string, unknown>)[key], childPath))
    }
    return problems
  }
  if (want === 'list' && (example as Json[]).length && (output as unknown[]).length) {
    return shapeProblems((example as Json[])[0], (output as unknown[])[0], `${path}[0]`)
  }
  return []
}

function describe(kind: ValueKind): string {
  return kind === 'object' ? 'an object' : kind === 'list' ? 'a list' : kind === 'empty' ? 'empty' : kind === 'text' ? 'text' : `a ${kind}`
}
