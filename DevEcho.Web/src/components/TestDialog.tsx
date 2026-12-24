import { useMemo, useState, type CSSProperties, type ReactNode } from 'react'
import { askFor, FLOW_ID_HEADER, fromTestRequest, isEmptyExample, isPickHeader, toCurl } from '../example'
import { Link } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Badge, Box, Button, Callout, Dialog, Flex, Grid, ScrollArea, SegmentedControl, Select, Tabs, Text,
  TextField, Tooltip,
} from '@radix-ui/themes'
import {
  BookmarkIcon, CheckIcon, CopyIcon, CounterClockwiseClockIcon, ExclamationTriangleIcon, LockClosedIcon, MagicWandIcon,
  PaperPlaneIcon, PlayIcon,
} from '@radix-ui/react-icons'
import { api, ApiError, HTTP_METHODS, sameGroupName, type FlowInput, type FlowTestResult, type HistoryDetail, type TestRequest } from '../api'
import { SpecMismatch, StepIcon } from './StepOutcome'
import { CodeEditor } from './code/CodeEditor'
import { methodColor, statusColor } from '../format'
import { stepNumbers } from '../flowCalls'
import { base64ToBytes, decodeLossy, tryDecodeUtf8 } from '../body'
import { BodyViewer } from './BodyViewer'
import { HeaderTable } from './HeaderTable'
import { KeyValueRows, type Row } from './KeyValueRows'
import { EmptyState } from './Page'
import { TemplateHelperButton } from './helper/TemplateHelperButton'
import { templateLanguage } from './code/languages'
import { isXmlType, looksLikeXml, soapEnvelope, xmlContentType } from '../xml'

type BodyType = 'json' | 'xml' | 'text' | 'form' | 'none'

const CONTENT_TYPES: Record<Exclude<BodyType, 'none' | 'xml'>, string> = {
  json: 'application/json',
  text: 'text/plain',
  form: 'application/x-www-form-urlencoded',
}

/** The Content-Type the Body tab sends: XML follows the body (SOAP 1.2 gets application/soap+xml). */
function bodyContentType(draft: Pick<Draft, 'bodyType' | 'body'>): string {
  return draft.bodyType === 'xml' ? xmlContentType(draft.body) : CONTENT_TYPES[draft.bodyType as keyof typeof CONTENT_TYPES]
}

export interface Draft {
  method: string
  path: string
  query: Row[]
  headers: Row[]
  bodyType: BodyType
  body: string
  form: Row[]
}

/** Turns "/api/users/{id}/files/{**rest}" into a sample path "/api/users/id/files/". */
function samplePath(template: string): string {
  return template.replace(/\{\*\*?[^}]*\}/g, '').replace(/\{([^}:?=]+)[^}]*\}/g, '$1')
}

/** A blank request: the flow's method and path, no headers and no body. */
export function blankDraft(flow: FlowInput): Draft {
  return {
    method: flow.method === 'ANY' ? 'GET' : flow.method,
    path: samplePath(flow.pathTemplate),
    query: [],
    headers: [],
    bodyType: 'none',
    body: '',
    form: [],
  }
}

export function fromHistory(entry: HistoryDetail): Draft {
  const params = new URLSearchParams(entry.queryString ?? '')
  const contentType = entry.requestBody.contentType ?? entry.requestHeaders?.['content-type'] ?? ''
  const bytes = base64ToBytes(entry.requestBody.data)
  const requestBody = tryDecodeUtf8(bytes) ?? decodeLossy(bytes)
  // Keep the original Content-Type (e.g. multipart boundary) unless the Body tab sets one.
  const skip = new Set(['host', 'content-length', 'connection', 'accept-encoding'])
  const bodyType: BodyType = bytes.length === 0 ? 'none'
    : contentType.includes('json') ? 'json'
    : contentType.includes('x-www-form-urlencoded') ? 'form'
    : isXmlType(contentType) || (!contentType && looksLikeXml(requestBody)) ? 'xml'
    : 'text'
  if (bodyType === 'json' || bodyType === 'form') skip.add('content-type')
  return {
    method: entry.method,
    path: entry.path,
    query: [...params.entries()].map(([name, value]) => ({ name, value, enabled: true })),
    headers: Object.entries(entry.requestHeaders ?? {})
      .filter(([name]) => !skip.has(name) && !isPickHeader(name))
      .map(([name, value]) => ({ name, value, enabled: true })),
    bodyType,
    body: bodyType === 'form' ? '' : requestBody,
    form: bodyType === 'form'
      ? [...new URLSearchParams(requestBody).entries()].map(([name, value]) => ({ name, value, enabled: true }))
      : [],
  }
}

export function toRequest(draft: Draft): TestRequest {
  const enabled = (rows: Row[]) => rows.filter((r) => r.enabled && r.name.trim()).map(({ name, value }) => ({ name, value }))
  const headers = enabled(draft.headers)
  let body = ''
  if (draft.bodyType !== 'none') {
    if (!headers.some((h) => h.name.toLowerCase() === 'content-type')) {
      headers.push({ name: 'Content-Type', value: bodyContentType(draft) })
    }
    body = draft.bodyType === 'form'
      ? new URLSearchParams(enabled(draft.form).map((r) => [r.name, r.value])).toString()
      : draft.body
  }
  return { method: draft.method, path: draft.path, query: enabled(draft.query), headers, body }
}

/**
 * API-client style dialog for trying a flow. The request takes the same path as a real one that asks for this flow by
 * id, runs the flow as it is in the editor (saved or not), and is recorded in History.
 */
export function TestDialog({ flow, flowId, initial, trigger, onSaveExample }: {
  flow: FlowInput
  /** The saved flow being edited, so "this flow" stores resolve. */
  flowId?: string
  /** A recorded request to fill the dialog with (Replay). Without it the dialog starts from the flow's example, or blank. */
  initial?: HistoryDetail
  trigger?: ReactNode
  /** Keeps the request as the flow's example (in the editor; saved with the flow). */
  onSaveExample?: (request: TestRequest) => void
}) {
  const [open, setOpen] = useState(false)
  const [draft, setDraft] = useState<Draft>(() => blankDraft(flow))
  const set = (patch: Partial<Draft>) => setDraft((d) => ({ ...d, ...patch }))
  const queryClient = useQueryClient()
  const testedId = flowId ?? initial?.flowId ?? undefined
  const off = useSwitchedOff(flow, testedId)
  const send = useMutation({
    mutationFn: () => api.testFlow(flow, toRequest(draft), testedId),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['history'] }),
  })
  const example = useExample(flow, setDraft)
  const [note, setNote] = useState<string | null>(null)
  const flash = (text: string) => { setNote(text); window.setTimeout(() => setNote((n) => (n === text ? null : n)), 2500) }

  const onOpenChange = (next: boolean) => {
    if (next) {
      // Every open starts fresh: the recorded request for Replay, else the flow's example, else blank.
      setDraft(initial ? fromHistory(initial) : blankDraft(flow))
      if (!initial) example.load()
      send.reset()
      setNote(null)
    }
    setOpen(next)
  }

  const copyCurl = async () => {
    await navigator.clipboard.writeText(toCurl(askFor(toRequest(draft), testedId)))
    flash('Copied as cURL')
  }

  // The method is fixed by the flow; only ANY flows let you pick one.
  const methodLocked = flow.method !== 'ANY'
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Trigger>
        {trigger ?? <Button variant="soft"><PlayIcon /> Test</Button>}
      </Dialog.Trigger>
      <Dialog.Content maxWidth="1280px" size={{ initial: '2', sm: '4' }} style={{ height: '88vh', display: 'flex', flexDirection: 'column' }}>
        <Box mb="4">
          <Dialog.Title mb="1">
            {initial ? `Replay request #${initial.id}` : `Test “${flow.name || 'New flow'}”`}
          </Dialog.Title>
          <Dialog.Description size="2" color="gray">
            Sends a real request to the flow as it is in the editor, unsaved changes included. Outside calls go out, and it shows up in History.
          </Dialog.Description>
        </Box>

        <Flex gap="2" mb="3" align="center" wrap="wrap">
          {example.has && (
            <Tooltip content="Fill the request from the flow's example, with new fake data">
              <Button size="1" variant="soft" loading={example.loading} onClick={example.load}><MagicWandIcon /> Use example</Button>
            </Tooltip>
          )}
          {onSaveExample && (
            <Tooltip content="Keep this request as the flow's example. Save the flow to keep it for good.">
              <Button size="1" variant="soft" color="gray" onClick={() => { onSaveExample(toRequest(draft)); flash('Kept as the example. Save the flow to keep it.') }}>
                <BookmarkIcon /> Save as example
              </Button>
            </Tooltip>
          )}
          <Tooltip content="Copy a cURL command for this request, to paste into a terminal or import into Postman">
            <Button size="1" variant="soft" color="gray" onClick={copyCurl}><CopyIcon /> Copy as cURL</Button>
          </Tooltip>
          {note && <Text size="1" color="green"><CheckIcon style={{ verticalAlign: 'middle' }} /> {note}</Text>}
          {example.error && <Text size="1" color="red">{example.error}</Text>}
        </Flex>

        <Flex gap="3" mb="4" align="center" wrap="wrap">
          {methodLocked ? (
            <Tooltip content="Fixed by the flow's method">
              <Badge size="3" color="gray" variant="soft" style={{ height: 40, padding: '0 16px', fontFamily: 'var(--code-font-family)' }}>
                <LockClosedIcon /> {draft.method}
              </Badge>
            </Tooltip>
          ) : (
            <Select.Root size="3" value={draft.method} onValueChange={(method) => set({ method })}>
              <Select.Trigger style={{ width: 130 }} color={methodColor(draft.method)} variant="soft" />
              <Select.Content>
                {HTTP_METHODS.filter((m) => m !== 'ANY').map((m) => <Select.Item key={m} value={m}>{m}</Select.Item>)}
              </Select.Content>
            </Select.Root>
          )}
          <Box style={{ flex: '1 1 220px' }}>
            <TextField.Root size="3" value={draft.path} placeholder="/api/path?query=value"
              style={{ fontFamily: 'var(--code-font-family)' }}
              onChange={(e) => set({ path: e.target.value })}
              onKeyDown={(e) => { if (e.key === 'Enter') send.mutate() }} />
          </Box>
          <Button size="3" onClick={() => send.mutate()} loading={send.isPending}><PaperPlaneIcon /> Send</Button>
        </Flex>

        <Grid columns={{ initial: '1', md: '2' }} gap="4" style={{ flexGrow: 1, minHeight: 0 }}>
          <Flex direction="column" style={{ minHeight: 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
            <RequestEditor draft={draft} onChange={set} startTab={initial ? 'headers' : 'query'} flowId={testedId} />
          </Flex>

          <Flex direction="column" style={{ minHeight: 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
            {send.isError ? (
              <Box p="4">
                <Callout.Root color="red">
                  <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
                  <Callout.Text>
                    {send.error instanceof ApiError && send.error.status === 0
                      ? send.error.message
                      : `${send.error.message}. Check the flow's settings for errors.`}
                  </Callout.Text>
                </Callout.Root>
              </Box>
            ) : send.data ? (
              <ResultPane result={send.data} off={off} />
            ) : (
              <Flex align="center" justify="center" flexGrow="1">
                <EmptyState compact icon={<PaperPlaneIcon />} title="No response yet">
                  Build the request on the left, then press Send or hit Enter in the path box.
                </EmptyState>
              </Flex>
            )}
          </Flex>
        </Grid>

        <Flex justify="end" mt="4">
          <Dialog.Close><Button size="2" variant="soft" color="gray">Close</Button></Dialog.Close>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}


/** Query, Headers and Body tabs for building a request. Shared by Test, Debug and the example request. */
export function RequestEditor({ draft, onChange: set, startTab = 'query', templates, flowId }: {
  draft: Draft
  onChange: (patch: Partial<Draft>) => void
  startTab?: string
  /** Values are Scriban templates (the example request), so they get the template helper. */
  templates?: boolean
  /** The saved flow this request is sent to (Test and Debug). */
  flowId?: string
}) {
  const enabledHeaders = draft.headers.filter((h) => h.enabled).length
  const enabledQuery = draft.query.filter((q) => q.enabled).length
  return (
    <Tabs.Root defaultValue={startTab} style={{ display: 'flex', flexDirection: 'column', minHeight: 0, flexGrow: 1 }}>
      <Tabs.List size="2">
        <Tabs.Trigger value="query">Query{enabledQuery ? ` (${enabledQuery})` : ''}</Tabs.Trigger>
        <Tabs.Trigger value="headers">Headers{enabledHeaders ? ` (${enabledHeaders})` : ''}</Tabs.Trigger>
        <Tabs.Trigger value="body">Body</Tabs.Trigger>
      </Tabs.List>
      <Tabs.Content value="query" className="fill-tab-scroll">
        <ScrollArea type="auto" scrollbars="vertical" style={{ flexGrow: 1 }}>
          <Box p="4">
            <KeyValueRows rows={draft.query} onChange={(query) => set({ query })} namePlaceholder="name" addLabel="Add query parameter" templates={templates} />
          </Box>
        </ScrollArea>
      </Tabs.Content>
      <Tabs.Content value="headers" className="fill-tab-scroll">
        <ScrollArea type="auto" scrollbars="vertical" style={{ flexGrow: 1 }}>
          <Box p="4">
            <KeyValueRows rows={draft.headers} onChange={(headers) => set({ headers })} namePlaceholder="key" addLabel="Add header" templates={templates} />
            {flowId && (
              <Text as="p" size="1" color="gray" mt="3">
                We add {FLOW_ID_HEADER}, so this flow answers even when others match.
              </Text>
            )}
            {draft.bodyType !== 'none' && (
              <Text as="p" size="1" color="gray" mt="3">
                Content-Type is set to {bodyContentType(draft)} from the Body tab unless you add your own.
              </Text>
            )}
          </Box>
        </ScrollArea>
      </Tabs.Content>
      <Tabs.Content value="body" className="fill-tab">
        <Flex direction="column" gap="3" flexGrow="1">
          <Flex justify="between" align="center" gap="3" wrap="wrap">
            <SegmentedControl.Root className="body-type" value={draft.bodyType} onValueChange={(v) => set({ bodyType: v as BodyType })}>
              <SegmentedControl.Item value="none">None</SegmentedControl.Item>
              <SegmentedControl.Item value="json">JSON</SegmentedControl.Item>
              <SegmentedControl.Item value="xml">XML</SegmentedControl.Item>
              <SegmentedControl.Item value="text">Text</SegmentedControl.Item>
              <SegmentedControl.Item value="form">Form</SegmentedControl.Item>
            </SegmentedControl.Root>
            {templates && draft.bodyType !== 'none' && draft.bodyType !== 'form' && (
              <TemplateHelperButton label="Request body" value={draft.body} contentType={bodyContentType(draft)} onChange={(body) => set({ body })} />
            )}
          </Flex>
          {draft.bodyType === 'form' && (
            <KeyValueRows rows={draft.form} onChange={(form) => set({ form })} namePlaceholder="field" addLabel="Add field" templates={templates} />
          )}
          {draft.bodyType === 'xml' && (
            <Flex gap="2" align="center" wrap="wrap">
              <Text size="1" color="gray">Start from:</Text>
              <Button size="1" variant="soft" onClick={() => set({ body: soapEnvelope('1.1') })}>SOAP 1.1 envelope</Button>
              <Button size="1" variant="soft" onClick={() => set({ body: soapEnvelope('1.2') })}>SOAP 1.2 envelope</Button>
              <Text size="1" color="gray">SOAP 1.1 services usually want a SOAPAction header too.</Text>
            </Flex>
          )}
          {(draft.bodyType === 'json' || draft.bodyType === 'xml' || draft.bodyType === 'text') && (
            // Fills the panel; on a small screen it keeps a usable height and the tab scrolls.
            <Box style={{ flex: '1 1 0', minHeight: 200 }}>
              <CodeEditor value={draft.body} language={templates ? templateLanguage(bodyContentType(draft)) : draft.bodyType === 'text' ? 'plaintext' : draft.bodyType}
                fill label="Request body" onChange={(body) => set({ body })} />
            </Box>
          )}
          {draft.bodyType === 'none' && <Text size="2" color="gray">No body is sent.</Text>}
        </Flex>
      </Tabs.Content>
    </Tabs.Root>
  )
}

/** Says so when real requests like the tested one go to another flow, or never reach this one. */
export function RoutingNote({ usualFlow, off }: { usualFlow: string | null; off: SwitchedOff }) {
  if (!usualFlow && !off) return null
  return (
    <Callout.Root color="orange" size="1">
      <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
      <Callout.Text>
        {usualFlow
          ? `This flow answered because we asked for it. Real requests like this one go to “${usualFlow}” first, unless they send ${FLOW_ID_HEADER}. To change that, check both flows' paths, priorities and conditions.`
          : off === 'group'
            ? 'This flow’s group is switched off, so real requests don’t reach it. We ran it anyway.'
            : 'This flow is switched off, so real requests don’t reach it. We ran it anyway.'}
      </Callout.Text>
    </Callout.Root>
  )
}

/** Says that the caller got a cut-off answer, or none. */
export function ConnectionClosedNote() {
  return (
    <Callout.Root color="orange" size="1">
      <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
      <Callout.Text>We closed the connection before the answer was complete, as this flow asks. Below is what the caller received.</Callout.Text>
    </Callout.Root>
  )
}

export type SwitchedOff = 'flow' | 'group' | null

/** Why real requests don't reach a flow: its own switch, or its group's. */
export function useSwitchedOff(flow: FlowInput, flowId?: string): SwitchedOff {
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  const groups = useQuery({ queryKey: ['flows', 'groups'], queryFn: api.flowGroups })
  if (!flow.enabled) return 'flow'
  // Not mentioned means the saved one, as on the server.
  const group = flow.group ?? flows.data?.find((f) => f.id === flowId)?.group
  return group && groups.data?.some((g) => !g.enabled && sameGroupName(g.name, group)) ? 'group' : null
}

/** Opens the request's History entry in a new tab, so the dialog and unsaved edits stay as they are. */
export function HistoryLink({ id }: { id: string | null }) {
  if (!id) return null
  return (
    <Button asChild size="1" variant="soft" color="gray">
      <Link to={`/history/${id}`} target="_blank"><CounterClockwiseClockIcon /> View in History</Link>
    </Button>
  )
}

function ResultPane({ result, off }: { result: FlowTestResult; off: SwitchedOff }) {
  const bodyBytes = useMemo(
    () => (result.bodyData ? base64ToBytes(result.bodyData) : new TextEncoder().encode(result.body ?? '')),
    [result.body, result.bodyData])
  const size = bodyBytes.length
  const numbers = stepNumbers(result.steps ?? [])
  const matched = result.methodMatched && result.pathMatched
  return (
    <Tabs.Root defaultValue="body" style={{ display: 'flex', flexDirection: 'column', minHeight: 0, flexGrow: 1 }}>
      <Flex gap="3" align="center" px="4" pt="4" wrap="wrap">
        <Badge size="2" color={statusColor(result.statusCode)} variant="soft" style={{ fontFamily: 'var(--code-font-family)' }}>{result.statusCode}</Badge>
        <Text size="1" color="gray">{result.durationMs.toFixed(1)} ms</Text>
        <Text size="1" color="gray">{size} B</Text>
        {result.branchName && (
          <Text size="2">Branch {result.branchIndex! + 1}, {result.branchName}</Text>
        )}
        <Box ml="auto"><HistoryLink id={result.historyId} /></Box>
      </Flex>
      {result.flowName && (result.usualFlowName || off) && (
        <Box px="4" pt="3"><RoutingNote usualFlow={result.usualFlowName} off={off} /></Box>
      )}
      {result.connectionClosed && (
        <Box px="4" pt="3">
          <ConnectionClosedNote />
        </Box>
      )}
      {!matched && (
        <Box px="4" pt="3">
          <Callout.Root color="orange" size="1">
            <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
            <Callout.Text>
              {!result.methodMatched && 'The method does not match this flow. '}
              {!result.pathMatched && 'The path does not match the flow’s path template. '}
              Below is what the caller gets.
            </Callout.Text>
          </Callout.Root>
        </Box>
      )}
      {matched && !result.branchName && (
        <Box px="4" pt="3">
          <Callout.Root color="orange" size="1">
            <Callout.Text>No branch applied, and the Catch-all is off. Without {FLOW_ID_HEADER}, a real request would go on to the next flow that matches.</Callout.Text>
          </Callout.Root>
        </Box>
      )}
      {result.steps.some((s) => s.success && s.problems?.length) && <Box px="4" pt="3" flexShrink="0" className="spec-problems-short"><SpecMismatch steps={result.steps} size="1" /></Box>}
      <Tabs.List mt="3" size="2" style={{ flexShrink: 0 }}>
        <Tabs.Trigger value="body">Body</Tabs.Trigger>
        <Tabs.Trigger value="headers">Headers ({Object.keys(result.headers).length})</Tabs.Trigger>
        <Tabs.Trigger value="trace">Trace ({result.steps.length})</Tabs.Trigger>
      </Tabs.List>
      {/* The body and headers use the whole panel and scroll inside their own box. */}
      <Tabs.Content value="body" className="fill-tab">
        <BodyViewer bytes={bodyBytes} size={bodyBytes.length} fileName="test-response" expandTitle="Response body" maxHeight="none"
          contentType={Object.entries(result.headers).find(([k]) => k.toLowerCase() === 'content-type')?.[1] ?? null} />
      </Tabs.Content>
      <Tabs.Content value="headers" className="fill-tab">
        <HeaderTable headers={result.headers} maxHeight="100%" />
      </Tabs.Content>
      <Tabs.Content value="trace" className="fill-tab-scroll">
        <ScrollArea type="auto" scrollbars="vertical" className="fit-width" style={{ flexGrow: 1 }}>
          <Box p="4">
            <Flex direction="column" gap="2">
              {Object.keys(result.route).length > 0 && (
                <Text size="1" color="gray">
                  Route values: {Object.entries(result.route).map(([k, v]) => `${k}=${v}`).join(', ')}
                </Text>
              )}
              {result.steps.length === 0 && <Text size="2" color="gray">No processors ran.</Text>}
              {result.storeOutcome && <Text size="1" color="gray">Store transaction: {result.storeOutcome}</Text>}
              {result.steps.map((step, i) => (
                <Box key={i} px="3" py="2" className="nested-step" style={{ '--depth': step.depth ?? 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' } as CSSProperties}>
                  <Flex gap="2" align="center">
                    <StepIcon step={step} />
                    <Text size="2" weight="medium" style={{ flexGrow: 1 }}>{numbers[i]}. {step.name}</Text>
                    {!step.skipped && step.statusCode !== null && <Badge color={statusColor(step.statusCode)}>{step.statusCode}</Badge>}
                    <Text size="1" color="gray">{step.durationMs.toFixed(1)} ms</Text>
                  </Flex>
                  {step.note && <Text as="p" size="1" color="gray" mt="1">{step.note}</Text>}
                  {step.error && <Text as="p" size="1" color="red" mt="1">{step.error}</Text>}
                  {step.body && (
                    <pre className="code-block" style={{ marginTop: 8, maxHeight: 240, fontSize: 12 }}>{step.body}</pre>
                  )}
                </Box>
              ))}
            </Flex>
          </Box>
        </ScrollArea>
      </Tabs.Content>
    </Tabs.Root>
  )
}

/** Loads the flow's example request into a dialog, rendering its templates (fake data) on the server first. */
export function useExample(flow: FlowInput, setDraft: (draft: Draft) => void) {
  const [loading, setLoading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const stored = flow.exampleRequest
  const has = !isEmptyExample(stored)
  const fallbackMethod = flow.method === 'ANY' ? 'GET' : flow.method
  const load = async () => {
    if (!stored || !has) return
    setLoading(true)
    setError(null)
    try {
      const rendered = await api.renderExample(stored)
      const draft = fromTestRequest(rendered, fallbackMethod)
      // The method is fixed by the flow unless it answers ANY.
      setDraft(flow.method === 'ANY' ? draft : { ...draft, method: flow.method })
    } catch (e) {
      setError(`We couldn't build the example: ${e instanceof Error ? e.message : String(e)}`)
    } finally {
      setLoading(false)
    }
  }
  return { has, load, loading, error }
}
