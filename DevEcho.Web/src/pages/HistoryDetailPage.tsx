import { useMemo, useState, type CSSProperties } from 'react'
import { Link, useLocation, useNavigate, useParams, useSearchParams } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import {
  Badge, Box, Button, Callout, Card, Code, Flex, Grid, Heading, Link as RadixLink, ScrollArea, Text, Tooltip,
} from '@radix-ui/themes'
import * as Collapsible from '@radix-ui/react-collapsible'
import {
  CheckCircledIcon, ReloadIcon, ChevronDownIcon, ChevronLeftIcon, ChevronRightIcon, CrossCircledIcon,
  CounterClockwiseClockIcon, ExclamationTriangleIcon, PlusIcon,
} from '@radix-ui/react-icons'
import { api, flowToInput, historyBodyUrl, type StepLog, type StoredBody } from '../api'
import { base64ToBytes } from '../body'
import { BodyViewer } from '../components/BodyViewer'
import { HistoryFlowDialog } from '../components/HistoryFlowDialog'
import { TestDialog } from '../components/TestDialog'
import { HeaderTable } from '../components/HeaderTable'
import { SpecMismatch, StepIcon } from '../components/StepOutcome'
import { formatTime, methodColor, prettyBody, statusColor } from '../format'
import { stepNumbers } from '../flowCalls'
import { EmptyState, LoadingState, PageBody, PageHeader, SectionLabel } from '../components/Page'

/** The flow id of a request sent from the editor of a flow that has not been saved yet. */
const UNSAVED_FLOW = '00000000-0000-0000-0000-000000000000'

/** Full view of one recorded request: what came in, what went out, and how we got there. */
export function HistoryDetailPage() {
  const { id } = useParams()
  const navigate = useNavigate()
  const [params] = useSearchParams()
  const location = useLocation()
  const scope = {
    flowId: params.get('flowId') ?? undefined,
    unmatched: params.get('unmatched') === 'true' || undefined,
  }
  const scopeQuery = params.toString() ? `?${params.toString()}` : ''
  // Opened from the list: go back to the same page and filters, also after a few Newer/Older clicks.
  const listQuery = (location.state as { listQuery?: string } | null)?.listQuery
  const listUrl = listQuery !== undefined ? `/history${listQuery}` : scope.flowId ? `/history?flowId=${scope.flowId}` : '/history'

  const entry = useQuery({
    queryKey: ['history-entry', id, scope.flowId, scope.unmatched],
    queryFn: () => api.historyEntry(id!, scope),
  })
  const data = entry.data
  const numbers = useMemo(() => stepNumbers(data?.steps ?? []), [data?.steps])
  // Test and Debug can run a flow that was never saved: it has a name but no page.
  const flowId = data?.flowId === UNSAVED_FLOW ? undefined : data?.flowId
  const flow = useQuery({
    queryKey: ['flow', flowId],
    queryFn: () => api.flow(flowId!),
    enabled: !!flowId,
    retry: false,
  })

  const replay = data && flow.data ? (
    <TestDialog
      key={data.id}
      flow={{ ...flowToInput(flow.data), group: undefined }}
      initial={data}
      trigger={<Button variant="soft"><ReloadIcon /> Replay</Button>}
    />
  ) : (
    <Tooltip content={data?.flowId === UNSAVED_FLOW ? 'The flow behind this request was never saved' : data?.flowId ? 'The flow behind this request no longer exists' : 'No flow matched this request, so there is nothing to replay'}>
      <Button variant="soft" disabled><ReloadIcon /> Replay</Button>
    </Tooltip>
  )

  const [creating, setCreating] = useState(false)
  const callback = data?.kind === 'callback'
  const createFlow = (
    <Tooltip content={callback ? 'We made this call ourselves, so there is no incoming request to answer' : 'Make a flow that answers this request'}>
      <Button color="green" variant={data && !data.flowId ? 'solid' : 'soft'} disabled={!data || callback} onClick={() => setCreating(true)}>
        <PlusIcon /> Create flow from this
      </Button>
    </Tooltip>
  )

  const actions = (
    <>
      <Flex gap="1">
        <Button variant="outline" color="gray" highContrast disabled={!data?.newerId}
          onClick={() => navigate(`/history/${data!.newerId}${scopeQuery}`, { state: location.state })}>
          <ChevronLeftIcon /> Newer
        </Button>
        <Button variant="outline" color="gray" highContrast disabled={!data?.olderId}
          onClick={() => navigate(`/history/${data!.olderId}${scopeQuery}`, { state: location.state })}>
          Older <ChevronRightIcon />
        </Button>
      </Flex>
      {replay}
      {createFlow}
      {data && <HistoryFlowDialog key={data.id} id={data.id} matched={!!data.flowId} open={creating} onOpenChange={setCreating} />}
    </>
  )

  return (
    <PageBody>
      {entry.isPending && (
        <>
          <PageHeader crumbs={[{ label: 'History', to: listUrl }]} title={`Request #${id}`} />
          <LoadingState label="Loading request…" />
        </>
      )}
      {entry.isError && (
        <>
          <PageHeader crumbs={[{ label: 'History', to: listUrl }]} title={`Request #${id}`} />
          <Card size={{ initial: '2', sm: '3' }}>
            <EmptyState icon={<CounterClockwiseClockIcon />}
              title={entry.error.message.startsWith('404') ? 'This request is no longer in history' : 'We could not load this request'}
              action={<Button asChild variant="soft"><Link to={listUrl}>Back to history</Link></Button>}>
              {entry.error.message.startsWith('404') ? 'Retention may have removed it, or history was cleared.' : entry.error.message}
            </EmptyState>
          </Card>
        </>
      )}

        {data && (
          <Flex direction="column" gap="5">
            <PageHeader
              crumbs={[{ label: 'History', to: listUrl }, { label: formatTime(data.timestamp) }]}
              title={
                <Flex as="span" align="center" gap="3" style={{ minWidth: 0 }}>
                  <Badge size="3" color={methodColor(data.method)} variant="soft" style={{ fontFamily: 'var(--code-font-family)' }}>{data.method}</Badge>
                  <Text truncate style={{ fontFamily: 'var(--code-font-family)', fontWeight: 500 }}>{data.path}{data.queryString ?? ''}</Text>
                </Flex>
              }
              badge={
                <Flex gap="2" align="center" flexShrink="0">
                  <Badge size="3" color={statusColor(data.statusCode)} variant="soft" style={{ fontFamily: 'var(--code-font-family)' }}>{data.statusCode}</Badge>
                  {data.kind === 'callback' && <Badge size="3" color="purple" variant="soft">Callback</Badge>}
                </Flex>
              }
              description={
                <Flex as="span" gap="2" wrap="wrap" align="center">
                  <span>{data.durationMs.toFixed(1)} ms</span>
                  <span aria-hidden>·</span>
                  <span>Flow {flowId ? <Link to={`/flows/${flowId}`}>{data.flowName}</Link> : data.flowId ? `${data.flowName} (not saved)` : 'none matched'}</span>
                  {data.branchName && <><span aria-hidden>·</span><span>Branch {data.branchName}</span></>}
                  <span aria-hidden>·</span>
                  <span>From <Code size="1" variant="ghost">{data.remoteIp ?? 'unknown'}</Code></span>
                  {data.tags.length > 0 && (
                    <>
                      <span aria-hidden>·</span>
                      {data.tags.map((tag) => (
                        <Badge key={tag} asChild size="1" color="cyan" variant="soft" radius="full">
                          <Link to={`/history?tag=${encodeURIComponent(tag)}`} style={{ textDecoration: 'none' }}>{tag}</Link>
                        </Badge>
                      ))}
                    </>
                  )}
                </Flex>
              }
              actions={actions}
              mb="0"
            />

            {data.kind === 'callback' && (
              <Callout.Root color="purple" variant="soft">
                <Callout.Text>
                  We made this call after responding.{' '}
                  {data.parentId
                    ? <>It was scheduled by <Link to={`/history/${data.parentId}`}>this request</Link>.</>
                    : 'The request that scheduled it is no longer in history.'}
                </Callout.Text>
              </Callout.Root>
            )}

            {data.callbacks.length > 0 && (
              <Card size={{ initial: '2', sm: '3' }}>
                <Heading as="h2" size="4" mb="1">Callbacks this request scheduled</Heading>
                <Flex direction="column" gap="2" mt="2">
                  {data.callbacks.map((c) => (
                    <Flex key={c.id} gap="3" align="center">
                      <Badge color={methodColor(c.method)}>{c.method}</Badge>
                      <Link to={`/history/${c.id}`}><Code variant="ghost">{c.path}{c.queryString ?? ''}</Code></Link>
                      <Badge color={statusColor(c.statusCode)}>{c.statusCode}</Badge>
                      <Text size="1" color="gray">{formatTime(c.timestamp)}</Text>
                    </Flex>
                  ))}
                </Flex>
              </Card>
            )}

            {data.error && <ErrorDetails error={data.error} />}
            <SpecMismatch steps={data.steps ?? []} />

            {/* Request above response, full width, so wide bodies have room. */}
            <Grid columns="1" gap="4">
              <MessageCard key={`req-${data.id}`} title="Request" headers={data.requestHeaders} body={data.requestBody}
                downloadUrl={historyBodyUrl(data.id, 'request')} />
              <MessageCard key={`res-${data.id}`} title="Response" headers={data.responseHeaders} body={data.responseBody}
                downloadUrl={historyBodyUrl(data.id, 'response')} />
            </Grid>

            <Card size={{ initial: '2', sm: '3' }}>
              <Heading as="h2" size="4" mb="1">How we handled it</Heading>
              <Text as="p" size="2" color="gray" mb="4">
                Each step shows the response as it stood afterwards, which is what the next step saw as <Code>previous</Code>.
              </Text>
              <Flex direction="column" gap="2">
                <TraceRow ok label="Matched flow" detail={data.flowName ?? 'No flow matched, so we returned the 404 echo'} />
                {data.flowName && <TraceRow ok label="Chose branch" detail={data.branchName ?? 'None'} />}
                {(data.steps ?? []).map((step, i) => <StepRow key={i} number={numbers[i]} step={step} />)}
              </Flex>
            </Card>
          </Flex>
        )}
    </PageBody>
  )
}

function MessageCard({ title, headers, body, downloadUrl }: {
  title: string
  headers: Record<string, string> | null
  body: StoredBody
  downloadUrl: string
}) {
  const entries = Object.entries(headers ?? {})
  const bytes = useMemo(() => base64ToBytes(body.data), [body.data])
  return (
    <Card size={{ initial: '2', sm: '3' }} style={{ display: 'flex', flexDirection: 'column', height: '100%' }}>
      <Heading as="h2" size="4" mb="4">{title}</Heading>
      <SectionLabel>Headers <Text color="gray" weight="regular">({entries.length})</Text></SectionLabel>
      <Box mb="5"><HeaderTable headers={headers} /></Box>
      <SectionLabel>Body</SectionLabel>
      <BodyViewer bytes={bytes} size={body.size} contentType={body.contentType} truncated={body.truncated}
        downloadUrl={downloadUrl} fileName={`${title.toLowerCase()}-body`} maxHeight={480} expandTitle={`${title} body`} />
    </Card>
  )
}

function BodyBlock({ body }: { body: string | null }) {
  if (!body) return <Text size="2" color="gray">Empty body.</Text>
  return <pre className="code-block">{prettyBody(body)}</pre>
}

function TraceRow({ ok, label, detail }: { ok: boolean; label: string; detail: string }) {
  return (
    <Flex gap="3" align="center" px="4" py="3" style={{ border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
      {ok ? <CheckCircledIcon color="var(--green-9)" /> : <CrossCircledIcon color="var(--red-9)" />}
      <Flex gap="1 3" wrap="wrap" style={{ minWidth: 0, flexGrow: 1 }}>
        <Text size="2" weight="medium" className="trace-label">{label}</Text>
        <Text size="2" style={{ flex: '1 1 200px', minWidth: 0 }}>{detail}</Text>
      </Flex>
    </Flex>
  )
}

function StepRow({ number, step }: { number: string; step: StepLog }) {
  const hasOutput = step.success && !step.skipped && step.statusCode !== null
  return (
    <Collapsible.Root>
      <Box className="nested-step" style={{ '--depth': step.depth ?? 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' } as CSSProperties}>
        <Collapsible.Trigger asChild disabled={!hasOutput}>
          <Flex gap="3" align="center" px="4" py="3" className={hasOutput ? 'clickable-row' : undefined}
            style={{ borderRadius: 'var(--radius-3)' }}>
            <StepIcon step={step} />
            <Text size="2" weight="medium" className="trace-label">Step {number}</Text>
            <Text size="2" style={{ flexGrow: 1 }}>
              {step.name}
              {step.note && <Text color="gray"> · {step.note}</Text>}
              {step.error && <Text color="red"> · {step.error}</Text>}
            </Text>
            {hasOutput && <Badge color={statusColor(step.statusCode!)} variant="soft">{step.statusCode}</Badge>}
            <Text size="1" color="gray">{step.durationMs.toFixed(1)} ms</Text>
            {hasOutput && <ChevronDownIcon />}
          </Flex>
        </Collapsible.Trigger>
        {hasOutput && (
          <Collapsible.Content>
            <Box p="4" style={{ borderTop: '1px solid var(--gray-a4)' }}>
              <Text as="div" size="2" weight="medium" color="gray" mb="2">Output, which the next step sees as <Code size="1">previous</Code></Text>
              {step.contentType && <Text as="p" size="1" color="gray" mb="1">Content type: {step.contentType}</Text>}
              {step.headers && Object.keys(step.headers).length > 0 && (
                <Box mb="2"><HeaderTable headers={step.headers} maxHeight={200} /></Box>
              )}
              {step.calledFlowId
                ? <CalledFlow step={step} />
                : <BodyBlock body={step.body} />}
              {step.snapshot && (
                <>
                  <Text as="div" size="2" weight="medium" color="gray" mt="4" mb="2">
                    Snapshot: <Code size="1">vars</Code>, the response so far{'store' in step.snapshot && <> and the store</>}
                  </Text>
                  <pre className="code-block">{JSON.stringify(step.snapshot, null, 2)}</pre>
                </>
              )}
            </Box>
          </Collapsible.Content>
        )}
      </Box>
    </Collapsible.Root>
  )
}

/** The flow a Call flow step ran. Its steps, listed below it, hold the bodies. */
function CalledFlow({ step }: { step: StepLog }) {
  return (
    <Text as="p" size="2">
      Called <RadixLink asChild><Link to={`/flows/${step.calledFlowId}`}>{step.calledFlow}</Link></RadixLink>. The steps below it show the body as each one left it.
    </Text>
  )
}

/** The error line, with the stack trace (for crashes) behind a toggle. */
function ErrorDetails({ error }: { error: string }) {
  const [showStack, setShowStack] = useState(false)
  const split = error.indexOf('\n\n')
  const summary = split < 0 ? error : error.slice(0, split)
  const stack = split < 0 ? null : error.slice(split + 2)
  return (
    <Callout.Root color="red">
      <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
      <Callout.Text style={{ whiteSpace: 'pre-wrap' }}>{summary}</Callout.Text>
      {stack && (
        <Box>
          <Button size="1" variant="ghost" color="red" onClick={() => setShowStack(!showStack)}>
            {showStack ? 'Hide technical details' : 'Show technical details'}
          </Button>
          {showStack && (
            <ScrollArea scrollbars="both" style={{ maxHeight: 320 }} mt="2">
              <Code size="1" variant="ghost" style={{ whiteSpace: 'pre', display: 'block' }}>{stack}</Code>
            </ScrollArea>
          )}
        </Box>
      )}
    </Callout.Root>
  )
}
