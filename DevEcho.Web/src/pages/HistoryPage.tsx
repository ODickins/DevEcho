import { useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useLiveHead } from '../liveList'
import {
  Dialog, Badge, Box, Button, Card, Code, Flex, IconButton, Select, Switch, Table, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import { Cross2Icon, CounterClockwiseClockIcon, MagnifyingGlassIcon, PlusIcon, ReloadIcon, TrashIcon } from '@radix-ui/react-icons'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'
import { HistoryFlowDialog } from '../components/HistoryFlowDialog'
import { api, type HistoryFilter } from '../api'
import { formatTime, formatTimeSpan, methodColor, statusColor } from '../format'

const ALL = 'all'
const UNMATCHED = 'unmatched'

export function HistoryPage() {
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  const [search, setSearch] = useState('')
  const [statusClass, setStatusClass] = useState(ALL)
  const [errorsOnly, setErrorsOnly] = useState(false)
  const [autoRefresh, setAutoRefresh] = useState(true)
  // The unmatched request a flow is being made from.
  const [creatingFrom, setCreatingFrom] = useState<string | null>(null)

  const flowParam = params.get('flowId') ?? ALL
  const tagParam = params.get('tag')?.trim() || undefined
  // Flow and tag live in the address, so a filtered list can be shared or bookmarked.
  const setFilterParams = (flowId: string, tag: string | undefined) => {
    const next: Record<string, string> = {}
    if (flowId !== ALL) next.flowId = flowId
    if (tag) next.tag = tag
    setParams(next)
  }
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  const info = useQuery({ queryKey: ['info'], queryFn: api.info })

  const filter: HistoryFilter = {
    flowId: flowParam !== ALL && flowParam !== UNMATCHED ? flowParam : undefined,
    unmatched: flowParam === UNMATCHED || undefined,
    search: search.trim() || undefined,
    status: statusClass === ALL ? undefined : Number(statusClass),
    errorsOnly: errorsOnly || undefined,
    tag: tagParam,
    take: 50,
  }

  const history = useInfiniteQuery({
    queryKey: ['history', filter],
    queryFn: ({ pageParam }) => api.history({ ...filter, beforeId: pageParam }),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.nextBeforeId ?? undefined,
  })
  // Live: poll the first page only and merge it in, however far down the list has been scrolled.
  useLiveHead(['history', filter], () => api.history({ ...filter }), autoRefresh ? 3000 : false)

  const clear = useMutation({
    mutationFn: () => api.clearHistory(filter.flowId),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['history'] }),
  })

  // Passed to the detail page so its Newer/Older buttons stay within this flow filter.
  const detailScope = flowParam === ALL ? '' : flowParam === UNMATCHED ? '?unmatched=true' : `?flowId=${flowParam}`

  const rows = history.data?.pages.flatMap((p) => p.items) ?? []
  const selectedFlowName = flows.data?.find((f) => f.id === filter.flowId)?.name

  const filtered = flowParam !== ALL || !!search.trim() || statusClass !== ALL || errorsOnly || !!tagParam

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
        <Select.Root value={flowParam} onValueChange={(v) => setFilterParams(v, tagParam)}>
          <Select.Trigger placeholder="Flow" style={{ minWidth: 220 }} aria-label="Flow" />
          <Select.Content position="popper">
            <Select.Item value={ALL}>All flows</Select.Item>
            <Select.Item value={UNMATCHED}>No flow matched</Select.Item>
            {(flows.data?.length ?? 0) > 0 && <Select.Separator />}
            {flows.data?.map((f) => <Select.Item key={f.id} value={f.id}>{f.name}</Select.Item>)}
          </Select.Content>
        </Select.Root>
        <Box flexGrow="1" maxWidth="340px" minWidth="220px">
          <TextField.Root placeholder="Search path, flow or branch" value={search} aria-label="Search history"
            onChange={(e) => setSearch(e.target.value)}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>
        </Box>
        <Select.Root value={statusClass} onValueChange={setStatusClass}>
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
            <Switch checked={errorsOnly} onCheckedChange={setErrorsOnly} /> Processor errors only
          </Flex>
        </Text>
        {tagParam && (
          <Badge size="2" color="cyan" variant="soft" radius="full">
            Tag: {tagParam}
            <IconButton size="1" variant="ghost" color="cyan" radius="full" aria-label="Stop filtering by tag"
              onClick={() => setFilterParams(flowParam, undefined)}>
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
              action={<Button variant="soft" color="gray" onClick={() => { setFilterParams(ALL, undefined); setSearch(''); setStatusClass(ALL); setErrorsOnly(false) }}>Clear filters</Button>}>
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
              <Table.Row key={row.id} align="center">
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
                            <button type="button" className="tag-badge" onClick={() => setFilterParams(flowParam, tag)}>{tag}</button>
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
                        <IconButton size="2" variant="soft" color="green" className="hide-sm" onClick={() => setCreatingFrom(row.id)}
                          aria-label={`Create a flow from ${row.method} ${row.path}`}>
                          <PlusIcon />
                        </IconButton>
                      </Tooltip>
                    )}
                    <Button size="2" variant="soft" asChild>
                      <Link to={`/history/${row.id}${detailScope}`}>View</Link>
                    </Button>
                  </Flex>
                </Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table.Root>
      )}
      {creatingFrom && (
        <HistoryFlowDialog id={creatingFrom} matched={false} open onOpenChange={(open) => { if (!open) setCreatingFrom(null) }} />
      )}
      {history.hasNextPage && (
        <Flex justify="center" mt="4">
          <Button variant="soft" color="gray" onClick={() => history.fetchNextPage()} loading={history.isFetchingNextPage}>
            Load older requests
          </Button>
        </Flex>
      )}
    </PageBody>
  )
}
