// Monaco is bundled with the app (no CDN), so editors work offline and under any admin path.
import * as monaco from 'monaco-editor/editor'
import 'monaco-editor/features/register.all'
import 'monaco-editor/languages/definitions/yaml/register'
import 'monaco-editor/languages/definitions/xml/register'
import 'monaco-editor/languages/definitions/html/register'
import 'monaco-editor/languages/definitions/javascript/register'
import 'monaco-editor/languages/definitions/css/register'
import 'monaco-editor/languages/definitions/markdown/register'
import 'monaco-editor/languages/definitions/graphql/register'
import { jsonDefaults } from 'monaco-editor/languages/features/json/register'
import EditorWorker from 'monaco-editor/editor/editor.worker?worker'
import JsonWorker from 'monaco-editor/language/json/json.worker?worker'
import { loader } from '@monaco-editor/react'
import type { TemplateFunction } from '../../api'

self.MonacoEnvironment = {
  getWorker: (_id: string, label: string) => (label === 'json' ? new JsonWorker() : new EditorWorker()),
}

// No network: $schema URLs aren't fetched, so they don't show a "can't load" warning.
jsonDefaults.setDiagnosticsOptions({ validate: true, allowComments: false, trailingCommas: 'error', enableSchemaRequest: false, schemaRequest: 'ignore' })
loader.config({ monaco })

export const SCRIBAN = 'scriban-json'
export const SCRIBAN_XML = 'scriban-xml'
/** Plain text (a URL, a subject, an email) with {{ }} in it. */
export const SCRIBAN_TEXT = 'scriban-text'
/** A bare expression, written without braces. */
export const SCRIBAN_EXPRESSION = 'scriban-expression'

/** What templates can read. Children of each node are what Monaco suggests after a dot. */
interface Node { doc: string; children?: Record<string, Node>; signature?: string; example?: string }
const leaf = (doc: string): Node => ({ doc })

const MESSAGE = (what: string): Record<string, Node> => ({
  status_code: leaf(`${what} status code`),
  headers: leaf(`${what} headers, lower-case names`),
  content_type: leaf(`${what} content type`),
  body: leaf(`${what} body as text`),
  json: leaf(`${what} body parsed as JSON (null if not JSON)`),
  xml: leaf(`${what} body parsed as XML, namespaces dropped (null if not XML)`),
})

const ROOT: Record<string, Node> = {
  request: {
    doc: 'The incoming request',
    children: {
      id: leaf('Request id'),
      timestamp: leaf('When it arrived'),
      method: leaf('HTTP method, e.g. POST'),
      path: leaf('Path, e.g. /api/orders/42'),
      query_string: leaf('Raw query string'),
      query: leaf('Query values by name (array if repeated)'),
      headers: leaf('Headers, lower-case names, e.g. request.headers["content-type"]'),
      route: leaf('Values from {name} in the path template'),
      content_type: leaf('Content-Type of the body'),
      body: leaf('Raw body text'),
      json: leaf('Body parsed as JSON (null if not JSON)'),
      xml: leaf('Body parsed as XML, namespaces dropped: request.xml.Envelope.Body… Attributes are ["@name"], repeated elements are lists'),
      soap: {
        doc: 'The SOAP envelope, when the body is one (null otherwise)',
        children: {
          version: leaf('1.1 or 1.2'),
          action: leaf('SOAPAction header, or action= in the content type'),
          operation: leaf('Name of the first element in the Body, e.g. GetOrder'),
          namespace: leaf("The operation's namespace, to echo in the response"),
          body: leaf('The operation element as an object, e.g. request.soap.body.Id'),
          header: leaf('The SOAP Header as an object'),
        },
      },
      form: leaf('Form fields for form posts'),
      remote_ip: leaf('Caller IP address'),
    },
  },
  response: { doc: 'The response built so far', children: MESSAGE('Response') },
  previous: {
    doc: 'Output of the processor before this one',
    children: { type: leaf('Processor type'), name: leaf('Processor name'), ...MESSAGE('Its') },
  },
  steps: leaf('Outputs of all earlier processors, e.g. steps[0].status_code'),
  vars: leaf('Values saved by earlier processors (Save result as)'),
  store: leaf('Stateful stores, e.g. store.<name>[key].<field>'),
  flow: { doc: 'The matched flow', children: { id: leaf('Flow id'), name: leaf('Flow name') } },
  branch: { doc: 'The matched branch', children: { id: leaf('Branch id'), name: leaf('Branch name') } },
  fake: { doc: 'Fake data from Bogus, e.g. fake.vehicle.vin', children: {} },
  hmac: { doc: 'HMAC signatures', children: { sha256: leaf('hmac.sha256 data key'), sha1: leaf('hmac.sha1 data key') } },
  guid: leaf('A new random GUID'),
  to_json: leaf('Serializes a value as JSON: to_json vars.x'),
  parse_json: leaf('Parses JSON text: parse_json request.body'),
  to_xml: leaf('Writes a value as XML: to_xml vars.order "Order"'),
  parse_xml: leaf('Parses XML text into an object: parse_xml previous.body'),
  xml: {
    doc: 'XML helpers',
    children: {
      escape: leaf('Escapes text for XML: {{ request.json.name | xml.escape }}'),
      cdata: leaf('Wraps text in <![CDATA[ ]]>'),
      parse: leaf('XML text as an object (namespaces dropped)'),
      to_xml: leaf('Writes a value as XML: xml.to_xml vars.order "Order"'),
      xpath: leaf("Runs XPath, namespaces ignored: xml.xpath request.body '//Body/*[1]/Id'"),
      pretty: leaf('Re-indents XML text'),
      list: leaf('Always a list, for elements that may appear once or many times'),
      text: leaf("An element's own text, also when it has attributes"),
    },
  },
  soap: {
    doc: 'SOAP helpers (version follows the request unless you pass one)',
    children: {
      envelope: leaf('Wraps XML in a SOAP Envelope and Body: soap.envelope inner'),
      fault: leaf('A whole fault envelope: soap.fault "message" "client"|"server" detail'),
      content_type: leaf('text/xml (1.1) or application/soap+xml (1.2)'),
    },
  },
  date: { doc: 'Scriban date functions', children: { now: leaf('Current time'), to_string: leaf('date.to_string d "%F"') } },
  string: {
    doc: 'Scriban string functions',
    children: Object.fromEntries(['upcase', 'downcase', 'capitalize', 'size', 'replace', 'contains', 'starts_with', 'ends_with', 'split', 'strip', 'truncate', 'slice']
      .map((f) => [f, leaf(`string.${f}`)])),
  },
  array: {
    doc: 'Scriban array functions',
    children: Object.fromEntries(['size', 'first', 'last', 'join', 'map', 'sort', 'uniq', 'reverse', 'add', 'limit', 'offset']
      .map((f) => [f, leaf(`array.${f}`)])),
  },
  math: { doc: 'Scriban math functions', children: Object.fromEntries(['round', 'floor', 'ceil', 'abs', 'format'].map((f) => [f, leaf(`math.${f}`)])) },
}

const KEYWORDS = ['for', 'in', 'end', 'if', 'else', 'elseif', 'while', 'case', 'when', 'capture', 'func', 'ret', 'break', 'continue', 'with', 'include', 'tablerow']

const snake = (s: string) => s.replace(/([a-z0-9])([A-Z])/g, '$1_$2').toLowerCase()

/** Feeds the Fake data catalogue ("vehicle.vin", labels "Vehicle › VIN") into suggestions under fake. */
export function setFakeCatalogue(options: string[], labels: string[]) {
  const fake = ROOT.fake.children!
  options.forEach((key, i) => {
    const [group, item] = key.split('.')
    if (!group || !item) return
    const groupNode = (fake[group] ??= { doc: `${labels[i]?.split(' › ')[0] ?? group} fake data`, children: {} })
    groupNode.children![snake(item)] = leaf(labels[i] ?? key)
  })
}

/** Feeds every template function into suggestions, with its signature and docs. */
export function setFunctionCatalogue(functions: TemplateFunction[]) {
  for (const fn of functions) {
    const parts = fn.name.split('.')
    const name = parts.pop()!
    let nodes = ROOT
    for (const part of parts) nodes = ((nodes[part] ??= { doc: fn.group, children: {} }).children ??= {})
    nodes[name] = { ...nodes[name], ...leaf(fn.summary), signature: functionSignature(fn), example: fn.example ?? undefined }
  }
}

/** How a function is called: value | string.replace match replace. Optional arguments are in brackets. */
export function functionSignature(fn: TemplateFunction): string {
  const names = fn.parameters.map((p) => (p.required ? p.name : `[${p.name}]`))
  if (!fn.piped) return [fn.name, ...names].join(' ')
  return `${names[0]} | ${[fn.name, ...names.slice(1)].join(' ')}`
}

/** Editor themes that sit on Radix Themes panels (slate gray, indigo accent), light and dark. */
export const EDITOR_THEME = { light: 'devecho-light', dark: 'devecho-dark' } as const

function defineThemes() {
  monaco.editor.defineTheme(EDITOR_THEME.light, {
    base: 'vs',
    inherit: true,
    rules: [
      { token: 'delimiter.bracket.scriban', foreground: '3a5bc7', fontStyle: 'bold' },
      { token: 'variable', foreground: '8145b5' },
    ],
    colors: {
      'editor.background': '#ffffff',
      'editor.foreground': '#1c2024',
      'editorLineNumber.foreground': '#b9bbc6',
      'editorLineNumber.activeForeground': '#60646c',
    },
  })
  monaco.editor.defineTheme(EDITOR_THEME.dark, {
    base: 'vs-dark',
    inherit: true,
    rules: [
      { token: 'delimiter.bracket.scriban', foreground: '9eb1ff', fontStyle: 'bold' },
      { token: 'variable', foreground: 'd19dff' },
    ],
    colors: {
      'editor.background': '#18191b',
      'editor.foreground': '#edeef0',
      'editorLineNumber.foreground': '#5a6169',
      'editorLineNumber.activeForeground': '#b0b4ba',
      'editorWidget.background': '#212225',
      'editorSuggestWidget.background': '#212225',
      'editorHoverWidget.background': '#212225',
    },
  })
}

let registered = false

/** Registers the Scriban-in-JSON language once: colours, brackets and suggestions inside {{ }}. */
export function registerScriban() {
  if (registered) return
  registered = true
  defineThemes()
  monaco.languages.register({ id: SCRIBAN })
  monaco.languages.setLanguageConfiguration(SCRIBAN, {
    brackets: [['{{', '}}'], ['{', '}'], ['[', ']'], ['(', ')']],
    autoClosingPairs: [
      { open: '{', close: '}' }, { open: '[', close: ']' }, { open: '(', close: ')' },
      { open: '"', close: '"', notIn: ['string'] },
    ],
    surroundingPairs: [{ open: '{', close: '}' }, { open: '[', close: ']' }, { open: '"', close: '"' }],
  })
  monaco.languages.setMonarchTokensProvider(SCRIBAN, {
    keywords: KEYWORDS,
    tokenizer: {
      root: [
        [/\{\{-?/, { token: 'delimiter.bracket.scriban', next: '@code' }],
        [/"/, { token: 'string', next: '@string' }],
        [/-?\d+(\.\d+)?([eE][-+]?\d+)?/, 'number'],
        [/\b(true|false|null)\b/, 'keyword'],
        [/[{}[\],:]/, 'delimiter'],
      ],
      string: [
        [/\{\{-?/, { token: 'delimiter.bracket.scriban', next: '@code' }],
        [/[^"\\{]+/, 'string'],
        [/\\./, 'string.escape'],
        [/\{/, 'string'],
        [/"/, { token: 'string', next: '@pop' }],
      ],
      code: [
        [/-?\}\}/, { token: 'delimiter.bracket.scriban', next: '@pop' }],
        [/[a-zA-Z_]\w*/, { cases: { '@keywords': 'keyword', '@default': 'variable' } }],
        [/"[^"]*"|'[^']*'/, 'string'],
        [/\d+(\.\d+)?/, 'number'],
        [/[|.[\]()=<>!+\-*/%,]/, 'operator'],
        [/\s+/, 'white'],
      ],
    },
  })
  registerXml()
  registerText()
  for (const language of [SCRIBAN, SCRIBAN_XML, SCRIBAN_TEXT, SCRIBAN_EXPRESSION]) monaco.languages.registerCompletionItemProvider(language, {
    triggerCharacters: ['.', '{', ' ', '|'],
    provideCompletionItems(model, position) {
      const before = model.getValueInRange({ startLineNumber: 1, startColumn: 1, endLineNumber: position.lineNumber, endColumn: position.column })
      const inside = language === SCRIBAN_EXPRESSION || before.lastIndexOf('{{') > before.lastIndexOf('}}')
      const word = model.getWordUntilPosition(position)
      const range = new monaco.Range(position.lineNumber, word.startColumn, position.lineNumber, word.endColumn)
      if (!inside) {
        return { suggestions: [{
          label: '{{ }}', kind: monaco.languages.CompletionItemKind.Snippet, insertText: '{{ ${1:request.json} }}',
          insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet, range, documentation: 'Insert a template value',
        }] }
      }
      const path = /([a-zA-Z_][\w]*(?:\.[\w]*)*)$/.exec(before)?.[1] ?? ''
      const parts = path.split('.')
      parts.pop()
      let nodes: Record<string, Node> | undefined = ROOT
      for (const part of parts) nodes = nodes?.[part]?.children
      if (!nodes) return { suggestions: [] }
      const suggestions: monaco.languages.CompletionItem[] = Object.entries(nodes).map(([name, node]) => ({
        label: name,
        kind: node.children ? monaco.languages.CompletionItemKind.Module : monaco.languages.CompletionItemKind.Field,
        insertText: name,
        detail: node.signature ?? node.doc,
        documentation: node.signature ? { value: node.example ? `${node.doc}\n\n\`\`\`\n${node.example}\n\`\`\`` : node.doc } : undefined,
        range,
      }))
      if (parts.length === 0) {
        for (const k of KEYWORDS) suggestions.push({ label: k, kind: monaco.languages.CompletionItemKind.Keyword, insertText: k, range })
        suggestions.push({
          label: 'for … end', kind: monaco.languages.CompletionItemKind.Snippet,
          insertText: 'for ${1:item} in ${2:vars.fake} }}${0}{{ end',
          insertTextRules: monaco.languages.CompletionItemInsertTextRule.InsertAsSnippet,
          documentation: 'Loop over a list', range,
        })
      }
      return { suggestions }
    },
  })
}

const CODE_STATE: monaco.languages.IMonarchLanguageRule[] = [
  [/-?\}\}/, { token: 'delimiter.bracket.scriban', next: '@pop' }],
  [/[a-zA-Z_]\w*/, { cases: { '@keywords': 'keyword', '@default': 'variable' } }],
  [/"[^"]*"|'[^']*'/, 'string'],
  [/\d+(\.\d+)?/, 'number'],
  [/[|.[\]()=<>!+\-*/%,]/, 'operator'],
  [/\s+/, 'white'],
]

const OPEN_CODE: monaco.languages.IMonarchLanguageRule = [/\{\{-?/, { token: 'delimiter.bracket.scriban', next: '@code' }]

/** Plain text with {{ }}, and expressions on their own. */
function registerText() {
  const brackets: monaco.languages.CharacterPair[] = [['{{', '}}'], ['(', ')'], ['[', ']']]
  const autoClosingPairs = [{ open: '(', close: ')' }, { open: '[', close: ']' }, { open: '"', close: '"', notIn: ['string'] }]
  for (const id of [SCRIBAN_TEXT, SCRIBAN_EXPRESSION]) {
    monaco.languages.register({ id })
    monaco.languages.setLanguageConfiguration(id, { brackets, autoClosingPairs })
  }
  monaco.languages.setMonarchTokensProvider(SCRIBAN_TEXT, {
    keywords: KEYWORDS,
    tokenizer: { root: [OPEN_CODE, [/[^{]+/, ''], [/\{/, '']], code: CODE_STATE },
  })
  // The first rule closes {{ }}, which an expression never opens.
  monaco.languages.setMonarchTokensProvider(SCRIBAN_EXPRESSION, { keywords: KEYWORDS, tokenizer: { root: CODE_STATE.slice(1) } })
}

/** Scriban inside XML: tags, attributes, comments and CDATA, with {{ }} anywhere (including attribute values). */
function registerXml() {
  monaco.languages.register({ id: SCRIBAN_XML })
  monaco.languages.setLanguageConfiguration(SCRIBAN_XML, {
    brackets: [['{{', '}}'], ['<', '>'], ['(', ')'], ['[', ']']],
    comments: { blockComment: ['<!--', '-->'] },
    autoClosingPairs: [{ open: '(', close: ')' }, { open: '[', close: ']' }, { open: '"', close: '"', notIn: ['string'] }],
    surroundingPairs: [{ open: '<', close: '>' }, { open: '"', close: '"' }],
  })
  monaco.languages.setMonarchTokensProvider(SCRIBAN_XML, {
    keywords: KEYWORDS,
    tokenizer: {
      root: [
        OPEN_CODE,
        [/<!--/, { token: 'comment', next: '@comment' }],
        [/<!\[CDATA\[/, { token: 'string', next: '@cdata' }],
        [/<\?[\w-]+/, { token: 'metatag', next: '@tag' }],
        [/<\/?[\w.:-]+/, { token: 'tag', next: '@tag' }],
        [/&(\w+|#\d+|#x[0-9a-fA-F]+);/, 'string.escape'],
        [/[^<&{]+/, ''],
        [/[{&<]/, ''],
      ],
      tag: [
        OPEN_CODE,
        [/\/?>|\?>/, { token: 'tag', next: '@pop' }],
        [/[\w.:-]+/, 'attribute.name'],
        [/=/, 'delimiter'],
        [/"/, { token: 'attribute.value', next: '@dq' }],
        [/'/, { token: 'attribute.value', next: '@sq' }],
        [/\s+/, 'white'],
      ],
      dq: [OPEN_CODE, [/[^"{]+/, 'attribute.value'], [/\{/, 'attribute.value'], [/"/, { token: 'attribute.value', next: '@pop' }]],
      sq: [OPEN_CODE, [/[^'{]+/, 'attribute.value'], [/\{/, 'attribute.value'], [/'/, { token: 'attribute.value', next: '@pop' }]],
      comment: [[/-->/, { token: 'comment', next: '@pop' }], [/[^-]+/, 'comment'], [/-/, 'comment']],
      cdata: [[/\]\]>/, { token: 'string', next: '@pop' }], [/[^\]]+/, 'string'], [/\]/, 'string']],
      code: CODE_STATE,
    },
  })
}

/**
 * Checks a template that looks like JSON: every {{ … }} becomes a placeholder value, then the result is parsed.
 * Templates with loops or ifs are skipped, since their output can't be guessed.
 */
export function checkTemplateJson(text: string): { line: number; column: number; message: string } | null {
  const trimmed = text.trim()
  if (!/^[[{]/.test(trimmed)) return null
  if (/\{\{-?\s*(for|if|while|case|capture|func)\b/.test(text)) return null
  // Inside a string a placeholder stays text; outside it stands for any JSON value.
  let out = ''
  let inString = false
  for (let i = 0; i < text.length; i++) {
    if (text.startsWith('{{', i)) {
      const end = text.indexOf('}}', i + 2)
      if (end < 0) return null
      const blank = text.slice(i, end + 2).replace(/[^\n]/g, ' ')
      out += inString ? blank : '0' + blank.slice(1)
      i = end + 1
      continue
    }
    const c = text[i]
    if (c === '"' && text[i - 1] !== '\\') inString = !inString
    out += c
  }
  try {
    JSON.parse(out)
    return null
  } catch (e) {
    const message = e instanceof Error ? e.message : String(e)
    const pos = /position (\d+)/.exec(message)
    const offset = pos ? Number(pos[1]) : out.length
    const lines = out.slice(0, offset).split('\n')
    return { line: lines.length, column: lines[lines.length - 1].length + 1, message: `This doesn't look like valid JSON: ${message.replace(/^JSON\.parse: /, '')}` }
  }
}

export { monaco }
