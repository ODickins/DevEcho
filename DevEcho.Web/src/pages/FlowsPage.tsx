import { Link, useNavigate, useParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Badge, Box, Button, Card, Checkbox, Code, Flex, Switch, Table, Text, TextField, Tooltip } from '@radix-ui/themes'
import { ChevronLeftIcon, ChevronRightIcon, MagnifyingGlassIcon, PlusIcon, Share1Icon } from '@radix-ui/react-icons'
import { useEffect, useMemo, useState } from 'react'
import { api, flowToInput, TODO, type Flow } from '../api'
import { DeleteFlowsDialog, ExportedCallout, saveFile, SelectionBar } from '../components/FlowTransfer'
import { ImportFlowsDialog } from '../components/ImportDialog'
import { methodColor } from '../format'
import { FlowEditor } from '../components/FlowEditor'
import { TemplatePicker } from '../components/TemplatePicker'
import { BranchChips } from '../components/BranchChips'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'

const ALL = 'All'
const PAGE_SIZE = 15

export function FlowsPage() {
  const { flowId } = useParams()
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })

  if (flowId === 'new') return <FlowEditor key="new" />
  if (flowId) {
    const selected = flows.data?.find((f) => f.id === flowId)
    if (selected) return <FlowEditor key={selected.id + selected.updatedAt} flow={selected} />
    return (
      <PageBody>
        <PageHeader title="Flow" crumbs={[{ label: 'Flows', to: '/flows' }]} />
        {flows.isPending ? <LoadingState label="Loading flow…" />
          : flows.isError ? <ErrorCallout>{flows.error.message}</ErrorCallout>
          : (
            <Card size="3">
              <EmptyState icon={<Share1Icon />} title="We can't find that flow"
                action={<Button asChild variant="soft"><Link to="/flows">Back to flows</Link></Button>}>
                It may have been deleted. Pick another one from the list.
              </EmptyState>
            </Card>
          )}
      </PageBody>
    )
  }
  return <FlowList />
}

function FlowList() {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [filter, setFilter] = useState('')
  const [method, setMethod] = useState(ALL)
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })

  const toggle = useMutation({
    mutationFn: (flow: Flow) => api.updateFlow(flow.id, { ...flowToInput(flow), enabled: !flow.enabled }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['flows'] }),
  })

  const methods = useMemo(
    () => [ALL, ...new Set((flows.data ?? []).map((f) => f.method))],
    [flows.data],
  )

  const visible = useMemo(() => {
    const term = filter.trim().toLowerCase()
    return (flows.data ?? []).filter((f) =>
      (method === ALL || f.method === method)
      && (!term || f.name.toLowerCase().includes(term) || f.pathTemplate.toLowerCase().includes(term)))
  }, [flows.data, filter, method])

  const [page, setPage] = useState(0)
  const pageCount = Math.max(1, Math.ceil(visible.length / PAGE_SIZE))
  // A new search or method filter starts again from the first page.
  useEffect(() => setPage(0), [filter, method])
  const current = Math.min(page, pageCount - 1)
  const shown = visible.slice(current * PAGE_SIZE, (current + 1) * PAGE_SIZE)

  const hasFlows = (flows.data?.length ?? 0) > 0
  const newFlow = <Button size="3" onClick={() => navigate('/flows/new')}><PlusIcon /> New flow</Button>

  // Select mode (like Photos on iPhone): rows toggle instead of opening, and the selection survives paging and filtering.
  const [selecting, setSelecting] = useState(false)
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [deleting, setDeleting] = useState(false)
  const [exported, setExported] = useState<{ count: number; fileName: string; envNames: string[] } | null>(null)
  // Flows deleted elsewhere drop out of the selection.
  useEffect(() => {
    if (!flows.data) return
    const ids = new Set(flows.data.map((f) => f.id))
    setSelected((old) => ([...old].every((id) => ids.has(id)) ? old : new Set([...old].filter((id) => ids.has(id)))))
  }, [flows.data])

  const exitSelect = () => { setSelecting(false); setSelected(new Set()) }
  const toggleOne = (id: string) => setSelected((old) => {
    const next = new Set(old)
    if (next.has(id)) next.delete(id)
    else next.add(id)
    return next
  })
  const setMany = (ids: string[], on: boolean) => setSelected((old) => {
    const next = new Set(old)
    for (const id of ids) {
      if (on) next.add(id)
      else next.delete(id)
    }
    return next
  })
  const pageIds = shown.map((f) => f.id)
  const pageChecked = pageIds.length > 0 && pageIds.every((id) => selected.has(id))
    ? true : pageIds.some((id) => selected.has(id)) ? 'indeterminate' as const : false

  const exportSelected = useMutation({
    mutationFn: () => api.exportFlows([...selected]),
    onSuccess: (file) => {
      saveFile(file.text, file.fileName)
      setExported({ count: selected.size, fileName: file.fileName, envNames: file.envNames })
    },
  })
  const deleteSelected = useMutation({
    mutationFn: () => api.deleteFlows([...selected]),
    onSuccess: () => {
      setDeleting(false)
      setSelected(new Set())
      return queryClient.invalidateQueries({ queryKey: ['flows'] })
    },
  })

  // Import keeps its place when the first flows arrive, or its dialog would close before showing what it did.
  const headerActions = (
    <Flex gap="3" align="center" wrap="wrap">
      {!selecting && <ImportFlowsDialog />}
      {hasFlows && <Button size="3" variant={selecting ? 'solid' : 'soft'} color={selecting ? undefined : 'gray'}
        onClick={() => (selecting ? exitSelect() : (setSelecting(true), setExported(null)))}>
        {selecting ? 'Done' : 'Select'}
      </Button>}
      {hasFlows && !selecting && <TemplatePicker />}
      {hasFlows && !selecting && newFlow}
    </Flex>
  )

  return (
    <PageBody>
      <PageHeader
        title="Flows"
        description="Flows are checked top to bottom on method and path. Inside a flow, the first branch whose conditions pass runs its processors. If none pass, we try the next flow, then the fallback."
        actions={headerActions}
      />

      {flows.isError && <ErrorCallout mb="4">{flows.error.message}</ErrorCallout>}

      {flows.isPending ? (
        <LoadingState label="Loading flows…" />
      ) : !hasFlows ? (
        <Card size="3">
          <EmptyState icon={<Share1Icon />} title="No flows yet" action={<Flex gap="3" wrap="wrap" justify="center"><TemplatePicker />{newFlow}</Flex>}>
            A flow answers one method and path, such as <Code>{'GET /api/orders/{id}'}</Code>. Create one and point your app at it.
          </EmptyState>
        </Card>
      ) : (
        <Flex direction="column" gap="4">
          <Flex gap="3" align="center" wrap="wrap">
            <Box flexGrow="1" maxWidth="360px" minWidth="240px">
              <TextField.Root size="2" placeholder="Search by name or path" value={filter}
                onChange={(e) => setFilter(e.target.value)} aria-label="Search flows">
                <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
              </TextField.Root>
            </Box>
            {methods.length > 2 && (
              <Flex gap="2" wrap="wrap" role="group" aria-label="Filter by method">
                {methods.map((m) => (
                  <Button key={m} size="2" radius="full" variant={m === method ? 'soft' : 'surface'}
                    color={m === method ? undefined : 'gray'}
                    aria-pressed={m === method} onClick={() => setMethod(m)}>
                    {m}
                  </Button>
                ))}
              </Flex>
            )}
          </Flex>

          {selecting && (
            <SelectionBar
              count={selected.size}
              matching={visible.length}
              allMatchingSelected={visible.length > 0 && visible.every((f) => selected.has(f.id))}
              onSelectAll={() => setMany(visible.map((f) => f.id), true)}
              onClear={() => setSelected(new Set())}
              onExport={() => exportSelected.mutate()}
              exporting={exportSelected.isPending}
              onDelete={() => setDeleting(true)}
              onDone={exitSelect}
            />
          )}
          {exportSelected.isError && <ErrorCallout>{exportSelected.error.message}</ErrorCallout>}
          {exported && <ExportedCallout {...exported} onClose={() => setExported(null)} />}
          <DeleteFlowsDialog open={deleting} onOpenChange={setDeleting}
            flows={(flows.data ?? []).filter((f) => selected.has(f.id))}
            pending={deleteSelected.isPending} error={deleteSelected.error?.message}
            onConfirm={() => deleteSelected.mutate()} />

          <Table.Root variant="surface" size="2" className="wide-table">
            <Table.Header>
              <Table.Row>
                <Table.ColumnHeaderCell width="64px">
                  {selecting
                    ? <Checkbox size="3" checked={pageChecked} aria-label="Select this page"
                        onCheckedChange={() => setMany(pageIds, pageChecked !== true)} />
                    : 'On'}
                </Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell>Name</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell width="96px" className="hide-sm">Method</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell className="hide-sm">Path</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell className="hide-md">Branches, in order</Table.ColumnHeaderCell>
              </Table.Row>
            </Table.Header>
            <Table.Body>
              {shown.map((flow) => (
                <Table.Row key={flow.id} align="center"
                  className={`clickable-row${selecting && selected.has(flow.id) ? ' selected-row' : ''}`}
                  aria-selected={selecting ? selected.has(flow.id) : undefined}
                  onClick={() => (selecting ? toggleOne(flow.id) : navigate(`/flows/${flow.id}`))}>
                  <Table.Cell onClick={(e) => e.stopPropagation()}>
                    {selecting ? (
                      <Checkbox size="3" checked={selected.has(flow.id)} aria-label={`Select ${flow.name}`}
                        onCheckedChange={() => toggleOne(flow.id)} />
                    ) : (
                      <Switch checked={flow.enabled} aria-label={`${flow.name} enabled`}
                        disabled={toggle.isPending && toggle.variables?.id === flow.id}
                        onCheckedChange={() => toggle.mutate(flow)} />
                    )}
                  </Table.Cell>
                  <Table.Cell>
                    <Flex gap="2" align="center" wrap="wrap">
                      <Link to={`/flows/${flow.id}`} style={{ textDecoration: 'none', color: 'inherit' }}
                        onClick={(e) => { e.stopPropagation(); if (selecting) { e.preventDefault(); toggleOne(flow.id) } }}>
                        <Text weight="medium" color={flow.enabled ? undefined : 'gray'} highContrast={flow.enabled}>
                          {flow.name || 'Unnamed flow'}
                        </Text>
                      </Link>
                      <TodoBadge flow={flow} />
                    </Flex>
                    {flow.description && (
                      <Text as="div" size="1" color="gray" truncate style={{ maxWidth: 280 }}>{flow.description}</Text>
                    )}
                    {/* Phone: method and path move under the name, as their columns are hidden. */}
                    <Flex className="show-sm" gap="2" align="center" mt="1" style={{ minWidth: 0 }}>
                      <Badge size="1" color={methodColor(flow.method)} variant="soft" style={{ fontFamily: 'var(--code-font-family)' }}>{flow.method}</Badge>
                      <Code variant="ghost" size="1" color="gray" truncate>{flow.pathTemplate}</Code>
                    </Flex>
                  </Table.Cell>
                  <Table.Cell className="hide-sm">
                    <Badge color={methodColor(flow.method)} variant="soft" style={{ fontFamily: 'var(--code-font-family)' }}>
                      {flow.method}
                    </Badge>
                  </Table.Cell>
                  <Table.Cell className="hide-sm">
                    <Code variant="ghost" size="2" color={flow.enabled ? undefined : 'gray'}>{flow.pathTemplate}</Code>
                  </Table.Cell>
                  <Table.Cell className="hide-md">
                    <BranchChips branches={flow.branches} />
                  </Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Root>
          {visible.length > PAGE_SIZE && (
            <Flex justify="between" align="center" gap="3">
              <Text size="2" color="gray">
                {current * PAGE_SIZE + 1}–{Math.min(visible.length, (current + 1) * PAGE_SIZE)} of {visible.length} flows
              </Text>
              <Flex gap="2" align="center">
                <Button variant="soft" color="gray" disabled={current === 0} onClick={() => setPage(current - 1)}>
                  <ChevronLeftIcon /> Previous
                </Button>
                <Text size="2" color="gray">Page {current + 1} of {pageCount}</Text>
                <Button variant="soft" color="gray" disabled={current >= pageCount - 1} onClick={() => setPage(current + 1)}>
                  Next <ChevronRightIcon />
                </Button>
              </Flex>
            </Flex>
          )}
          {visible.length === 0 && (
            <EmptyState compact icon={<MagnifyingGlassIcon />} title="No flows match"
              action={<Button variant="soft" color="gray" onClick={() => { setFilter(''); setMethod(ALL) }}>Clear filters</Button>}>
              Try a different name, path or method.
            </EmptyState>
          )}
          {toggle.isError && <ErrorCallout>{toggle.error.message}</ErrorCallout>}
        </Flex>
      )}
    </PageBody>
  )
}

/** "2 to do" when the flow has To do steps, with what's left on hover. */
function TodoBadge({ flow }: { flow: Flow }) {
  const todos = flow.branches.flatMap((b) => b.processors).filter((p) => p.type === TODO)
  if (todos.length === 0) return null
  const lines = todos.map((p) => String(p.settings?.text ?? '').trim()).filter(Boolean)
  return (
    <Tooltip content={
      <span style={{ whiteSpace: 'pre-line' }}>
        {lines.slice(0, 5).map((t) => `• ${t.length > 120 ? `${t.slice(0, 120)}…` : t}`).join('\n')}
        {lines.length > 5 ? `\n and ${lines.length - 5} more` : ''}
      </span>
    }>
      <Badge size="1" color="amber" variant="soft">{todos.length} to do</Badge>
    </Tooltip>
  )
}
