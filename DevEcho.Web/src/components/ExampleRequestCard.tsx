import { useState } from 'react'
import { Badge, Box, Button, Callout, Card, Code, Dialog, Flex, Heading, Text, Tooltip } from '@radix-ui/themes'
import { CheckIcon, ChevronDownIcon, CopyIcon, MagicWandIcon, Pencil1Icon, PlusIcon, TrashIcon } from '@radix-ui/react-icons'
import { api, type FlowInput, type TestRequest } from '../api'
import { fillWithFakeData, fromTestRequest, isEmptyExample, toCurl } from '../example'
import { methodColor } from '../format'
import { blankDraft, RequestEditor, toRequest, type Draft } from './TestDialog'
import { FieldError } from './FieldError'
import { ExamplePreview } from './ExamplePreview'
import { fakePath } from './helper/helperModel'
import { FakeValuePicker } from './helper/InsertPickers'
import { ScribanField } from './helper/ScribanField'

/**
 * The flow's example request: a request that works against it. The Test and Debug dialogs open with it, and it can be
 * copied as cURL for Postman. Its values can be templates, so {{ fake.email }} gives a new address on every use.
 */
export function ExampleRequestCard({ flow, errors, onChange }: {
  flow: FlowInput
  errors?: string[]
  onChange: (example: TestRequest | null) => void
}) {
  const example = flow.exampleRequest
  const empty = isEmptyExample(example)
  const [copied, setCopied] = useState<string | null>(null)
  const [copyError, setCopyError] = useState<string | null>(null)

  const copyCurl = async () => {
    if (!example) return
    setCopyError(null)
    try {
      const rendered = await api.renderExample(example)
      await navigator.clipboard.writeText(toCurl({ ...rendered, method: flow.method === 'ANY' ? rendered.method : flow.method }))
      setCopied('Copied as cURL, with fresh fake data')
      window.setTimeout(() => setCopied(null), 2500)
    } catch (e) {
      setCopyError(e instanceof Error ? e.message : String(e))
    }
  }

  const contentType = example?.headers?.find((h) => h.name.toLowerCase() === 'content-type')?.value
  return (
    <Card size={{ initial: '2', sm: '3' }}>
      <Flex direction="column" gap="3">
        <Flex justify="between" align="start" gap="3" wrap="wrap">
          <Box style={{ maxWidth: 680 }}>
            <Heading as="h2" size="4">Example request</Heading>
            <Text as="p" size="2" color="gray" mt="1">
              A request that works against this flow. Test and Debug open with it filled in, and you can copy it as cURL to
              import into Postman. Values can use templates, such as <Code>{'{{ fake.email }}'}</Code>, for new data every time.
            </Text>
          </Box>
          <Flex gap="2" wrap="wrap">
            {!empty && (
              <Tooltip content="Copy a cURL command, to paste into a terminal or import into Postman">
                <Button variant="soft" color="gray" onClick={copyCurl}><CopyIcon /> Copy as cURL</Button>
              </Tooltip>
            )}
            <ExampleEditor flow={flow} onSave={onChange} />
            {!empty && (
              <Tooltip content="Remove the example">
                <Button variant="soft" color="red" onClick={() => onChange(null)} aria-label="Remove the example"><TrashIcon /></Button>
              </Tooltip>
            )}
          </Flex>
        </Flex>

        {empty ? (
          <Text size="2" color="gray">No example yet. Add one here, or build a request in Test and press Save as example.</Text>
        ) : (
          <Flex direction="column" gap="2">
            <Flex gap="2" align="center" wrap="wrap">
              <Badge color={methodColor(flow.method === 'ANY' ? example!.method : flow.method)} variant="soft">
                {flow.method === 'ANY' ? example!.method : flow.method}
              </Badge>
              <Code variant="ghost" size="2" style={{ wordBreak: 'break-all' }}>{example!.path}</Code>
            </Flex>
            {(example!.headers?.length ?? 0) > 0 && (
              <Text size="1" color="gray">
                Headers: {example!.headers.map((h) => h.name).join(', ')}
              </Text>
            )}
            {example!.body && (
              <pre className="code-block" style={{ maxHeight: 180, fontSize: 12, margin: 0 }}>
                {example!.body.length > 2000 ? `${example!.body.slice(0, 2000)}…` : example!.body}
              </pre>
            )}
            {contentType && <Text size="1" color="gray">Sent as {contentType}</Text>}
          </Flex>
        )}
        {copied && <Text size="1" color="green"><CheckIcon style={{ verticalAlign: 'middle' }} /> {copied}</Text>}
        {copyError && <Text size="1" color="red">{copyError}</Text>}
        <FieldError errors={errors} />
      </Flex>
    </Card>
  )
}

/** Edits the example as written, templates and all: path, query, headers and body, beside the request it makes. */
function ExampleEditor({ flow, onSave }: { flow: FlowInput; onSave: (example: TestRequest) => void }) {
  const [open, setOpen] = useState(false)
  const [draft, setDraft] = useState<Draft>(() => blankDraft(flow))
  const [note, setNote] = useState<string | null>(null)
  const fallbackMethod = flow.method === 'ANY' ? 'GET' : flow.method
  const has = !isEmptyExample(flow.exampleRequest)

  const onOpenChange = (next: boolean) => {
    if (next) {
      setDraft(has ? fromTestRequest(flow.exampleRequest!, fallbackMethod) : blankDraft(flow))
      setNote(null)
    }
    setOpen(next)
  }

  const fake = () => {
    const filled = fillWithFakeData(draft.body)
    if (!filled) {
      setNote('The body needs to be JSON or XML for this. Pick JSON or XML on the Body tab.')
      return
    }
    setDraft((d) => ({ ...d, body: filled.body }))
    setNote(filled.changed
      ? `We swapped ${filled.changed} field${filled.changed === 1 ? '' : 's'} for fake data. Check the Body tab.`
      : "We didn't spot any fields to fill, such as email, name or subject. Add templates by hand.")
  }

  const copyFake = async (kind: string) => {
    const template = `{{ ${fakePath(kind)} }}`
    try {
      await navigator.clipboard.writeText(template)
      setNote(`Copied ${template}. Paste it into any value.`)
    } catch {
      setNote(`Your browser didn't let us copy. Type ${template} into any value.`)
    }
  }

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Trigger>
        <Button variant="soft">{has ? <><Pencil1Icon /> Edit example</> : <><PlusIcon /> Add example</>}</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="1280px" size={{ initial: '2', sm: '4' }} style={{ height: '88vh', display: 'flex', flexDirection: 'column' }}>
        <Dialog.Title mb="1">Example request</Dialog.Title>
        <Dialog.Description size="2" color="gray" mb="3">
          Any value can be a template. We render it each time the example is used, so fake data changes on every send.
        </Dialog.Description>

        <Flex gap="3" mb="3" align="center" wrap="wrap">
          <Badge size="3" color={methodColor(draft.method)} variant="soft" style={{ height: 40, padding: '0 16px', fontFamily: 'var(--code-font-family)' }}>
            {draft.method}
          </Badge>
          <Box style={{ flex: '1 1 220px' }}>
            <ScribanField size="3" label="Path" value={draft.path} placeholder="/api/path"
              onChange={(path) => setDraft((d) => ({ ...d, path }))} />
          </Box>
          <Tooltip content="Swap well-known JSON fields (email, name, subject, city…) for fake data templates">
            <Button size="3" variant="soft" onClick={fake}><MagicWandIcon /> Fill with fake data</Button>
          </Tooltip>
          <FakeValuePicker onPick={copyFake}
            trigger={<Button size="3" variant="soft" color="gray"><CopyIcon /> Copy a fake value <ChevronDownIcon /></Button>} />
        </Flex>
        {note && (
          <Callout.Root size="1" mb="3"><Callout.Text>{note}</Callout.Text></Callout.Root>
        )}

        <div className="example-grid">
          <Flex direction="column" className="example-pane">
            <RequestEditor templates draft={draft} onChange={(patch) => setDraft((d) => ({ ...d, ...patch }))} startTab={draft.bodyType === 'none' ? 'headers' : 'body'} />
          </Flex>
          <ExamplePreview draft={draft} />
        </div>

        <Flex justify="end" gap="3" mt="4">
          <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Button onClick={() => { onSave(toRequest(draft)); setOpen(false) }}>Keep example</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}
