import { useEffect, useMemo, useState, type ReactNode } from 'react'
import { Box, Button, Flex, Popover, Select, Switch, Text, TextField } from '@radix-ui/themes'
import { ChevronDownIcon } from '@radix-ui/react-icons'
import { FakeValuePicker, FunctionPicker } from './InsertPickers'
import {
  conditionExpression, testsFor, defaultSnippet, fakeInsertion, flatten, formatAt, functionSnippet, ifSnippet, insideTemplate, itemName, loopSnippet, openLoops,
  pathInScope, valueSnippet, type BodyFormat, type ConditionTest, type TreeNode,
} from './helperModel'
import { SOAP_FAULT_SNIPPET, SOAP_RESPONSE_SNIPPET } from '../../xml'

export interface Inserter {
  /** Inserts at the cursor; snippet text may hold ${1:x} tab stops. */
  insert: (text: string, snippet?: boolean) => void
  textBeforeCursor: () => string
}

/** A path picker over the state tree. Paths inside a list's first item are offered too and become item.x inside a loop. */
function PathSelect({ value, onChange, options, placeholder = 'Pick a value', showKind }: {
  value: string
  /** Show each value's kind (list, number…) beside its path. */
  showKind?: boolean
  onChange: (value: string) => void
  options: TreeNode[]
  placeholder?: string
}) {
  return (
    <Select.Root value={value || undefined} onValueChange={onChange}>
      <Select.Trigger placeholder={placeholder} style={{ width: '100%' }} className="mono" />
      <Select.Content position="popper" style={{ maxHeight: 360 }}>
        {options.map((o) => (
          <Select.Item key={o.path} value={o.path}>
            <span className="mono">{o.path}</span>
            {showKind && <Text size="1" color="gray"> · {KIND_LABEL[o.kind]}</Text>}
          </Select.Item>
        ))}
      </Select.Content>
    </Select.Root>
  )
}

const KIND_LABEL: Record<TreeNode['kind'], string> = {
  list: 'list', number: 'number', text: 'text', boolean: 'true / false', object: 'object', empty: 'no value in sample',
}

function Builder({ label, open, onOpenChange, children }: {
  label: string
  open: boolean
  onOpenChange: (open: boolean) => void
  children: ReactNode
}) {
  return (
    <Popover.Root open={open} onOpenChange={onOpenChange}>
      <Popover.Trigger>
        <Button variant="outline" color="gray" size="2">{label}</Button>
      </Popover.Trigger>
      <Popover.Content width="420px" size="3">
        <Flex direction="column" gap="4">{children}</Flex>
      </Popover.Content>
    </Popover.Root>
  )
}

function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <Box>
      <Text as="div" size="2" weight="medium" mb="2">{label}</Text>
      {children}
    </Box>
  )
}

type Open = 'loop' | 'if' | 'value' | 'default' | 'soap' | null

/**
 * Buttons that build the fiddly parts of a template: a loop with commas in the right places, if / else, a JSON value,
 * a value with a default, a fake value and any template function. For JSON bodies each writes values with to_json so
 * the output stays valid JSON; for other bodies values are written as they are. Without a tree (nothing to read) only
 * the fake values and functions show; an expression or a single line has no loops.
 */
export function SnippetBar({ tree, editor, loopList, onLoopListChange, format = 'json', oneLine }: {
  tree: TreeNode[]
  /** What the template writes: JSON (the content type is JSON or not set), XML, anything else, or a bare expression. */
  format?: BodyFormat
  editor: Inserter | null
  /** The setting holds one line, so loops and SOAP bodies don't fit. */
  oneLine?: boolean
  /** Set from outside (a list's loop button in the tree) to open the loop builder for that list. */
  loopList: string | null
  onLoopListChange: (list: string | null) => void
}) {
  const json = format === 'json'
  const [open, setOpen] = useState<Open>(null)
  const all = useMemo(() => flatten(tree).filter((n) => n.segments[0] !== 'steps' && n.label !== 'each item'), [tree])
  const values = useMemo(() => all.filter((n) => n.kind !== 'object'), [all])
  const lists = useMemo(() => all.filter((n) => n.kind === 'list'), [all])

  // Loop builder
  const [list, setList] = useState('')
  const [variable, setVariable] = useState('item')
  const [fields, setFields] = useState<Record<string, boolean>>({})
  const listNode = lists.find((l) => l.path === list)
  const itemFields = listNode?.children[0]?.kind === 'object' ? listNode.children[0].children.map((c) => c.label) : []
  const pickList = (path: string) => {
    setList(path)
    setVariable(itemName(path))
    setFields({})
  }
  useEffect(() => {
    if (loopList) pickList(loopList)
  }, [loopList])

  // If / else
  const [ifPath, setIfPath] = useState('')
  const [test, setTest] = useState<ConditionTest>('hasValue')
  const [ifValue, setIfValue] = useState('')
  const [withElse, setWithElse] = useState(true)

  // Value and default
  const [valuePath, setValuePath] = useState('')
  const [fallback, setFallback] = useState('')

  const before = () => editor?.textBeforeCursor() ?? ''
  /** A value for the cursor: inside {{ }} just its expression, outside with the braces and what the body needs. */
  const insertValue = (write: (format: BodyFormat) => string) =>
    insert(write(format === 'expression' || insideTemplate(before()) ? 'expression' : formatAt(before(), format)))
  const hasTree = tree.length > 0
  const blocks = hasTree && format !== 'expression' && !oneLine
  const scoped = (path: string) => pathInScope(path, openLoops(editor?.textBeforeCursor() ?? ''))
  const insert = (text: string, snippet = false) => {
    editor?.insert(text, snippet)
    setOpen(null)
    onLoopListChange(null)
  }

  const loopOpen = open === 'loop' || loopList !== null
  const chosenList = list
  const chosenFields = itemFields.filter((f) => fields[f] !== false)
  // The tests follow the chosen value's kind in the sample: a list is counted, a number compared, and so on.
  const ifKind = all.find((n) => n.path === ifPath)?.kind ?? 'empty'
  const ifTests = testsFor(ifKind)
  const testOption = ifTests.find((t) => t.value === test) ?? ifTests[0]
  const chooseIfPath = (path: string) => {
    setIfPath(path)
    const tests = testsFor(all.find((n) => n.path === path)?.kind ?? 'empty')
    if (!tests.some((t) => t.value === test)) setTest(tests[0].value)
    setIfValue('')
  }
  const needsValue = testOption.input !== undefined

  return (
    <Flex gap="2" wrap="wrap" align="center">
      {blocks && <Builder label="Loop over a list" open={loopOpen}
        onOpenChange={(o) => { setOpen(o ? 'loop' : null); if (!o) onLoopListChange(null) }}>
        <Field label="List">
          {lists.length ? (
            <PathSelect value={chosenList} options={lists} placeholder="Pick a list"
              onChange={pickList} />
          ) : <Text size="2" color="gray">The steps before this one don't make any lists with this sample.</Text>}
        </Field>
        <Field label="Call each item">
          <TextField.Root value={variable} className="mono"
            onChange={(e) => setVariable(e.target.value.replace(/[^\w]/g, ''))} />
        </Field>
        {itemFields.length > 0 && (
          <Field label="Fields to write for each item">
            <Flex direction="column" gap="2">
              {itemFields.map((f) => (
                <Text as="label" size="2" key={f}>
                  <Flex gap="2" align="center">
                    <Switch size="1" checked={fields[f] !== false} onCheckedChange={(on) => setFields((s) => ({ ...s, [f]: on }))} />
                    <span className="mono">{f}</span>
                  </Flex>
                </Text>
              ))}
            </Flex>
          </Field>
        )}
        <Text size="1" color="gray">
          {json ? 'We put a comma between items, so the list stays valid JSON however many there are.' : format === 'xml' ? 'We write one element per item, with values escaped for XML.' : 'We write one line per item.'}
        </Text>
        <Flex justify="end">
          <Button disabled={!chosenList} onClick={() => insert(loopSnippet(scoped(chosenList), variable || 'item', chosenFields, format))}>
            Insert loop
          </Button>
        </Flex>
      </Builder>}

      {hasTree && format !== 'expression' && <Builder label="If / else" open={open === 'if'} onOpenChange={(o) => setOpen(o ? 'if' : null)}>
        <Field label="When"><PathSelect value={ifPath} onChange={chooseIfPath} options={all} showKind /></Field>
        <Field label="Test">
          <Select.Root value={testOption.value} onValueChange={(v) => setTest(v as ConditionTest)}>
            <Select.Trigger style={{ width: '100%' }} />
            <Select.Content position="popper">
              {ifTests.map((t) => <Select.Item key={t.value} value={t.value}>{t.label}</Select.Item>)}
            </Select.Content>
          </Select.Root>
        </Field>
        {testOption.input && (
          <Field label={testOption.input.label}>
            <TextField.Root value={ifValue} placeholder={testOption.input.placeholder} onChange={(e) => setIfValue(e.target.value)}
              type={testOption.input.numeric ? 'number' : 'text'} />
          </Field>
        )}
        <Text as="label" size="2">
          <Flex gap="2" align="center"><Switch size="1" checked={withElse} onCheckedChange={setWithElse} /> Add an else</Flex>
        </Text>
        <Flex justify="end">
          <Button disabled={!ifPath || (needsValue && ifValue.trim() === '')}
            onClick={() => insert(ifSnippet(conditionExpression(scoped(ifPath), testOption.value, ifValue, ifKind), withElse, format), true)}>
            Insert if
          </Button>
        </Flex>
      </Builder>}

      {hasTree && <Builder label={json ? 'JSON value' : 'Value'} open={open === 'value'} onOpenChange={(o) => setOpen(o ? 'value' : null)}>
        <Field label="Value"><PathSelect value={valuePath} onChange={setValuePath} options={json ? all : values} /></Field>
        <Text size="1" color="gray">
          {json ? 'Written with to_json: text gets quotes, lists and objects come out as JSON.' : format === 'xml' ? 'Written with xml.escape, so &, < and quotes stay valid XML.' : 'Written as it is, with no quotes.'}
        </Text>
        <Flex justify="end">
          <Button disabled={!valuePath} onClick={() => insertValue((f) => valueSnippet(scoped(valuePath), f))}>Insert value</Button>
        </Flex>
      </Builder>}

      {hasTree && <Builder label="Default if missing" open={open === 'default'} onOpenChange={(o) => setOpen(o ? 'default' : null)}>
        <Field label="Value"><PathSelect value={valuePath} onChange={setValuePath} options={values} /></Field>
        <Field label="Use this when it's missing">
          <TextField.Root value={fallback} placeholder="Value" onChange={(e) => setFallback(e.target.value)} />
        </Field>
        {json && <Text size="1" color="gray">Numbers, true, false and null are written as they are; anything else as text.</Text>}
        <Flex justify="end">
          <Button disabled={!valuePath} onClick={() => insertValue((f) => defaultSnippet(scoped(valuePath), fallback, f))}>Insert value</Button>
        </Flex>
      </Builder>}

      {format === 'xml' && blocks && (
        <Builder label="SOAP" open={open === 'soap'} onOpenChange={(o) => setOpen(o ? 'soap' : null)}>
          <Text size="2">
            A response for the operation the request called, in the request's SOAP version (1.1 or 1.2), or a fault.
            Pair a fault with status 500 in Response setup.
          </Text>
          <Flex justify="end" gap="2">
            <Button variant="soft" onClick={() => insert(SOAP_FAULT_SNIPPET)}>Insert fault</Button>
            <Button onClick={() => insert(SOAP_RESPONSE_SNIPPET)}>Insert response</Button>
          </Flex>
        </Builder>
      )}

      <FakeValuePicker onPick={(kind) => insert(fakeInsertion(kind, before(), format))}
        trigger={<Button variant="outline" color="gray" size="2">Fake value <ChevronDownIcon /></Button>} />
      <FunctionPicker onPick={(fn) => insert(functionSnippet(fn, before(), format), true)}
        trigger={<Button variant="outline" color="gray" size="2">Function <ChevronDownIcon /></Button>} />
    </Flex>
  )
}
