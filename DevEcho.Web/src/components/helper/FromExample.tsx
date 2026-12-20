import { useEffect, useMemo, useState } from 'react'
import { Box, Button, Callout, Flex, Heading, ScrollArea, SegmentedControl, Select, Table, Text } from '@radix-ui/themes'
import { ExclamationTriangleIcon } from '@radix-ui/react-icons'
import { CodeEditor } from '../code/CodeEditor'
import {
  autoMatch, candidates, choicesFor, exampleFields, exampleFromSchema, generateTemplate, itemName, unmatched,
  type Json, type Source, type TreeNode,
} from './helperModel'
import { generateXmlTemplate, parseXmlExample } from './xmlExample'

type Mode = 'example' | 'schema'

function parse(text: string, mode: Mode): { example: Json | null; error: string | null } {
  if (!text.trim()) return { example: null, error: null }
  try {
    const value = JSON.parse(text) as Json
    return { example: mode === 'schema' ? exampleFromSchema(value) : value, error: null }
  } catch (e) {
    return { example: null, error: e instanceof Error ? e.message : String(e) }
  }
}

const sourceValue = (source: Source | undefined) =>
  !source || source.kind === 'fixed' ? 'fixed' : source.kind === 'null' ? 'null' : `path:${source.path}`

const KIND_LABEL: Record<string, string> = { object: 'object', list: 'list', text: 'text', number: 'number', boolean: 'true/false', empty: 'null' }

/**
 * Start from example JSON: paste the response you want (or a JSON Schema), check where each field comes from,
 * and get the whole template. Fields are matched to the state by name and kind first.
 */
export function FromExample({ tree, initialText, onCancel, onInsert, format = 'json' }: {
  tree: TreeNode[]
  initialText: string
  /** json: example JSON or a JSON Schema. xml: example XML (a SOAP response, say), written back as XML. */
  format?: 'json' | 'xml'
  onCancel: () => void
  /** The template written, the example it came from, and the text typed (kept for next time). */
  onInsert: (template: string, example: Json, text: string) => void
}) {
  const xml = format === 'xml'
  const [mode, setMode] = useState<Mode>('example')
  const [text, setText] = useState(initialText)
  const parsedXml = useMemo(() => (xml ? parseXmlExample(text) : null), [xml, text])
  const { example, error } = useMemo(() => (parsedXml ?? parse(text, mode)), [parsedXml, text, mode])
  const fields = useMemo(() => (example === null ? [] : exampleFields(example)), [example])
  const offered = useMemo(() => candidates(tree), [tree])
  const [sources, setSources] = useState<Record<string, Source>>({})

  // A new example (or new state) starts from fresh guesses; choices already made for fields that still exist are kept.
  const guessKey = fields.map((f) => `${f.key}:${f.kind}`).join('|') + '#' + offered.length
  useEffect(() => {
    const guessed = autoMatch(fields, offered, !xml)
    setSources((current) => {
      const next: Record<string, Source> = {}
      for (const field of fields) next[field.key] = current[field.key] ?? guessed[field.key]
      return next
    })
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [guessKey])

  const set = (key: string, value: string) => setSources((s) => ({
    ...s,
    [key]: value === 'fixed' ? { kind: 'fixed' } : value === 'null' ? { kind: 'null' } : { kind: 'path', path: value.slice(5) },
  }))

  const template = useMemo(() => {
    if (example === null) return ''
    if (parsedXml?.document) return generateXmlTemplate(parsedXml.document, parsedXml.declaration, fields, sources)
    return generateTemplate(example, fields, sources)
  }, [example, fields, sources, parsedXml])
  const loose = unmatched(fields, sources)
  // Rows inside a list that isn't filled from a list don't apply: the example's list is written as it is.
  const visible = fields.filter((f) => f.lists.every((l) => sources[l]?.kind === 'path'))

  return (
    <Flex direction="column" style={{ flexGrow: 1, minHeight: 0 }}>
      <div className="helper-grid helper-grid-example">
        <Flex direction="column" gap="3" className="helper-pane" style={{ borderRight: '1px solid var(--gray-a5)' }}>
          {xml ? (
            <Heading as="h3" size="3">Example XML</Heading>
          ) : (
            <SegmentedControl.Root value={mode} onValueChange={(v) => setMode(v as Mode)}>
              <SegmentedControl.Item value="example">Example JSON</SegmentedControl.Item>
              <SegmentedControl.Item value="schema">JSON Schema</SegmentedControl.Item>
            </SegmentedControl.Root>
          )}
          <Box style={{ flexGrow: 1, minHeight: 0 }}>
            <CodeEditor value={text} onChange={setText} language={xml ? 'xml' : 'json'} fill
              label={xml ? 'Example XML' : mode === 'schema' ? 'JSON Schema' : 'Example JSON'} />
          </Box>
          {error && <Text size="1" color="red">That isn't valid {xml ? 'XML' : 'JSON'} yet: {error}</Text>}
          <Text size="1" color="gray">
            {xml
              ? 'Paste the response you want back, a whole SOAP envelope is fine. Two of a repeated element make it a list. Namespaces and prefixes are kept as they are.'
              : mode === 'schema'
                ? 'We use each property\'s example, default or first enum value when it has one.'
                : 'Paste the response you want back. One item is enough for a list.'}
          </Text>
        </Flex>

        <Flex direction="column" gap="3" className="helper-pane" style={{ minWidth: 0 }}>
          <Heading as="h3" size="3">Where each field comes from</Heading>
          {fields.length === 0 ? (
            <Text size="2" color="gray">Paste an example on the left to see its fields here.</Text>
          ) : (
            <ScrollArea type="auto" scrollbars="vertical" style={{ flexGrow: 1 }}>
              <Table.Root size="1" variant="surface">
                <Table.Header>
                  <Table.Row>
                    <Table.ColumnHeaderCell>Field</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell width="90px">Type</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Fill from</Table.ColumnHeaderCell>
                  </Table.Row>
                </Table.Header>
                <Table.Body>
                  {visible.map((field) => {
                    const choices = choicesFor(field, sources, offered)
                    const objectWritten = field.kind === 'object' && sources[field.key]?.kind !== 'path'
                    return (
                      <Table.Row key={field.key} align="center">
                        <Table.Cell>
                          <Text className="mono" size="1" style={{ paddingLeft: field.depth * 16 }}>{field.key.split('.').pop()}</Text>
                        </Table.Cell>
                        <Table.Cell><Text size="1" color="gray">{KIND_LABEL[field.kind]}</Text></Table.Cell>
                        <Table.Cell>
                          <Select.Root size="1" value={sourceValue(sources[field.key])} onValueChange={(v) => set(field.key, v)}>
                            <Select.Trigger style={{ width: '100%' }} className="mono" />
                            <Select.Content position="popper" style={{ maxHeight: 360 }}>
                              <Select.Item value="fixed">
                                {objectWritten || field.kind === 'object' ? 'Write its fields one by one' : field.kind === 'list' ? 'The example\'s list, as it is' : 'The example\'s value'}
                              </Select.Item>
                              <Select.Item value="null">{xml ? 'Leave empty' : 'null'}</Select.Item>
                              {choices.length > 0 && <Select.Separator />}
                              {choices.map((c) => (
                                <Select.Item key={c.path} value={`path:${c.path}`}>
                                  <span className="mono">
                                    {field.kind === 'list' ? `Each of ${c.path}` : c.list ? `${itemName(c.list)}${c.path.slice(c.list.length + 3)}` : c.path}
                                  </span>
                                </Select.Item>
                              ))}
                            </Select.Content>
                          </Select.Root>
                        </Table.Cell>
                      </Table.Row>
                    )
                  })}
                </Table.Body>
              </Table.Root>
            </ScrollArea>
          )}
          <Text size="1" color="gray">
            We guess by name and type (orderId matches order_id). A list can only be filled from a list; its fields then
            offer that list's items.
          </Text>
        </Flex>

        <Flex direction="column" gap="3" className="helper-pane" style={{ borderLeft: '1px solid var(--gray-a5)', minWidth: 0 }}>
          <Heading as="h3" size="3">Template we'll write</Heading>
          <Box style={{ flexGrow: 1, minHeight: 0 }}>
            <CodeEditor value={template} language={xml ? 'scriban-xml' : 'scriban'} readOnly fill label="Template we'll write" />
          </Box>
          {loose.length > 0 && (
            <Callout.Root size="1" color="amber">
              <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
              <Callout.Text>
                {loose.length === 1 ? '1 field isn\'t' : `${loose.length} fields aren't`} filled from the request or earlier
                steps, so {loose.length === 1 ? 'it keeps' : 'they keep'} the example's value: {loose.map((f) => f.key).join(', ')}
              </Callout.Text>
            </Callout.Root>
          )}
        </Flex>
      </div>

      <Flex justify="end" gap="3" pt="4" wrap="wrap" style={{ borderTop: '1px solid var(--gray-a5)' }}>
        <Button variant="soft" color="gray" onClick={onCancel}>Back to the editor</Button>
        <Button disabled={example === null} onClick={() => example !== null && onInsert(template, example, text)}>
          Replace the template with this
        </Button>
      </Flex>
    </Flex>
  )
}
