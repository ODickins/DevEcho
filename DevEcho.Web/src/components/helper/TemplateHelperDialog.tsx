import { useEffect, useMemo, useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import {
  Badge, Box, Button, Callout, Dialog, Flex, Heading, ScrollArea, Select, Spinner, Switch, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  CheckCircledIcon, CrossCircledIcon, ExclamationTriangleIcon, MagicWandIcon, MagnifyingGlassIcon, ReloadIcon,
} from '@radix-ui/react-icons'
import { api, type TemplatePreview } from '../../api'
import { CodeEditor, type EditorHandle, type EditorMarker } from '../code/CodeEditor'
import { blankDraft, fromHistory, RequestEditor, toRequest, type Draft } from '../TestDialog'
import { StateTree } from './StateTree'
import { SnippetBar } from './SnippetBar'
import { isJsonType, languageForContentType, looksLikeXmlTemplate, templateLanguage, type EditorLanguage } from '../code/languages'
import { fromTestRequest, isEmptyExample } from '../../example'
import { FromExample } from './FromExample'
import { parseXmlExample } from './xmlExample'
import { isXmlType, parseXml } from '../../xml'
import { ExpandButton } from './ExpandButton'
import type { HelperScope } from './HelperScope'
import { buildTree, filterTree, insertionFor, shapeProblems, type BodyFormat, type Json, type TreeNode } from './helperModel'

type SampleKind = 'latest' | 'example' | 'blank' | 'custom'

const EMPTY_DRAFT: Draft = { method: 'GET', path: '/', query: [], headers: [], bodyType: 'none', body: '', form: [] }

interface Props {
  open: boolean
  onOpenChange: (open: boolean) => void
  /** Where the template sits, or null when it stands alone: then there's nothing to read, only helpers and fake data. */
  scope: HelperScope | null
  /** What is being written, e.g. "Body template" or "URL". */
  label: string
  /** The setting's key ("url", "rules.reply"), so names only it sees get sample values. */
  field?: string
  template: string
  /** The setting holds one line. */
  singleLine?: boolean
  /** The setting is an expression without braces. */
  expression?: boolean
  contentType: string | undefined
  onApply: (template: string) => void
}

/**
 * The template editor behind every Scriban setting. In a flow it runs the steps before this one against a sample
 * request (outside calls faked, store never changed) and shows what the template can read. Everywhere it inserts fake
 * values and functions, and previews the output as you type.
 */
export function TemplateHelperDialog({ open, onOpenChange, scope, label, field, template, contentType, singleLine, expression, onApply }: Props) {
  const flow = scope?.flow
  const flowId = scope?.flowId
  const branch = scope?.branch
  const index = scope?.index ?? 0
  const [text, setText] = useState(template)
  const [view, setView] = useState<'editor' | 'example'>('editor')
  // The body is JSON unless someone picked another content type. XML gets "Start from example XML" and values written
  // with xml.escape; anything else loses "Start from example" and snippets write plain values.
  // With no content type (an earlier step's is kept), a template that writes XML or SOAP counts as XML.
  const xmlBody = isXmlType(contentType) || (!contentType?.trim() && looksLikeXmlTemplate(template))
  const json = !xmlBody && (!contentType?.trim() || isJsonType(contentType))
  const format: BodyFormat = expression ? 'expression' : json ? 'json' : xmlBody ? 'xml' : 'text'
  const [exampleText, setExampleText] = useState('')
  const [example, setExample] = useState<Json | undefined>(undefined)
  // The flow's example request (a SOAP envelope, say) is the next best sample after a real one.
  const hasExample = !!flow && !isEmptyExample(flow.exampleRequest)
  const [sampleKind, setSampleKind] = useState<SampleKind>(flowId ? 'latest' : hasExample ? 'example' : 'blank')
  const [draft, setDraft] = useState<Draft>(() => (flow ? blankDraft(flow) : EMPTY_DRAFT))
  const [fake, setFake] = useState(true)
  const [search, setSearch] = useState('')
  const [loopList, setLoopList] = useState<string | null>(null)
  const [editor, setEditor] = useState<EditorHandle | null>(null)
  const [preview, setPreview] = useState<TemplatePreview | null>(null)
  const [previewError, setPreviewError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [rerun, setRerun] = useState(0)
  const [editingSample, setEditingSample] = useState(false)

  // Every open starts from the template in the form.
  useEffect(() => {
    if (!open) return
    setText(template)
    setView('editor')
    setExample(undefined)
    setPreview(null)
    setPreviewError(null)
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open])

  const latest = useQuery({
    queryKey: ['helper-latest-request', flowId],
    enabled: open && !!flowId,
    queryFn: async () => {
      const page = await api.history({ flowId, take: 1 })
      const first = page.items.find((i) => i.kind !== 'callback') ?? page.items[0]
      return first ? api.historyEntry(first.id, { flowId }) : null
    },
  })

  // The sample: the latest request to this flow, a blank one, or one edited here.
  useEffect(() => {
    if (!open || !flow) return
    if (sampleKind === 'latest' && latest.data) setDraft(fromHistory(latest.data))
    if (sampleKind === 'blank') setDraft(blankDraft(flow))
    if (sampleKind === 'example' && flow.exampleRequest) {
      // Fake data templates in the example get values, as when Test opens with it.
      const example = flow.exampleRequest
      const method = flow.method === 'ANY' ? 'GET' : flow.method
      api.renderExample(example)
        .then((rendered) => setDraft(fromTestRequest(rendered, method)))
        .catch(() => setDraft(fromTestRequest(example, method)))
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open, sampleKind, latest.data])
  useEffect(() => {
    if (sampleKind === 'latest' && latest.isSuccess && !latest.data) setSampleKind(hasExample ? 'example' : 'blank')
  }, [sampleKind, latest.isSuccess, latest.data, hasExample])

  // Runs the steps and renders the draft a moment after typing stops.
  const request = useMemo(() => toRequest(draft), [draft])
  const waitingForSample = sampleKind === 'latest' && latest.isLoading
  const latestCall = useRef<AbortController | null>(null)
  useEffect(() => {
    if (!open || waitingForSample) return
    const timer = setTimeout(() => {
      latestCall.current?.abort()
      const controller = new AbortController()
      latestCall.current = controller
      setBusy(true)
      const started = performance.now()
      const call: Promise<TemplatePreview> = flow && branch
        ? api.templatePreview({ flow, flowId, branch, processorIndex: index, request, template: text, contentType, fakeOutsideCalls: fake, field, expression }, controller.signal)
        : api.templateRender({ template: text, contentType, expression }, controller.signal).then((check) =>
          ({ state: {}, varSources: {}, steps: [], problem: null, check, durationMs: performance.now() - started }))
      call
        .then((result) => { setPreview(result); setPreviewError(null) })
        .catch((e) => { if (!(e instanceof DOMException && e.name === 'AbortError')) setPreviewError(e instanceof Error ? e.message : String(e)) })
        .finally(() => { if (latestCall.current === controller) setBusy(false) })
    }, 350)
    return () => clearTimeout(timer)
  }, [open, waitingForSample, text, request, fake, rerun, flow, flowId, branch, index, contentType, field, expression])
  // Closing the helper (or leaving the page) stops a preview still running, so its steps don't keep the server busy
  // and its answer can't land in a closed dialog.
  useEffect(() => {
    if (!open) {
      latestCall.current?.abort()
      setBusy(false)
    }
  }, [open])
  useEffect(() => () => latestCall.current?.abort(), [])

  const tree = useMemo(() => (preview ? buildTree(preview.state, preview.varSources) : []), [preview])
  const shown = useMemo(() => filterTree(tree, search), [tree, search])
  const check = preview?.check ?? null

  const markers = useMemo<EditorMarker[]>(() => [
    ...(check?.parseErrors ?? []).map((m) => ({ line: m.line, column: m.column, message: m.message, severity: 'error' as const })),
    ...(check?.missing ?? []).map((m) => ({
      line: m.line, column: m.column, endColumn: m.column + m.path.length,
      message: `${m.path} has no value in this sample`, severity: 'warning' as const,
    })),
  ], [check])

  const parsedOutput = useMemo(() => {
    if (!check?.output) return undefined
    if (check.isXml) return parseXmlExample(check.output).example ?? undefined
    if (!check.isJson) return undefined
    try { return JSON.parse(check.output) as unknown } catch { return undefined }
  }, [check])
  const previewLanguage = check?.isJson || expression ? 'json' : xmlBody ? 'xml' : json ? 'plaintext' : languageForContentType(contentType)
  const shape = example !== undefined && parsedOutput !== undefined ? shapeProblems(example, parsedOutput) : null

  const insertPath = (node: TreeNode) => {
    if (!editor) return
    editor.insert(insertionFor(node.path, editor.textBeforeCursor(), format))
  }

  const language: EditorLanguage = expression ? 'scriban-expression' : singleLine ? 'scriban-text' : templateLanguage(contentType, text)
  const where = !scope || !branch ? 'Helpers and fake data work here. There is no request to read, because this is the request.'
    : scope.condition ? `Branch “${branch.name || 'Branch'}” · condition. We render it against a sample request; the branch matches when it comes out as true.`
    : `Branch “${branch.name || 'Branch'}” · step ${index + 1} of ${branch.processors.length}. We run the steps before this one against a sample request: outside calls can be faked, and the store is never changed.`

  const sampleLabel = sampleKind === 'latest'
    ? latest.data ? `Latest request · ${latest.data.method} ${latest.data.path}` : 'Latest request'
    : sampleKind === 'example' ? `Example request · ${draft.method} ${draft.path}`
    : sampleKind === 'blank' ? 'Blank request (no body)' : `Edited sample · ${draft.method} ${draft.path}`

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Content maxWidth="1440px" size="3" style={{ height: '90vh', overflowX: 'hidden', display: 'flex', flexDirection: 'column', padding: 0 }}>
        <Flex align="center" gap="4" px="5" py="4" wrap="wrap" style={{ borderBottom: '1px solid var(--gray-a5)' }}>
          <Box flexGrow="1" style={{ minWidth: 260 }}>
            <Dialog.Title mb="1">{view === 'editor' ? `Template helper: ${label}` : `Start from example ${format === 'xml' ? 'XML' : 'JSON'}`}</Dialog.Title>
            <Dialog.Description size="2" color="gray">
              {view === 'editor'
                ? where
                : format === 'xml'
                  ? 'Paste the XML you want back. We match each element and attribute to what the earlier steps give you, then write the template.'
                  : 'Paste the response you want back, or a JSON Schema. We match each field to what the earlier steps give you, then write the template.'}
            </Dialog.Description>
          </Box>
          {view === 'editor' && !scope && (
            <Button variant="outline" color="gray" onClick={() => setRerun((n) => n + 1)}>
              {busy ? <Spinner /> : <ReloadIcon />} New values
            </Button>
          )}
          {view === 'editor' && scope && (
            <Flex align="center" gap="3" wrap="wrap">
              <Text as="label" size="2" color="gray">
                <Flex align="center" gap="2">
                  Sample
                  <Select.Root value={sampleKind} onValueChange={(v) => {
                    setSampleKind(v as SampleKind)
                    if (v === 'custom') setEditingSample(true)
                  }}>
                    <Select.Trigger style={{ minWidth: 0, width: 'min(360px, calc(100vw - 150px))' }}>{sampleLabel}</Select.Trigger>
                    <Select.Content position="popper">
                      {flowId && <Select.Item value="latest" disabled={latest.isSuccess && !latest.data}>Latest request to this flow</Select.Item>}
                      {hasExample && <Select.Item value="example">The flow's example request</Select.Item>}
                      <Select.Item value="blank">Blank request (no body)</Select.Item>
                      <Select.Item value="custom">Edit a sample…</Select.Item>
                    </Select.Content>
                  </Select.Root>
                </Flex>
              </Text>
              <Button variant="outline" color="gray" onClick={() => setEditingSample(true)}>Edit sample</Button>
              <Tooltip content="Run the steps before this one again (fake data and sequences change each run)">
                <Button variant="outline" color="gray" onClick={() => setRerun((n) => n + 1)}>
                  {busy ? <Spinner /> : <ReloadIcon />} Run steps again
                </Button>
              </Tooltip>
              <Tooltip content="Webhooks, email and proxies pretend instead of calling out">
                <Text as="label" size="2">
                  <Flex align="center" gap="2"><Switch checked={fake} onCheckedChange={setFake} /> Fake outside calls</Flex>
                </Text>
              </Tooltip>
            </Flex>
          )}
        </Flex>

        {view === 'example' ? (
          <Flex direction="column" px="5" py="4" style={{ flexGrow: 1, minHeight: 0 }}>
            <FromExample tree={tree} format={format === 'xml' ? 'xml' : 'json'}
              initialText={exampleText || (format === 'xml' ? (looksLikeXmlExample(text) ? text : '') : looksLikeJson(text) ? text : '')}
              onCancel={() => setView('editor')}
              onInsert={(generated, ex, typed) => {
                setText(generated)
                setExample(ex)
                setExampleText(typed)
                setView('editor')
              }} />
          </Flex>
        ) : (
          <div className={scope ? 'helper-grid' : 'helper-grid helper-grid-plain'} style={{ flexGrow: 1, minHeight: 0 }}>
            {scope && <Flex direction="column" gap="3" className="helper-pane" style={{ borderRight: '1px solid var(--gray-a5)', minWidth: 0, minHeight: 0 }}>
              <Flex justify="between" align="center">
                <Heading as="h3" size="3">What we have here</Heading>
                <Text size="1" color="gray">click to insert</Text>
              </Flex>
              <TextField.Root placeholder="Search" value={search} onChange={(e) => setSearch(e.target.value)}>
                <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
              </TextField.Root>
              {preview?.problem && (
                <Callout.Root size="1" color="amber">
                  <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
                  <Callout.Text>{preview.problem}</Callout.Text>
                </Callout.Root>
              )}
              <ScrollArea type="auto" scrollbars="both" className="helper-tree-scroll" style={{ flexGrow: 1 }}>
                {preview ? (
                  <StateTree nodes={shown} searching={search.trim() !== ''} onInsert={insertPath} onLoop={(n) => setLoopList(n.path)} />
                ) : (
                  <Flex align="center" gap="2"><Spinner /><Text size="2" color="gray">Running the steps before this one…</Text></Flex>
                )}
              </ScrollArea>
              <Text size="1" color="gray">
                Grey text is the sample's value. In a loop, a list's "each item" values are written with the loop's name, e.g. item.name.
              </Text>
            </Flex>}

            <Flex direction="column" style={{ minWidth: 0, minHeight: 0 }}>
              <Flex gap="2" px="4" py="3" wrap="wrap" align="center" style={{ borderBottom: '1px solid var(--gray-a5)' }}>
                <SnippetBar tree={tree} editor={editor} loopList={loopList} onLoopListChange={setLoopList} format={format} oneLine={singleLine} />
                <Box flexGrow="1" />
                {scope && !singleLine && (format === 'json' || format === 'xml') && (
                  <Button variant="soft" onClick={() => setView('example')}>
                    <MagicWandIcon /> Start from example {format === 'xml' ? 'XML' : 'JSON'}
                  </Button>
                )}
                {!singleLine && (
                  <ExpandButton title={label} label="Open the template in a dialog">
                    <CodeEditor value={text} onChange={setText} language={language} fill label={label} markers={markers} />
                  </ExpandButton>
                )}
              </Flex>
              <Box p="3" className="helper-editor-box" style={{ flexGrow: 1, minHeight: 0 }}>
                <CodeEditor value={text} onChange={setText} language={language} fill label={label} markers={markers} singleLine={singleLine} onReady={setEditor} />
              </Box>
            </Flex>

            <Flex direction="column" className="helper-pane" gap="3" style={{ borderLeft: '1px solid var(--gray-a5)', minWidth: 0, minHeight: 0 }}>
              <Flex justify="between" align="center">
                <Heading as="h3" size="3">Preview</Heading>
                <Flex align="center" gap="2">
                  {busy && <Spinner size="1" />}
                  {preview && <Text size="1" color="gray">{Math.round(preview.durationMs)} ms</Text>}
                  <ExpandButton title="Preview" label="Open the preview in a dialog">
                    <CodeEditor value={check?.output ?? ''} language={previewLanguage} readOnly wrap={false} fill label="Preview" />
                  </ExpandButton>
                </Flex>
              </Flex>
              {previewError && (
                <Callout.Root size="1" color="red">
                  <Callout.Icon><CrossCircledIcon /></Callout.Icon>
                  <Callout.Text>{previewError}</Callout.Text>
                </Callout.Root>
              )}
              <Box className="helper-preview-box" style={{ flexGrow: 1, minHeight: 160 }}>
                <CodeEditor value={check?.output ?? ''} language={previewLanguage} readOnly wrap={!!singleLine} fill label="Preview" />
              </Box>
              <Checks preview={preview} shape={shape} />
            </Flex>
          </div>
        )}

        {view === 'editor' && (
          <Flex justify="end" gap="3" px="5" py="4" style={{ borderTop: '1px solid var(--gray-a5)' }}>
            <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
            <Button onClick={() => { onApply(text); onOpenChange(false) }}>Use this template</Button>
          </Flex>
        )}

        <SampleDialog open={editingSample} onOpenChange={setEditingSample} draft={draft}
          onSave={(next) => { setDraft(next); setSampleKind('custom') }} />
      </Dialog.Content>
    </Dialog.Root>
  )
}

/** True when the template is plain XML with no {{ }}, so it can seed the example. */
function looksLikeXmlExample(text: string): boolean {
  return !text.includes('{{') && parseXml(text).document !== null
}

/** True when the template is plain JSON with no {{ }}, so it can seed the example. */
function looksLikeJson(text: string): boolean {
  if (text.includes('{{')) return false
  try { JSON.parse(text); return true } catch { return false }
}

function Check({ ok, warn, children }: { ok: boolean; warn?: boolean; children: React.ReactNode }) {
  return (
    <Flex gap="2" align="start">
      <Box style={{ flexShrink: 0, paddingTop: 2 }}>
        {ok ? <CheckCircledIcon color="var(--green-11)" /> : warn ? <ExclamationTriangleIcon color="var(--amber-11)" /> : <CrossCircledIcon color="var(--red-11)" />}
      </Box>
      <Text size="2" className="wrap-anywhere" style={{ minWidth: 0 }}>{children}</Text>
    </Flex>
  )
}

/** What we checked: it parses, it renders with the sample, the output is JSON, nothing read was missing, it matches the example. */
function Checks({ preview, shape }: { preview: TemplatePreview | null; shape: string[] | null }) {
  const check = preview?.check
  if (!check) return null
  const parsed = check.parseErrors.length === 0
  return (
    <Flex direction="column" gap="2" pt="3" style={{ borderTop: '1px solid var(--gray-a5)', maxHeight: 260, overflowY: 'auto' }}>
      <Heading as="h4" size="2">Checks</Heading>
      <Check ok={parsed}>{parsed ? 'Template parses' : `Template doesn't parse: line ${check.parseErrors[0].line}, ${check.parseErrors[0].message}`}</Check>
      {parsed && <Check ok={!check.renderError}>{check.renderError ?? ('request' in preview.state ? 'Renders against the sample' : 'Renders')}</Check>}
      {check.isJson !== null && (
        <Check ok={check.isJson}>{check.isJson ? 'Output is valid JSON' : `Output isn't valid JSON. ${check.jsonError ?? ''}`}</Check>
      )}
      {check.isXml != null && (
        <Check ok={check.isXml}>{check.isXml ? 'Output is well-formed XML' : `Output isn't well-formed XML. ${check.xmlError ?? ''}`}</Check>
      )}
      {check.missing.length > 0 && (
        <Check ok={false} warn>
          {check.missing.length === 1 ? '1 value has' : `${check.missing.length} values have`} nothing in this sample:{' '}
          {check.missing.slice(0, 6).map((m, i) => (
            <span key={`${m.path}:${m.line}`}>{i > 0 && ', '}<code>{m.path}</code> (line {m.line})</span>
          ))}
          {check.missing.length > 6 && ` and ${check.missing.length - 6} more`}
        </Check>
      )}
      {shape && (
        <Check ok={shape.length === 0} warn>
          {shape.length === 0 ? "Matches the example's shape" : `Differs from the example: ${shape.slice(0, 4).join('; ')}${shape.length > 4 ? '…' : ''}`}
        </Check>
      )}
      {preview && preview.steps.length > 0 && (
        <Text size="1" color="gray">
          Ran {preview.steps.length} step{preview.steps.length === 1 ? '' : 's'} first: {preview.steps.map((s) => s.name).join(', ')}.
        </Text>
      )}
    </Flex>
  )
}

/** Edits the sample request the helper runs with (path, query, headers, body). */
function SampleDialog({ open, onOpenChange, draft, onSave }: {
  open: boolean
  onOpenChange: (open: boolean) => void
  draft: Draft
  onSave: (draft: Draft) => void
}) {
  const [local, setLocal] = useState(draft)
  useEffect(() => { if (open) setLocal(draft) }, [open, draft])
  const set = (patch: Partial<Draft>) => setLocal((d) => ({ ...d, ...patch }))
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Content maxWidth="860px" size="4" style={{ height: '78vh', display: 'flex', flexDirection: 'column' }}>
        <Dialog.Title>Sample request</Dialog.Title>
        <Dialog.Description size="2" color="gray" mb="4">The helper runs the steps before the template with this request. It isn't sent anywhere.</Dialog.Description>
        <Flex gap="3" mb="3" align="center">
          <Badge size="3" color="gray" variant="soft" style={{ height: 40, padding: '0 16px', fontFamily: 'var(--code-font-family)' }}>
            {local.method}
          </Badge>
          <Box flexGrow="1">
            <TextField.Root size="3" value={local.path} placeholder="/path?name=value" style={{ fontFamily: 'var(--code-font-family)' }}
              onChange={(e) => set({ path: e.target.value })} />
          </Box>
        </Flex>
        <Flex direction="column" style={{ flexGrow: 1, minHeight: 0 }}>
          <RequestEditor draft={local} onChange={set} startTab="body" />
        </Flex>
        <Flex justify="end" gap="3" mt="4">
          <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Button onClick={() => { onSave(local); onOpenChange(false) }}>Use this sample</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}
