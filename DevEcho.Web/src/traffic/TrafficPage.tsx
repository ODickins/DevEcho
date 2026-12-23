import { useEffect, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useLiveHead } from '../liveList'
import {
  Badge, Box, Button, Callout, Code, Dialog, Flex, Heading, IconButton, Spinner, Switch, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  ArrowRightIcon, CopyIcon, Cross2Icon, ExclamationTriangleIcon, GlobeIcon, LightningBoltIcon, LockClosedIcon, LockOpen1Icon,
  MagnifyingGlassIcon, MixerHorizontalIcon, ReloadIcon, TrashIcon,
} from '@radix-ui/react-icons'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { ErrorCallout } from '../components/Page'
import { methodColor, statusColor } from '../format'
import { ConnectionPopover, ConnectionSettings, DecryptControl, formatCountdown, HostsDialog, ListenerBadge, useRemaining } from './TrafficControls'
import { SessionView } from './SessionView'
import { canReplay, formatBytes, formatDuration, pathOf, trafficApi, type TrafficFilter, type TrafficInfo, type TrafficSummary } from './trafficApi'
import '../mail/inbox.css'
import './traffic.css'

const FILTERS: { key: keyof TrafficFilter; param: string; label: string; placeholder: string }[] = [
  { key: 'host', param: 'host', label: 'Host', placeholder: 'Host' },
  { key: 'clientIp', param: 'src', label: 'Source IP', placeholder: 'Source IP' },
  { key: 'serverIp', param: 'dst', label: 'Destination IP', placeholder: 'Destination IP' },
]

/** The debugging proxy: every call apps send through us, live, newest first. */
export function TrafficPage() {
  const { id } = useParams()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  const [live, setLive] = useState(true)

  // Filters live in the URL, so a session link and Newer/Older keep them. Typing updates it after a short pause.
  const filter: TrafficFilter = Object.fromEntries(FILTERS.map((f) => [f.key, params.get(f.param) ?? ''])) as TrafficFilter
  const [text, setText] = useState<TrafficFilter>(filter)
  const filterKey = JSON.stringify(filter)
  useEffect(() => setText(JSON.parse(filterKey)), [filterKey])
  useEffect(() => {
    if (JSON.stringify(text) === filterKey) return
    const timer = window.setTimeout(() => setParams(toParams(text), { replace: true }), 250)
    return () => window.clearTimeout(timer)
  }, [text, filterKey, setParams])

  const keep = params.toString() ? `?${params.toString()}` : ''
  const filtered = FILTERS.some((f) => !!filter[f.key]?.trim())

  const info = useQuery({ queryKey: ['traffic-info'], queryFn: trafficApi.info, refetchInterval: 10000 })
  const sessions = useInfiniteQuery({
    queryKey: ['traffic', filter],
    queryFn: ({ pageParam }) => trafficApi.list(filter, pageParam),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.nextBeforeId ?? undefined,
  })
  // Live: poll the first page only and merge it in, however far down the list has been scrolled.
  useLiveHead(['traffic', filter], () => trafficApi.list(filter), live ? 2000 : false)
  const clear = useMutation({
    mutationFn: trafficApi.clear,
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ['traffic'] })
      navigate(`/traffic${keep}`)
    },
  })

  const replay = useMutation({
    mutationFn: trafficApi.replay,
    onSuccess: (result) => {
      queryClient.invalidateQueries({ queryKey: ['traffic'] })
      navigate(`/traffic/${result.id}`)
    },
  })
  const rowMenu = (row: TrafficSummary): MenuEntry[] => [
    { label: 'Replay', icon: <ReloadIcon />, disabled: !canReplay(row), onSelect: () => replay.mutate(row.id) },
    row.host !== filter.host
      && { label: 'Only show this host', icon: <MixerHorizontalIcon />, onSelect: () => setParams(toParams({ ...text, host: row.host }), { replace: true }) },
    'separator',
    { label: 'Copy URL', icon: <CopyIcon />, disabled: !row.url, onSelect: () => copyText(row.url ?? '') },
    { label: 'Copy host', icon: <CopyIcon />, onSelect: () => copyText(row.host) },
  ]

  const rows = sessions.data?.pages.flatMap((p) => p.items) ?? []
  const first = sessions.data?.pages[0]
  const empty = !!first && first.total === 0 && !filtered

  return (
    <div className="inbox-page">
      <Flex justify="between" align="center" gap="4" wrap="wrap">
        <Flex direction="column" gap="1" style={{ minWidth: 0, flex: '1 1 320px' }}>
          <Flex align="center" gap="3">
            <Heading as="h1" size="6" weight="bold" style={{ letterSpacing: '-0.01em' }}>Traffic</Heading>
            <ListenerBadge info={info.data} />
          </Flex>
          <Text size="2" color="gray">
            Point your app's HTTP proxy at us and every call it makes shows up here, as it happens.
          </Text>
        </Flex>
        <Flex gap="3" align="center" wrap="wrap">
          <ConnectionPopover info={info.data} />
          <HostsDialog info={info.data} />
          <DecryptControl info={info.data} />
        </Flex>
      </Flex>

      <DecryptBanner info={info.data} />
      {info.data?.error && <ErrorCallout>{info.data.error}</ErrorCallout>}
      {sessions.isError && <ErrorCallout>{sessions.error.message}</ErrorCallout>}
      {clear.error && <ErrorCallout>{clear.error.message}</ErrorCallout>}
      {replay.error && <ErrorCallout>{replay.error.message}</ErrorCallout>}

      <div className="inbox-client">
        <div className="inbox-toolbar">
          <div className="traffic-filters">
            {FILTERS.map((f) => (
              <TextField.Root key={f.key} placeholder={f.placeholder} aria-label={`Filter by ${f.label.toLowerCase()}`}
                value={text[f.key] ?? ''} onChange={(e) => setText({ ...text, [f.key]: e.target.value })}>
                <TextField.Slot>{f.key === 'host' ? <MagnifyingGlassIcon /> : <Text size="1" color="gray">{f.key === 'clientIp' ? 'from' : 'to'}</Text>}</TextField.Slot>
                {text[f.key] && (
                  <TextField.Slot>
                    <IconButton size="1" variant="ghost" color="gray" aria-label={`Clear ${f.label.toLowerCase()}`}
                      onClick={() => setText({ ...text, [f.key]: '' })}><Cross2Icon /></IconButton>
                  </TextField.Slot>
                )}
              </TextField.Root>
            ))}
          </div>
          <Flex gap="3" align="center" ml="auto">
            {first && (
              <Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }}>
                {filtered ? `${first.total} found` : `${first.total} call${first.total === 1 ? '' : 's'}`}
              </Text>
            )}
            <Text as="label" size="2">
              <Flex gap="2" align="center"><Switch size="1" checked={live} onCheckedChange={setLive} /> Live</Flex>
            </Text>
            <Tooltip content="Refresh now">
              <IconButton variant="ghost" color="gray" aria-label="Refresh" onClick={() => sessions.refetch()}
                loading={sessions.isRefetching && !live}>
                <ReloadIcon />
              </IconButton>
            </Tooltip>
            <Dialog.Root>
              <Tooltip content="Clear all traffic">
                <Dialog.Trigger>
                  <IconButton variant="ghost" color="red" aria-label="Clear all traffic" disabled={empty || !first}>
                    <TrashIcon />
                  </IconButton>
                </Dialog.Trigger>
              </Tooltip>
              <Dialog.Content maxWidth="440px">
                <Dialog.Title>Clear all traffic?</Dialog.Title>
                <Dialog.Description size="2">This deletes every recorded call, not only the ones these filters show. It can't be undone.</Dialog.Description>
                <Flex gap="3" mt="5" justify="end">
                  <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
                  <Dialog.Close><Button color="red" onClick={() => clear.mutate()}>Clear traffic</Button></Dialog.Close>
                </Flex>
              </Dialog.Content>
            </Dialog.Root>
          </Flex>
        </div>

        <div className="inbox-panes traffic-panes" data-has-selection={id ? '' : undefined}>
          <div className="inbox-list-pane" role="list" aria-label="Recorded calls">
            {sessions.isPending ? (
              <Flex justify="center" p="6"><Spinner size="3" /></Flex>
            ) : rows.length === 0 ? (
              <ListPlaceholder filtered={filtered} onClear={() => setParams({})} />
            ) : (
              <>
                {rows.map((row) => <Row key={row.id} row={row} selected={row.id === id} keep={keep} menu={() => rowMenu(row)} />)}
                {sessions.hasNextPage && (
                  <Flex justify="center" p="3">
                    <Button variant="soft" color="gray" onClick={() => sessions.fetchNextPage()} loading={sessions.isFetchingNextPage}>
                      Load older calls
                    </Button>
                  </Flex>
                )}
              </>
            )}
          </div>

          <div className="inbox-reader-pane">
            {id ? (
              <SessionView key={id} id={id} filter={filter} keep={keep} />
            ) : empty ? (
              <EmptyReader info={info.data} />
            ) : (
              <div className="inbox-placeholder">
                <Flex direction="column" align="center" gap="3">
                  <div className="inbox-placeholder-icon"><GlobeIcon /></div>
                  <Text size="4" weight="medium">Select a call</Text>
                  <Text size="2" color="gray" style={{ maxWidth: 380 }}>
                    Pick one from the list to see its headers, bodies, timings and frames. Replay it, copy it as cURL, or
                    turn it into a mock flow.
                  </Text>
                </Flex>
              </div>
            )}
          </div>
        </div>
      </div>
    </div>
  )
}

function toParams(filter: TrafficFilter): Record<string, string> {
  const params: Record<string, string> = {}
  for (const f of FILTERS) {
    const value = filter[f.key]?.trim()
    if (value) params[f.param] = value
  }
  return params
}

function shortTime(iso: string): string {
  return new Date(iso).toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit', second: '2-digit', hour12: false })
}

function Row({ row, selected, keep, menu }: { row: TrafficSummary; selected: boolean; keep: string; menu: () => MenuEntry[] }) {
  const tunnel = row.kind === 'tunnel'
  return (
    <RightClickMenu to={`/traffic/${row.id}${keep}`} entries={menu}>
      <Link to={`/traffic/${row.id}${keep}`} className="inbox-row traffic-row" role="listitem"
        data-selected={selected ? '' : undefined} aria-current={selected ? 'true' : undefined} data-state={row.state}>
        <div className="inbox-row-body">
          <Flex justify="between" align="center" gap="2">
            <Flex align="center" gap="2" style={{ minWidth: 0 }}>
              {tunnel
                ? <Badge size="1" color="gray" variant="soft"><LockClosedIcon /> Tunnel</Badge>
                : row.method && <Badge size="1" color={methodColor(row.method)} variant="soft">{row.method}</Badge>}
              {row.state === 'open'
                ? <Spinner size="1" />
                : row.statusCode !== null && !tunnel && <Badge size="1" color={statusColor(row.statusCode)} variant="soft">{row.statusCode}</Badge>}
              {row.state === 'failed' && <ExclamationTriangleIcon color="var(--red-9)" aria-label="Failed" />}
              <Text size="2" weight="medium" truncate>{row.host}</Text>
            </Flex>
            <Text size="1" color="gray" style={{ whiteSpace: 'nowrap' }}>{formatDuration(row.durationMs)}</Text>
          </Flex>
          <Flex align="center" gap="2" mt="1">
            {row.kind === 'https' && <LockOpen1Icon color="var(--amber-10)" aria-label="Decrypted" />}
            {row.kind === 'replay' && <ReloadIcon color="var(--indigo-10)" aria-label="Replay" />}
            {row.upgrade && <LightningBoltIcon color="var(--violet-10)" aria-label={row.upgrade} />}
            <Text size="2" truncate className="traffic-path">{tunnel ? `${row.host}:${row.port}` : pathOf(row.url)}</Text>
          </Flex>
          <Flex align="center" gap="1" mt="1" className="traffic-row-meta">
            <Text size="1" color="gray">{shortTime(row.startedAt)}</Text>
            <Text size="1" color="gray" aria-hidden>·</Text>
            <Text size="1" color="gray" truncate>
              {row.clientIp ?? '?'} <ArrowRightIcon style={{ verticalAlign: 'middle' }} aria-label="to" /> {row.serverIp ?? '?'}
            </Text>
            <Box flexGrow="1" />
            <Text size="1" color="gray" style={{ whiteSpace: 'nowrap' }}>
              {formatBytes(tunnel ? row.bytesSent + row.bytesReceived : row.responseBodySize)}
            </Text>
          </Flex>
        </div>
      </Link>
    </RightClickMenu>
  )
}

function DecryptBanner({ info }: { info: TrafficInfo | undefined }) {
  const remaining = useRemaining(info)
  if (!info?.decrypting) return null
  return (
    <Callout.Root color="amber" size="1">
      <Callout.Icon><LockOpen1Icon /></Callout.Icon>
      <Callout.Text>
        We're decrypting HTTPS for another <Text weight="bold">{formatCountdown(remaining)}</Text>. We closed the tunnels that were
        already open, so apps reconnect and are read in full; apps must trust our CA or they'll refuse to connect. When the time is up we close decrypted connections and go
        back to passing HTTPS through.
      </Callout.Text>
    </Callout.Root>
  )
}

function ListPlaceholder({ filtered, onClear }: { filtered: boolean; onClear: () => void }) {
  return (
    <Flex direction="column" align="center" justify="center" gap="2" p="6" style={{ textAlign: 'center', minHeight: 240, height: '100%' }}>
      {filtered ? <MagnifyingGlassIcon width="22" height="22" color="var(--gray-9)" /> : <GlobeIcon width="22" height="22" color="var(--gray-9)" />}
      <Text size="2" weight="medium">{filtered ? 'Nothing matches these filters' : 'No calls yet'}</Text>
      <Text size="1" color="gray" style={{ maxWidth: 240 }}>
        {filtered ? 'Try part of the host name, or the start of an IP address.' : 'Calls appear here as soon as your app sends them.'}
      </Text>
      {filtered && <Button size="1" variant="soft" color="gray" mt="2" onClick={onClear}>Clear filters</Button>}
    </Flex>
  )
}

/** Drawn in the reader while nothing has been recorded: how to point an app at us. */
function EmptyReader({ info }: { info: TrafficInfo | undefined }) {
  return (
    <div className="inbox-placeholder">
      <Flex direction="column" align="center" gap="4" style={{ width: '100%', maxWidth: 540 }}>
        <div className="inbox-placeholder-icon"><GlobeIcon /></div>
        <Flex direction="column" align="center" gap="1">
          <Text size="5" weight="bold">Nothing has come through yet</Text>
          <Text size="2" color="gray" style={{ maxWidth: 440 }}>
            Set your app's proxy to the address below and send a request. Plain HTTP shows in full straight away; HTTPS
            shows as a tunnel until you turn on decryption.
          </Text>
        </Flex>
        {info && info.enabled && <div className="inbox-settings traffic-settings"><ConnectionSettings info={info} /></div>}
        {info && !info.enabled && (
          <Callout.Root color="gray" size="1">
            <Callout.Text>Our proxy is off. Turn it on with <Code>DevEcho__HttpProxy__Enabled=true</Code>.</Callout.Text>
          </Callout.Root>
        )}
        <Button variant="ghost" color="gray" asChild><Link to="/guides/http-proxy">Copy-paste examples for C#, PowerShell, Node, Python and Java</Link></Button>
      </Flex>
    </div>
  )
}
