import { useCallback, useEffect, useRef, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Dialog, Badge, Box, Button, Card, Code, Flex, IconButton, Select, Switch, Table, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  CopyIcon, Cross2Icon, CounterClockwiseClockIcon, MagnifyingGlassIcon, MixerHorizontalIcon, PlusIcon, ReloadIcon, Share1Icon, TrashIcon,
} from '@radix-ui/react-icons'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'
import { Pager } from '../components/Pager'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { HistoryFlowDialog } from '../components/HistoryFlowDialog'
import { api, type HistoryFilter, type HistorySummary } from '../api'
import { formatTime, formatTimeSpan, methodColor, statusColor } from '../format'

const ALL = 'all'
const UNMATCHED = 'unmatched'

const STATUSES = ['2', '3', '4', '5']
const PAGE_SIZES = [10, 15, 25, 50, 100]
const PAGE_SIZE_KEY = 'devecho-history-page-size'

/** How many requests a page holds, remembered in this browser. */
function usePageSize() {
  const [size, setSize] = useState(() => {
    try {
      const stored = Number(localStorage.getItem(PAGE_SIZE_KEY))
      return PAGE_SIZES.includes(stored) ? stored : PAGE_SIZES[0]
    } catch {
      return PAGE_SIZES[0]
    }
  })
  const change = (next: number) => {
    setSize(next)
    try {
      localStorage.setItem(PAGE_SIZE_KEY, String(next))
    } catch {
      // Storage is blocked: the choice lasts until the page is closed.
    }
  }
  return [size, change] as const
}

export function HistoryPage() {
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  const [autoRefresh, setAutoRefresh] = useState(true)
  const [pageSize, setPageSize] = usePageSize()
  // The request a flow is being made from.
  const [creatingFrom, setCreatingFrom] = useState<HistorySummary | null>(null)

  // The filters and the page live in the address, so a list can be bookmarked and coming back from a request
  // finds it as it was.
  const flowParam = params.get('flowId') ?? ALL
  const tagParam = params.get('tag')?.trim() || undefined
  const search = params.get('q')?.trim() ?? ''
  const statusClass = STATUSES.includes(params.get('status') ?? '') ? params.get('status')! : ALL
  const errorsOnly = params.get('errors') === 'true'
  const wantedPage = Math.max(1, Math.min(1_000_000, Math.trunc(Number(params.get('page'))) || 1))
  // The newest request when we left page 1. Later pages count from it, so they hold still while requests arrive.
  const upTo = wantedPage > 1 ? params.get('upTo') ?? undefined : undefined

  /** Changes one or more filters, which starts again from page 1. */
  const setFilters = useCallback((changes: Record<string, string | undefined>, options?: { replace: boolean }) => {
    const next = new URLSearchParams(params)
    for (const [key, value] of Object.entries({ ...changes, page: undefined, upTo: undefined })) {
      if (value) next.set(key, value)
      else next.delete(key)
    }
    setParams(next, options)
  }, [params, setParams])

  // Typing updates the address after a short pause.
  const [text, setText] = useState(search)
  useEffect(() => setText((old) => (old.trim() === search ? old : search)), [search])
  useEffect(() => {
    if (text.trim() === search) return
    const timer = window.setTimeout(() => setFilters({ q: text.trim() }, { replace: true }), 250)
    return () => window.clearTimeout(timer)
  }, [text, search, setFilters])

  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  const info = useQuery({ queryKey: ['info'], queryFn: api.info })

  const filter: HistoryFilter = {
    flowId: flowParam !== ALL && flowParam !== UNMATCHED ? flowParam : undefined,
    unmatched: flowParam === UNMATCHED || undefined,
    search: search || undefined,
    status: statusClass === ALL ? undefined : Number(statusClass),
    errorsOnly: errorsOnly || undefined,
    tag: tagParam,
    upToId: upTo,
    page: wantedPage,
    take: pageSize,
  }

  const history = useQuery({
    queryKey: ['history', filter],
    queryFn: () => api.history(filter),
    // The old page stays up until the new one is in, instead of flashing a spinner.
    placeholderData: keepPreviousData,
    // New requests only ever land on page 1.
    refetchInterval: autoRefresh && wantedPage === 1 ? 3000 : false,
  })

  const total = history.data?.total ?? 0
  const pageCount = Math.max(1, Math.ceil(total / pageSize))
  // The server gives us the last page when the address asks for one past the end.
  const page = history.isPlaceholderData ? wantedPage : history.data?.page ?? wantedPage
  // The rows on screen, which are still the old page's while the next one loads.
  const from = ((history.data?.page ?? 1) - 1) * pageSize
  const listTop = useRef<HTMLDivElement>(null)
  const goToPage = (next: number) => {
    const query = new URLSearchParams(params)
    query.delete('page')
    query.delete('upTo')
    if (next > 1) {
      query.set('page', String(next))
      const newest = page === 1 ? rows[0]?.id : upTo
      if (newest) query.set('upTo', newest)
    }
    setParams(query)
    // The buttons sit under the table, so on a small screen its top can be out of view.
    if (listTop.current && listTop.current.getBoundingClientRect().top < 0) listTop.current.scrollIntoView()
  }
  // Keeps the first request of this page in view.
  const changePageSize = (next: number) => {
    setPageSize(next)
    goToPage(Math.floor(((page - 1) * pageSize) / next) + 1)
  }

  const clear = useMutation({
    mutationFn: () => api.clearHistory(filter.flowId),
    onSuccess: () => {
      setFilters({})
      return queryClient.invalidateQueries({ queryKey: ['history'] })
    },
  })

  // Passed to the detail page so its Newer/Older buttons stay within this flow filter.
  const detailScope = flowParam === ALL ? '' : flowParam === UNMATCHED ? '?unmatched=true' : `?flowId=${flowParam}`

  const rows = history.data?.items ?? []
  const rowMenu = (row: HistorySummary): MenuEntry[] => {
    // A deleted flow, or one that was never saved, has no page and can't be filtered by.
    const flow = flows.data?.find((f) => f.id === row.flowId)
    return [
      row.kind !== 'callback' && { label: 'Create flow from this', icon: <PlusIcon />, onSelect: () => setCreatingFrom(row) },
      flow && { label: 'Go to flow', icon: <Share1Icon />, to: `/flows/${flow.id}` },
      flow && flow.id !== flowParam
        && { label: 'Only show this flow', icon: <MixerHorizontalIcon />, onSelect: () => setFilters({ flowId: flow.id }) },
      'separator',
      { label: 'Copy path', icon: <CopyIcon />, onSelect: () => copyText(row.path + (row.queryString ?? '')) },
    ]
  }
  const selectedFlowName = flows.data?.find((f) => f.id === filter.flowId)?.name

  const filtered = flowParam !== ALL || !!search || statusClass !== ALL || errorsOnly || !!tagParam

  return (
    <PageBody>
      <PageHeader
        title="History"
        description={<>Every request we answered, newest first.{info.data && <> We keep them for {formatTimeSpan(info.data.historyRetention)}.</>}</>}
        actions={
          <>
            <Text as="label" size="2">
              <Flex gap="2" align="center">
                <Switch checked={autoRefresh} onCheckedChange={setAutoRefresh} /> Live
              </Flex>
            </Text>
            <Tooltip content="Refresh now">
              <IconButton variant="soft" color="gray" size="2" aria-label="Refresh" onClick={() => history.refetch()}
                loading={history.isRefetching && !autoRefresh}>
                <ReloadIcon />
              </IconButton>
            </Tooltip>
            <Dialog.Root>
              <Dialog.Trigger>
                <Button variant="soft" color="red" disabled={rows.length === 0}><TrashIcon /> Clear</Button>
              </Dialog.Trigger>
              <Dialog.Content maxWidth="440px">
                <Dialog.Title>Clear history?</Dialog.Title>
                <Dialog.Description size="2">
                  {selectedFlowName
                    ? `This deletes every recorded request for “${selectedFlowName}”.`
                    : 'This deletes every recorded request for all flows.'}
                </Dialog.Description>
                <Flex gap="3" mt="5" justify="end">
                  <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
                  <Dialog.Close><Button color="red" onClick={() => clear.mutate()}>Clear history</Button></Dialog.Close>
                </Flex>
              </Dialog.Content>
            </Dialog.Root>
          </>
        }
      />

      <Flex gap="3" align="center" wrap="wrap" mb="4">
        <Select.Root value={flowParam} onValueChange={(v) => setFilters({ flowId: v === ALL ? undefined : v })}>
          <Select.Trigger placeholder="Flow" style={{ minWidth: 220 }} aria-label="Flow" />
          <Select.Content position="popper">
            <Select.Item value={ALL}>All flows</Select.Item>
            <Select.Item value={UNMATCHED}>No flow matched</Select.Item>
            {(flows.data?.length ?? 0) > 0 && <Select.Separator />}
            {flows.data?.map((f) => <Select.Item key={f.id} value={f.id}>{f.name}</Select.Item>)}
          </Select.Content>
        </Select.Root>
        <Box flexGrow="1" maxWidth="340px" minWidth="220px">
          <TextField.Root placeholder="Search path, flow or branch" value={text} aria-label="Search history"
            onChange={(e) => setText(e.target.value)}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>
        </Box>
        <Select.Root value={statusClass} onValueChange={(v) => setFilters({ status: v === ALL ? undefined : v })}>
          <Select.Trigger style={{ minWidth: 130 }} aria-label="Status" />
          <Select.Content position="popper">
            <Select.Item value={ALL}>Any status</Select.Item>
            <Select.Item value="2">2xx success</Select.Item>
            <Select.Item value="3">3xx redirect</Select.Item>
            <Select.Item value="4">4xx client error</Select.Item>
            <Select.Item value="5">5xx server error</Select.Item>
          </Select.Content>
        </Select.Root>
        <Text as="label" size="2">
          <Flex gap="2" align="center">
            <Switch checked={errorsOnly} onCheckedChange={(on) => setFilters({ errors: on ? 'true' : undefined })} /> Processor errors only
          </Flex>
        </Text>
        {tagParam && (
          <Badge size="2" color="cyan" variant="soft" radius="full">
            Tag: {tagParam}
            <IconButton size="1" variant="ghost" color="cyan" radius="full" aria-label="Stop filtering by tag"
              onClick={() => setFilters({ tag: undefined })}>
              <Cross2Icon />
            </IconButton>
          </Badge>
        )}
      </Flex>

      {history.isError && <ErrorCallout mb="4">{history.error.message}</ErrorCallout>}
      {clear.isError && <ErrorCallout mb="4">{clear.error.message}</ErrorCallout>}

      {history.isPending ? (
        <LoadingState label="Loading history…" />
      ) : rows.length === 0 ? (
        <Card size="3">
          {filtered ? (
            <EmptyState icon={<MagnifyingGlassIcon />} title="Nothing matches these filters"
              action={<Button variant="soft" color="gray" onClick={() => { setText(''); setParams({}) }}>Clear filters</Button>}>
              Try another flow, status or search term.
            </EmptyState>
          ) : (
            <EmptyState icon={<CounterClockwiseClockIcon />} title="No requests yet"
              action={<Button asChild variant="soft"><Link to="/flows">Go to flows</Link></Button>}>
              Point your app at this server and every request we answer shows up here, matched or not.
            </EmptyState>
          )}
        </Card>
      ) : (
        <Flex ref={listTop} direction="column" gap="4" style={{ scrollMarginTop: 'var(--space-3)' }}>
          <Table.Root variant="surface" size="2">
            <Table.Header>
              <Table.Row>
                <Table.ColumnHeaderCell className="hide-sm">Time</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell>Method</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell>Path</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell className="hide-md">Flow and branch</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell>Status</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell justify="end" className="hide-sm">Duration</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell width="128px" />
              </Table.Row>
            </Table.Header>
            <Table.Body>
              {rows.map((row) => (
                <RightClickMenu key={row.id} to={`/history/${row.id}${detailScope}`} entries={() => rowMenu(row)}>
                  <Table.Row align="center">
                    <Table.Cell className="hide-sm"><Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }}>{formatTime(row.timestamp)}</Text></Table.Cell>
                    <Table.Cell>
                      <Badge color={methodColor(row.method)} variant="soft" style={{ fontFamily: 'var(--code-font-family)' }}>{row.method}</Badge>
                    </Table.Cell>
                    <Table.Cell className="path-cell">
                      <Flex gap="2" align="center" style={{ minWidth: 0 }}>
                        {row.kind === 'callback' && <Badge color="purple" variant="soft">Callback</Badge>}
                        <Code variant="ghost" size="2" truncate>{row.path}{row.queryString ?? ''}</Code>
                      </Flex>
                      {row.tags.length > 0 && (
                        <Flex gap="1" wrap="wrap" mt="1">
                          {row.tags.map((tag) => (
                            <Tooltip key={tag} content={`Show only requests tagged ${tag}`}>
                              <Badge asChild size="1" color="cyan" variant="soft" radius="full">
                                <button type="button" className="tag-badge" onClick={() => setFilters({ tag })}>{tag}</button>
                              </Badge>
                            </Tooltip>
                          ))}
                        </Flex>
                      )}
                      {/* Phone and tablet: time, duration and flow move under the path, as their columns are hidden. */}
                      <Text as="div" size="1" color="gray" mt="1" className="show-md" truncate>
                        <span className="show-sm">{formatTime(row.timestamp)} · {row.durationMs.toFixed(1)} ms · </span>
                        {row.flowName ? <>{row.flowName}{row.branchName && ` › ${row.branchName}`}</> : 'No flow matched'}
                      </Text>
                    </Table.Cell>
                    <Table.Cell className="hide-md">
                      {row.flowName ? (
                        <Text size="2">{row.flowName}{row.branchName && <Text color="gray"> › {row.branchName}</Text>}</Text>
                      ) : (
                        <Badge color="gray" variant="outline">No flow matched</Badge>
                      )}
                    </Table.Cell>
                    <Table.Cell>
                      <Flex gap="2">
                        <Badge color={statusColor(row.statusCode)} variant="soft" style={{ fontFamily: 'var(--code-font-family)' }}>{row.statusCode}</Badge>
                        {row.hasError && <Badge color="red" variant="outline">Error</Badge>}
                      </Flex>
                    </Table.Cell>
                    <Table.Cell justify="end" className="hide-sm"><Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }}>{row.durationMs.toFixed(1)} ms</Text></Table.Cell>
                    <Table.Cell justify="end">
                      <Flex gap="2" justify="end">
                        {!row.flowId && row.kind !== 'callback' && (
                          <Tooltip content="Create a flow from this request">
                            <IconButton size="2" variant="soft" color="green" className="hide-sm" onClick={() => setCreatingFrom(row)}
                              aria-label={`Create a flow from ${row.method} ${row.path}`}>
                              <PlusIcon />
                            </IconButton>
                          </Tooltip>
                        )}
                        <Button size="2" variant="soft" asChild>
                          <Link to={`/history/${row.id}${detailScope}`} state={{ listQuery: params.size > 0 ? `?${params}` : '' }}>View</Link>
                        </Button>
                      </Flex>
                    </Table.Cell>
                  </Table.Row>
                </RightClickMenu>
              ))}
            </Table.Body>
          </Table.Root>
          <Pager page={page} pageCount={pageCount} onPage={goToPage}
            // On page 1 the rows on screen decide where later pages count from, so wait for the right ones.
            disabled={history.isPlaceholderData && wantedPage === 1}
            label={`${(from + 1).toLocaleString()}–${(from + rows.length).toLocaleString()} of ${total.toLocaleString()} requests`}>
            <Select.Root value={String(pageSize)} onValueChange={(v) => changePageSize(Number(v))}>
              <Select.Trigger aria-label="Requests per page" />
              <Select.Content position="popper">
                {PAGE_SIZES.map((size) => <Select.Item key={size} value={String(size)}>{size} per page</Select.Item>)}
              </Select.Content>
            </Select.Root>
            {autoRefresh && page > 1 && <Text size="2" color="gray">New requests show up on page 1</Text>}
          </Pager>
        </Flex>
      )}
      {creatingFrom && (
        <HistoryFlowDialog id={creatingFrom.id} matched={!!creatingFrom.flowId} open onOpenChange={(open) => { if (!open) setCreatingFrom(null) }} />
      )}
    </PageBody>
  )
}
