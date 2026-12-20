import { useCallback, useEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Badge, Box, Button, Callout, Code, DataList, Dialog, DropdownMenu, Flex, Heading, IconButton, Spinner, Table, Tabs, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  ArrowDownIcon, ArrowLeftIcon, ArrowUpIcon, ChevronDownIcon, ChevronLeftIcon, ChevronRightIcon, CopyIcon,
  ExclamationTriangleIcon, InfoCircledIcon, LockClosedIcon, LockOpen1Icon, PlusIcon, ReloadIcon,
} from '@radix-ui/react-icons'
import { ApiError, api } from '../api'
import { base64ToBytes, decodeLossy, tryDecodeUtf8 } from '../body'
import { BodyViewer } from '../components/BodyViewer'
import { ErrorCallout } from '../components/Page'
import { methodColor, statusColor } from '../format'
import { asCurl, asPowerShell } from './copyAs'
import { flowFromSession, flowProblem } from './flowFromSession'
import {
  formatBytes, formatDuration, trafficApi, trafficUrls, type TrafficBody, type TrafficDetail, type TrafficFilter,
  type TrafficFrame, type TrafficHeader,
} from './trafficApi'

/** One recorded session: overview, request, response and frames. */
export function SessionView({ id, filter, keep }: { id: string; filter: TrafficFilter; keep: string }) {
  const session = useQuery({
    queryKey: ['traffic-session', id, filter],
    queryFn: () => trafficApi.session(id, filter),
    // Keep an open session (a long download, a socket, an event stream) moving.
    refetchInterval: (q) => (q.state.data?.state === 'open' ? 1500 : false),
  })

  if (session.isPending) return <Flex justify="center" p="6"><Spinner size="3" /></Flex>
  if (session.isError) return <Box p="5"><ErrorCallout>{session.error.message}</ErrorCallout></Box>
  const data = session.data
  const hasFrames = data.upgrade === 'websocket' || data.upgrade === 'sse'

  return (
    <>
      <div className="traffic-reader-head">
        <Flex justify="between" align="center" gap="2" mb="3">
          <Button variant="ghost" color="gray" size="2" asChild className="inbox-back">
            <Link to={`/traffic${keep}`}><ArrowLeftIcon /> All traffic</Link>
          </Button>
          <Box flexGrow="1" />
          <Tooltip content="Newer">
            <IconButton variant="ghost" color="gray" aria-label="Newer" disabled={!data.newerId} asChild={!!data.newerId}>
              {data.newerId ? <Link to={`/traffic/${data.newerId}${keep}`}><ChevronLeftIcon /></Link> : <ChevronLeftIcon />}
            </IconButton>
          </Tooltip>
          <Tooltip content="Older">
            <IconButton variant="ghost" color="gray" aria-label="Older" disabled={!data.olderId} asChild={!!data.olderId}>
              {data.olderId ? <Link to={`/traffic/${data.olderId}${keep}`}><ChevronRightIcon /></Link> : <ChevronRightIcon />}
            </IconButton>
          </Tooltip>
        </Flex>

        <Flex align="center" gap="2" wrap="wrap" mb="2">
          {data.method && <Badge color={methodColor(data.method)} variant="soft" size="2">{data.method}</Badge>}
          {data.statusCode !== null && (
            <Badge color={statusColor(data.statusCode)} variant="soft" size="2">{data.statusCode} {data.reasonPhrase ?? ''}</Badge>
          )}
          <KindBadge kind={data.kind} />
          {data.upgrade && <Badge color="violet" variant="soft">{data.upgrade === 'sse' ? 'Server-sent events' : data.upgrade === 'websocket' ? 'WebSocket' : data.upgrade}</Badge>}
          {data.state === 'open' && <Badge color="blue" variant="soft"><Spinner size="1" /> Open</Badge>}
        </Flex>
        <Heading as="h2" size="4" className="traffic-url">{data.url ?? `${data.host}:${data.port}`}</Heading>
        <Actions data={data} />
        {data.error && (
          <Callout.Root color="red" size="1" mt="3">
            <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
            <Callout.Text>{data.error}</Callout.Text>
          </Callout.Root>
        )}
      </div>

      <Tabs.Root defaultValue="overview" className="traffic-reader-tabs">
        <Tabs.List size="2">
          <Tabs.Trigger value="overview">Overview</Tabs.Trigger>
          {data.kind !== 'tunnel' && <Tabs.Trigger value="request">Request</Tabs.Trigger>}
          {data.kind !== 'tunnel' && <Tabs.Trigger value="response">Response</Tabs.Trigger>}
          {hasFrames && <Tabs.Trigger value="frames">Frames <Badge size="1" ml="1" radius="full">{data.frameCount}</Badge></Tabs.Trigger>}
        </Tabs.List>
        <Tabs.Content value="overview" className="traffic-tab-body"><Overview data={data} /></Tabs.Content>
        <Tabs.Content value="request" className="traffic-tab-body">
          <Message id={data.id} part="request" headers={data.requestHeaders} body={data.requestBody} />
        </Tabs.Content>
        <Tabs.Content value="response" className="traffic-tab-body">
          <Message id={data.id} part="response" headers={data.responseHeaders} body={data.responseBody} />
        </Tabs.Content>
        {hasFrames && (
          <Tabs.Content value="frames" className="traffic-tab-body">
            <Frames key={data.id} id={data.id} open={data.state === 'open'} sse={data.upgrade === 'sse'} />
          </Tabs.Content>
        )}
      </Tabs.Root>
    </>
  )
}

export function KindBadge({ kind }: { kind: TrafficDetail['kind'] }) {
  switch (kind) {
    case 'https': return <Badge color="amber" variant="soft"><LockOpen1Icon /> Decrypted HTTPS</Badge>
    case 'tunnel': return <Badge color="gray" variant="soft"><LockClosedIcon /> Encrypted tunnel</Badge>
    case 'replay': return <Badge color="indigo" variant="soft"><ReloadIcon /> Replay</Badge>
    default: return <Badge color="gray" variant="soft">HTTP</Badge>
  }
}

function Actions({ data }: { data: TrafficDetail }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [copied, setCopied] = useState<string | null>(null)
  const replay = useMutation({
    mutationFn: () => trafficApi.replay(data.id),
    onSuccess: (result) => {
      queryClient.invalidateQueries({ queryKey: ['traffic'] })
      navigate(`/traffic/${result.id}`)
    },
  })
  const replayable = data.kind !== 'tunnel' && data.method !== 'CONNECT' && data.upgrade !== 'websocket'
  const copy = (label: string, text: string) => {
    navigator.clipboard.writeText(text)
    setCopied(label)
    window.setTimeout(() => setCopied(null), 1500)
  }

  return (
    <Flex direction="column" gap="2" mt="3">
      <Flex gap="2" wrap="wrap">
        <Tooltip content={replayable ? 'Send this request again, straight to the server' : "There's no request we can send again"}>
          <Button variant="soft" disabled={!replayable} loading={replay.isPending} onClick={() => replay.mutate()}>
            <ReloadIcon /> Replay
          </Button>
        </Tooltip>
        <DropdownMenu.Root>
          <DropdownMenu.Trigger disabled={!replayable}>
            <Button variant="soft" color="gray"><CopyIcon /> {copied ? `Copied ${copied}` : 'Copy as'} <ChevronDownIcon /></Button>
          </DropdownMenu.Trigger>
          <DropdownMenu.Content>
            <DropdownMenu.Item onSelect={() => copy('cURL', asCurl(data))}>cURL (bash)</DropdownMenu.Item>
            <DropdownMenu.Item onSelect={() => copy('PowerShell', asPowerShell(data))}>PowerShell</DropdownMenu.Item>
            <DropdownMenu.Item onSelect={() => copy('URL', data.url ?? '')}>URL</DropdownMenu.Item>
          </DropdownMenu.Content>
        </DropdownMenu.Root>
        <CreateFlowDialog data={data} />
      </Flex>
      {replay.error && <ErrorCallout>{replay.error.message}</ErrorCallout>}
    </Flex>
  )
}

/** Turns the exchange into a mock: same method and path, answering with what the real server said. */
function CreateFlowDialog({ data }: { data: TrafficDetail }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const problem = flowProblem(data)
  const built = useMemo(() => (problem ? null : flowFromSession(data)), [data, problem])
  // The recorded path is only a starting point: "/" or the admin path can't be mocked, so it can be changed here.
  const [path, setPath] = useState('')
  const create = useMutation({
    mutationFn: () => api.createFlow({ ...built!.flow, pathTemplate: path.trim() }),
    onSuccess: (flow) => {
      queryClient.invalidateQueries({ queryKey: ['flows'] })
      navigate(`/flows/${flow.id}`)
    },
  })
  const fieldErrors = create.error instanceof ApiError ? create.error.errors : {}
  const pathError = fieldErrors.pathTemplate?.join(' ')
  const otherErrors = Object.entries(fieldErrors).filter(([key]) => key !== 'pathTemplate').flatMap(([, messages]) => messages)
  const otherError = create.error && (create.error instanceof ApiError && Object.keys(fieldErrors).length > 0
    ? (otherErrors.length > 0 ? otherErrors.join(' ') : null)
    : create.error.message)

  return (
    <Dialog.Root onOpenChange={(open) => { create.reset(); if (open && built) setPath(built.flow.pathTemplate) }}>
      <Tooltip content={problem ?? 'Make a mock flow that answers like this'}>
        <Dialog.Trigger disabled={!!problem}>
          <Button variant="soft" color="green" disabled={!!problem}><PlusIcon /> Create flow from this</Button>
        </Dialog.Trigger>
      </Tooltip>
      {built && (
        <Dialog.Content maxWidth="520px">
          <Dialog.Title>Create a flow from this call?</Dialog.Title>
          <Dialog.Description size="2" color="gray" mb="4">
            We'll add a flow that answers like the real server did, then open it so you can change it.
          </Dialog.Description>
          <DataList.Root size="2">
            <DataList.Item>
              <DataList.Label minWidth="110px">Matches</DataList.Label>
              <DataList.Value>
                <Flex direction="column" gap="1" width="100%">
                  <TextField.Root
                    value={path}
                    onChange={(e) => { setPath(e.target.value); if (create.error) create.reset() }}
                    color={pathError ? 'red' : undefined}
                    aria-label="Path"
                    aria-invalid={!!pathError}
                  >
                    <TextField.Slot><Code variant="ghost">{built.flow.method}</Code></TextField.Slot>
                  </TextField.Root>
                  {pathError && <Text size="1" color="red">{pathError}</Text>}
                </Flex>
              </DataList.Value>
            </DataList.Item>
            <DataList.Item>
              <DataList.Label minWidth="110px">Answers with</DataList.Label>
              <DataList.Value>
                <Text size="2">
                  {String((built.flow.branches[0].processors[0].settings as { statusCode: number }).statusCode)}
                  {data.responseBody.contentType ? `, ${data.responseBody.contentType}` : ''}
                  {built.flow.branches[0].processors.length > 1 ? ', and the same body' : ''}
                </Text>
              </DataList.Value>
            </DataList.Item>
          </DataList.Root>
          {built.note && (
            <Callout.Root color="gray" size="1" mt="4">
              <Callout.Icon><InfoCircledIcon /></Callout.Icon>
              <Callout.Text>{built.note}</Callout.Text>
            </Callout.Root>
          )}
          {otherError && <Box mt="4"><ErrorCallout>{otherError}</ErrorCallout></Box>}
          <Flex gap="3" mt="5" justify="end">
            <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
            <Button color="green" loading={create.isPending} disabled={!path.trim()} onClick={() => create.mutate()}><PlusIcon /> Create flow</Button>
          </Flex>
        </Dialog.Content>
      )}
    </Dialog.Root>
  )
}

function Overview({ data }: { data: TrafficDetail }) {
  const rows: [string, React.ReactNode][] = [
    ['Started', new Date(data.startedAt).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'medium' })],
    ['Source', data.clientIp ? <Code variant="ghost">{data.clientIp}{data.clientPort ? `:${data.clientPort}` : ''}</Code> : '–'],
    ['Host', <Code variant="ghost">{data.host}:{data.port}</Code>],
    ['Destination', data.serverIp ? <Code variant="ghost">{data.serverIp}</Code> : 'Not connected'],
    ['Protocol', data.httpVersion ?? (data.kind === 'tunnel' ? 'TLS (not decrypted)' : '–')],
    ['Sent', formatBytes(data.bytesSent)],
    ['Received', formatBytes(data.bytesReceived)],
  ]
  const timings: [string, number | null][] = [
    ['Connect', data.connectMs],
    ['TLS handshake', data.tlsMs],
    ['First byte', data.timeToFirstByteMs],
    ['Total', data.durationMs],
  ]
  const total = Math.max(1, data.durationMs ?? data.timeToFirstByteMs ?? 1)

  return (
    <Flex direction="column" gap="5">
      {data.kind === 'tunnel' && (
        <Callout.Root color="gray" size="1">
          <Callout.Icon><LockClosedIcon /></Callout.Icon>
          <Callout.Text>
            We passed this HTTPS connection through without decrypting it, so all we know is where it went, how long it
            stayed open and how much it carried. Turn on <Text weight="medium">Decrypt HTTPS</Text> and send it again to see
            the requests inside.
          </Callout.Text>
        </Callout.Root>
      )}
      <DataList.Root size="2">
        {rows.map(([label, value]) => (
          <DataList.Item key={label}>
            <DataList.Label minWidth="120px">{label}</DataList.Label>
            <DataList.Value>{value}</DataList.Value>
          </DataList.Item>
        ))}
      </DataList.Root>
      <Box>
        <Text as="div" size="2" weight="medium" mb="2">Timing</Text>
        <Flex direction="column" gap="2">
          {timings.filter(([, ms]) => ms !== null).map(([label, ms]) => (
            <Flex key={label} align="center" gap="3">
              <Text size="2" color="gray" style={{ width: 120, flexShrink: 0 }}>{label}</Text>
              <div className="traffic-timing-track">
                <div className="traffic-timing-bar" style={{ width: `${Math.min(100, Math.max(1, ((ms ?? 0) / total) * 100))}%` }} />
              </div>
              <Text size="2" style={{ width: 90, textAlign: 'right', flexShrink: 0 }}>{formatDuration(ms)}</Text>
            </Flex>
          ))}
          {data.connectMs === null && data.kind !== 'replay' && data.serverIp && (
            <Text size="1" color="gray">Sent on a connection that was already open, so there was no connect or handshake time.</Text>
          )}
        </Flex>
      </Box>
    </Flex>
  )
}

function HeaderList({ headers }: { headers: TrafficHeader[] }) {
  if (headers.length === 0) return <Text as="p" size="2" color="gray">No headers.</Text>
  return (
    <Box className="traffic-headers">
      <Table.Root size="1">
        <Table.Header className="traffic-sticky">
          <Table.Row>
            <Table.ColumnHeaderCell width="34%">Name</Table.ColumnHeaderCell>
            <Table.ColumnHeaderCell>Value</Table.ColumnHeaderCell>
          </Table.Row>
        </Table.Header>
        <Table.Body>
          {headers.map((h, i) => (
            <Table.Row key={i}>
              <Table.Cell><Text size="1" color="gray">{h.name}</Text></Table.Cell>
              <Table.Cell><Code variant="ghost" size="1" style={{ wordBreak: 'break-all' }}>{h.value}</Code></Table.Cell>
            </Table.Row>
          ))}
        </Table.Body>
      </Table.Root>
    </Box>
  )
}

function Message({ id, part, headers, body }: { id: string; part: 'request' | 'response'; headers: TrafficHeader[]; body: TrafficBody }) {
  const bytes = useMemo(() => base64ToBytes(body.data), [body.data])
  return (
    <Flex direction="column" gap="4">
      <Box>
        <Text as="div" size="2" weight="medium" mb="2">Headers <Text color="gray" weight="regular">({headers.length})</Text></Text>
        <HeaderList headers={headers} />
      </Box>
      <Box>
        <Flex align="center" gap="2" mb="2">
          <Text size="2" weight="medium">Body</Text>
          {body.decoded && <Badge size="1" color="gray" variant="soft">Decoded from {body.encoding}</Badge>}
          {!body.decoded && body.encoding && body.encoding !== 'identity' && body.data && (
            <Badge size="1" color="amber" variant="soft">Still {body.encoding}-encoded</Badge>
          )}
        </Flex>
        {body.size === 0 && !body.data
          ? <Text as="p" size="2" color="gray">Empty body.</Text>
          : (
            <BodyViewer bytes={bytes} size={body.size} contentType={body.contentType} truncated={body.truncated}
              downloadUrl={trafficUrls.body(id, part)} fileName={`${part}-body`} maxHeight={480}
              expandTitle={part === 'request' ? 'Request body' : 'Response body'} />
          )}
      </Box>
    </Flex>
  )
}

/** Frames per request; the server sends at most this many at once. */
const FramePage = 2000

/**
 * Frames, fetched in pages after the last one we have: a long WebSocket session shows its first page with a
 * "Show more" button, and an open one only asks for frames newer than the last, never the whole list again.
 */
function useFrames(id: string, open: boolean) {
  const [items, setItems] = useState<TrafficFrame[]>([])
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(true)
  const [more, setMore] = useState(false)
  const after = useRef<number | undefined>(undefined)
  const busy = useRef(false)

  const fetchNext = useCallback(async () => {
    if (busy.current) return
    busy.current = true
    try {
      const page = await trafficApi.frames(id, after.current)
      if (page.items.length > 0) {
        after.current = page.items[page.items.length - 1].sequence
        setItems((previous) => [...previous, ...page.items])
      }
      setMore(page.items.length >= FramePage)
      setError(null)
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      busy.current = false
      setLoading(false)
    }
  }, [id])

  useEffect(() => { void fetchNext() }, [fetchNext])
  useEffect(() => {
    // While the session is open and we've caught up, poll for new frames only.
    if (!open || more) return
    const timer = setInterval(() => void fetchNext(), 1500)
    return () => clearInterval(timer)
  }, [open, more, fetchNext])

  return { items, error, loading, more, fetchNext }
}

function Frames({ id, open, sse }: { id: string; open: boolean; sse: boolean }) {
  const { items, error, loading, more, fetchNext } = useFrames(id, open)
  if (loading) return <Flex justify="center" p="6"><Spinner /></Flex>
  if (error && items.length === 0) return <ErrorCallout>{error}</ErrorCallout>
  if (items.length === 0) {
    return <Text size="2" color="gray">{open ? 'Nothing yet. Frames appear here as they pass.' : 'No frames were sent.'}</Text>
  }
  return (
    <div className="traffic-frames" role="list" aria-label={sse ? 'Events' : 'Frames'}>
      {items.map((f) => <FrameRow key={f.id} frame={f} />)}
      {error && <ErrorCallout>{error}</ErrorCallout>}
      {more && (
        <Flex justify="center" p="3">
          <Button variant="soft" onClick={() => void fetchNext()}>Show more</Button>
        </Flex>
      )}
    </div>
  )
}

function FrameRow({ frame }: { frame: TrafficFrame }) {
  const bytes = base64ToBytes(frame.data)
  const text = frame.type === 'binary' ? null : tryDecodeUtf8(bytes)
  const sent = frame.direction === 'sent'
  return (
    <div className="traffic-frame" role="listitem" data-direction={frame.direction}>
      <Flex align="center" gap="2" mb="1">
        {sent ? <ArrowUpIcon color="var(--green-10)" aria-label="Sent" /> : <ArrowDownIcon color="var(--blue-10)" aria-label="Received" />}
        <Badge size="1" color={sent ? 'green' : 'blue'} variant="soft">{frame.type}</Badge>
        <Text size="1" color="gray">{new Date(frame.at).toLocaleTimeString(undefined, { hour12: false })}.{String(new Date(frame.at).getMilliseconds()).padStart(3, '0')}</Text>
        <Text size="1" color="gray">{formatBytes(frame.size)}{frame.truncated ? ', cut short' : ''}</Text>
      </Flex>
      {bytes.length > 0 && <pre className="traffic-frame-body">{text ?? decodeLossy(bytes)}</pre>}
    </div>
  )
}
