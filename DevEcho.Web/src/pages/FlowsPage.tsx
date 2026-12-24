import { Link, useNavigate, useParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Badge, Box, Button, Card, Checkbox, Code, Flex, Switch, Table, Text, TextField, Tooltip } from '@radix-ui/themes'
import {
  ArchiveIcon, CheckCircledIcon, CopyIcon, CounterClockwiseClockIcon, DownloadIcon, IdCardIcon, MagnifyingGlassIcon, PauseIcon, PlayIcon,
  PlusIcon, Share1Icon, TrashIcon,
} from '@radix-ui/react-icons'
import { useEffect, useMemo, useState } from 'react'
import { api, flowToInput, TODO, type Flow, type FlowGroup } from '../api'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { DeleteFlowsDialog, ExportedCallout, saveFile, SelectionBar } from '../components/FlowTransfer'
import {
  DeleteGroupDialog, GroupHeadingRow, GroupNameDialog, MoveFlowsDialog, pageRows, sectionKey, toSections, useFolding, type FlowRow,
} from '../components/FlowGroups'
import { ImportFlowsDialog } from '../components/ImportDialog'
import { methodColor } from '../format'
import { flowCallers, nameList } from '../flowCalls'
import { FlowEditor } from '../components/FlowEditor'
import { Pager } from '../components/Pager'
import { TemplatePicker } from '../components/TemplatePicker'
import { BranchChips } from '../components/BranchChips'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'

const ALL = 'All'
const PAGE_SIZE = 15

/** A flow answers only while its group is on too. */
const isOn = (flow: Flow) => flow.enabled && flow.groupEnabled !== false

export function FlowsPage() {
  const { flowId } = useParams()
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  // Kept here, not in the list, so groups you opened are still open when you come back from a flow.
  const folding = useFolding()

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
  return <FlowList folding={folding} />
}

function FlowList({ folding }: { folding: ReturnType<typeof useFolding> }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [filter, setFilter] = useState('')
  const [method, setMethod] = useState(ALL)
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  // Under the 'flows' key, so whatever refreshes the flows refreshes their groups too.
  const groups = useQuery({ queryKey: ['flows', 'groups'], queryFn: api.flowGroups })

  const toggle = useMutation({
    // No group: this page may not know yet that it was renamed or deleted elsewhere.
    mutationFn: (flow: Flow) => api.updateFlow(flow.id, { ...flowToInput(flow), group: undefined, enabled: !flow.enabled }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['flows'] }),
  })

  const switchGroup = useMutation({
    mutationFn: ({ group, enabled }: { group: FlowGroup; enabled: boolean }) => api.updateFlowGroup(group.id, { enabled }),
    onSettled: () => queryClient.invalidateQueries({ queryKey: ['flows'] }),
  })
  const [naming, setNaming] = useState<{ group: FlowGroup | null } | null>(null)
  const [deletingGroup, setDeletingGroup] = useState<FlowGroup | null>(null)
  // The flows being moved to a group: the selected ones, or the one that was right-clicked.
  const [moving, setMoving] = useState<string[] | null>(null)

  const callers = useMemo(() => flowCallers(flows.data), [flows.data])
  const methods = useMemo(
    () => [ALL, ...new Set((flows.data ?? []).map((f) => f.method))],
    [flows.data],
  )

  const visible = useMemo(() => {
    const term = filter.trim().toLowerCase()
    return (flows.data ?? []).filter((f) =>
      (method === ALL || f.method === method)
      && (!term || f.name.toLowerCase().includes(term) || f.pathTemplate.toLowerCase().includes(term)
        || (f.group ?? '').toLowerCase().includes(term)))
  }, [flows.data, filter, method])

  const [page, setPage] = useState(0)
  const filtering = filter.trim() !== '' || method !== ALL
  const grouped = (groups.data?.length ?? 0) > 0
  // While filtering, folded groups open up and empty ones go, so every match is in view.
  const isOpen = (key: string) => filtering || !folding.isFolded(key)
  const rows: FlowRow[] = grouped
    ? toSections(visible, groups.data ?? [], !filtering).flatMap((section) => [
      { section, flow: null },
      ...(isOpen(sectionKey(section)) ? section.flows.map((flow) => ({ section, flow })) : []),
    ])
    : visible.map((flow) => ({ section: { group: null, flows: visible }, flow }))
  const pageCount = Math.max(1, Math.ceil(rows.length / PAGE_SIZE))
  // A new search or method filter starts again from the first page.
  useEffect(() => setPage(0), [filter, method])
  const current = Math.min(page, pageCount - 1)
  const shownRows = grouped ? pageRows(rows, current, PAGE_SIZE) : rows.slice(current * PAGE_SIZE, (current + 1) * PAGE_SIZE)

  const hasFlows = (flows.data?.length ?? 0) > 0
  const newFlow = <Button size="3" onClick={() => navigate('/flows/new')}><PlusIcon /> New flow</Button>

  // Select mode (like Photos on iPhone): rows toggle instead of opening, and the selection survives paging and filtering.
  const [selecting, setSelecting] = useState(false)
  const [selected, setSelected] = useState<Set<string>>(new Set())
  const [deleting, setDeleting] = useState<string[] | null>(null)
  const [exported, setExported] = useState<{ count: number; called: number; fileName: string; envNames: string[] } | null>(null)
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
  const checkedOf = (ids: string[]) => (ids.length > 0 && ids.every((id) => selected.has(id))
    ? true : ids.some((id) => selected.has(id)) ? 'indeterminate' as const : false)
  // A folded group's heading stands for all its flows.
  const pageIds = shownRows.flatMap(({ section, flow }) => (flow ? [flow.id] : isOpen(sectionKey(section)) ? [] : section.flows.map((f) => f.id)))
  const pageChecked = checkedOf(pageIds)

  const exportFlows = useMutation({
    mutationFn: (ids: string[]) => api.exportFlows({ ids }),
    onSuccess: (file, ids) => {
      saveFile(file.text, file.fileName)
      setExported({ count: ids.length, called: file.count - ids.length, fileName: file.fileName, envNames: file.envNames })
    },
  })
  const exportGroup = useMutation({
    mutationFn: (group: FlowGroup) => api.exportFlows({ groupId: group.id }),
    onSuccess: (file, group) => {
      saveFile(file.text, file.fileName)
      setExported({ count: group.flows, called: file.count - group.flows, fileName: file.fileName, envNames: file.envNames })
    },
  })
  const deleteFlows = useMutation({
    mutationFn: (ids: string[]) => api.deleteFlows(ids),
    onSuccess: (_, ids) => {
      setDeleting(null)
      setMany(ids, false)
      return queryClient.invalidateQueries({ queryKey: ['flows'] })
    },
  })

  const duplicate = useMutation({
    mutationFn: (flow: Flow) => api.duplicateFlow(flow.id),
    onSuccess: async (copy) => {
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      navigate(`/flows/${copy.id}`)
    },
  })
  const askDelete = (ids: string[]) => { deleteFlows.reset(); setDeleting(ids) }

  const flowMenu = (flow: Flow): MenuEntry[] => {
    if (selecting) {
      const ids = [...selected]
      if (!selected.has(flow.id)) return [{ label: 'Select', icon: <CheckCircledIcon />, onSelect: () => toggleOne(flow.id) }]
      return [
        { label: 'Deselect', icon: <CheckCircledIcon />, onSelect: () => toggleOne(flow.id) },
        'separator',
        { label: `Move ${ids.length} to group`, icon: <ArchiveIcon />, onSelect: () => setMoving(ids) },
        { label: `Export ${ids.length}`, icon: <DownloadIcon />, onSelect: () => exportFlows.mutate(ids) },
        'separator',
        { label: `Delete ${ids.length}`, icon: <TrashIcon />, color: 'red', onSelect: () => askDelete(ids) },
      ]
    }
    return [
      { label: flow.enabled ? 'Disable' : 'Enable', icon: flow.enabled ? <PauseIcon /> : <PlayIcon />, onSelect: () => toggle.mutate(flow) },
      { label: 'Duplicate', icon: <CopyIcon />, onSelect: () => duplicate.mutate(flow) },
      { label: 'Move to group', icon: <ArchiveIcon />, onSelect: () => setMoving([flow.id]) },
      { label: 'Export', icon: <DownloadIcon />, onSelect: () => exportFlows.mutate([flow.id]) },
      'separator',
      { label: 'View history', icon: <CounterClockwiseClockIcon />, to: `/history?flowId=${flow.id}` },
      { label: 'Copy flow id', icon: <IdCardIcon />, onSelect: () => copyText(flow.id) },
      { label: 'Select', icon: <CheckCircledIcon />, onSelect: () => { setSelecting(true); setExported(null); toggleOne(flow.id) } },
      'separator',
      { label: 'Delete', icon: <TrashIcon />, color: 'red', onSelect: () => askDelete([flow.id]) },
    ]
  }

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
        description="A request goes to the flows that match its method and path, highest priority first. Inside a flow, the first branch whose conditions pass runs its processors. If none pass, we try the next flow, then the fallback."
        actions={headerActions}
      />

      {flows.isError && <ErrorCallout mb="4">{flows.error.message}</ErrorCallout>}

      {flows.isPending || groups.isPending ? (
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
              <TextField.Root size="2" placeholder="Search by name, path or group" value={filter}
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
            {!selecting && (
              <Button variant="soft" color="gray" ml="auto" onClick={() => setNaming({ group: null })}><PlusIcon /> New group</Button>
            )}
          </Flex>

          {selecting && (
            <SelectionBar
              count={selected.size}
              matching={visible.length}
              allMatchingSelected={visible.length > 0 && visible.every((f) => selected.has(f.id))}
              onSelectAll={() => setMany(visible.map((f) => f.id), true)}
              onClear={() => setSelected(new Set())}
              onMove={() => setMoving([...selected])}
              onExport={() => exportFlows.mutate([...selected])}
              exporting={exportFlows.isPending}
              onDelete={() => askDelete([...selected])}
              onDone={exitSelect}
            />
          )}
          {exportFlows.isError && <ErrorCallout>{exportFlows.error.message}</ErrorCallout>}
          {duplicate.isError && <ErrorCallout>{duplicate.error.message}</ErrorCallout>}
          {exportGroup.isError && <ErrorCallout>{exportGroup.error.message}</ErrorCallout>}
          {groups.isError && <ErrorCallout>{groups.error.message}</ErrorCallout>}
          {switchGroup.isError && <ErrorCallout>{switchGroup.error.message}</ErrorCallout>}
          {exported && <ExportedCallout {...exported} onClose={() => setExported(null)} />}
          {deleting && (
            <DeleteFlowsDialog open onOpenChange={(open) => { if (!open) setDeleting(null) }}
              flows={(flows.data ?? []).filter((f) => deleting.includes(f.id))}
              pending={deleteFlows.isPending} error={deleteFlows.error?.message}
              onConfirm={() => deleteFlows.mutate(deleting)} />
          )}
          {naming && <GroupNameDialog group={naming.group} onClose={() => setNaming(null)} />}
          {deletingGroup && (
            <DeleteGroupDialog group={deletingGroup} flows={(flows.data ?? []).filter((f) => f.group === deletingGroup.name)}
              onClose={() => setDeletingGroup(null)} />
          )}
          {moving && (
            <MoveFlowsDialog ids={moving} onClose={() => setMoving(null)}
              onMoved={() => { setMoving(null); setMany(moving, false) }} />
          )}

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
              {shownRows.map(({ section, flow }) => (flow
                ? (
                <RightClickMenu key={flow.id} to={`/flows/${flow.id}`} hideOpen={selecting} entries={() => flowMenu(flow)}>
                  <Table.Row align="center"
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
                          <Text weight="medium" color={isOn(flow) ? undefined : 'gray'} highContrast={isOn(flow)}>
                            {flow.name || 'Unnamed flow'}
                          </Text>
                        </Link>
                        <TodoBadge flow={flow} />
                        <CalledBadge callers={callers.get(flow.id) ?? []} />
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
                      <Code variant="ghost" size="2" color={isOn(flow) ? undefined : 'gray'}>{flow.pathTemplate}</Code>
                    </Table.Cell>
                    <Table.Cell className="hide-md">
                      <BranchChips branches={flow.branches} />
                    </Table.Cell>
                  </Table.Row>
                </RightClickMenu>
                )
                : (
                  <GroupHeadingRow key={`group-${sectionKey(section)}`} section={section}
                    open={isOpen(sectionKey(section))} onToggleOpen={() => folding.toggle(sectionKey(section))}
                    selecting={selecting} checked={checkedOf(section.flows.map((f) => f.id))}
                    onCheck={() => {
                      const ids = section.flows.map((f) => f.id)
                      setMany(ids, checkedOf(ids) !== true)
                    }}
                    busy={switchGroup.isPending && switchGroup.variables?.group.id === section.group?.id}
                    onSwitch={(enabled) => { if (section.group) switchGroup.mutate({ group: section.group, enabled }) }}
                    onRename={() => setNaming({ group: section.group })}
                    onExport={() => { if (section.group) exportGroup.mutate(section.group) }}
                    onDelete={() => setDeletingGroup(section.group)} />
                )))}
            </Table.Body>
          </Table.Root>
          {pageCount > 1 && (
            <Pager page={current + 1} pageCount={pageCount} onPage={(next) => setPage(next - 1)}
              label={grouped
                ? `${visible.length} flows`
                : `${current * PAGE_SIZE + 1}–${Math.min(visible.length, (current + 1) * PAGE_SIZE)} of ${visible.length} flows`} />
          )}
          {visible.length === 0 && (
            <EmptyState compact icon={<MagnifyingGlassIcon />} title="No flows match"
              action={<Button variant="soft" color="gray" onClick={() => { setFilter(''); setMethod(ALL) }}>Clear filters</Button>}>
              Try a different name, path, group or method.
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

/** How many flows call this one, so it's clear that a flow that is off can still be in use. */
function CalledBadge({ callers }: { callers: Flow[] }) {
  if (callers.length === 0) return null
  return (
    <Tooltip content={`Called by ${nameList(callers, 5)}, also while it's off`}>
      <Badge size="1" color="gray" variant="soft">Called by {callers.length}</Badge>
    </Tooltip>
  )
}
