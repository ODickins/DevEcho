import { useEffect, useState } from 'react'
import { Link, useSearchParams } from 'react-router'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Badge, Box, Button, Callout, Card, Code, Flex, Heading, IconButton, Select, Switch, Table, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  ArchiveIcon, CodeIcon, CopyIcon, EnterIcon, LockClosedIcon, MagnifyingGlassIcon, Pencil1Icon, PlusIcon, ReaderIcon, ReloadIcon, Share1Icon, TrashIcon,
} from '@radix-ui/react-icons'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { ConfirmDialog } from '../components/ConfirmDialog'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'
import { PageSizeSelect, Pager } from '../components/Pager'
import { formatTime } from '../format'
import { PAGE_SIZES, pageAfterResize, rangeText, usePageSize } from '../paging'
import { AddEntryDialog, EditEntryDialog } from './EntryDialog'
import { ALL_FLOWS, scopeLabel, storesApi, templatePath, timeLeft, type StoreSummary } from './storesApi'
import './stores.css'

const idOf = (s: { scope: string; storeName: string }) => `${s.scope}/${s.storeName}`
const nameOf = (s: { storeName: string }) => s.storeName || '(no name)'

/** What flows keep between requests: pick a store, then look through, change, add or delete its entries. */
export function StoresPage() {
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  const [live, setLive] = useState(true)
  const [adding, setAdding] = useState(false)
  const [clearing, setClearing] = useState<StoreSummary | null>(null)

  const overview = useQuery({ queryKey: ['stores'], queryFn: storesApi.overview, refetchInterval: live ? 3000 : false })
  const stores = overview.data?.stores ?? []

  // The open store lives in the address, so it can be linked to. A link with only a name (from a flow's step) opens
  // the first store of that name. One that has just emptied stays open rather than jumping to another.
  const name = params.get('name')
  const scope = params.get('scope')
  const selected: StoreSummary | undefined = name === null
    ? stores[0]
    : stores.find((s) => s.storeName === name && (scope === null || s.scope === scope))
      ?? { scope: scope ?? ALL_FLOWS, storeName: name, flowName: null, count: 0, updatedAt: '' }
  const listed = selected && !stores.some((s) => idOf(s) === idOf(selected)) ? [...stores, selected] : stores
  const open = (s: { scope: string; storeName: string }) => setParams({ scope: s.scope, name: s.storeName })

  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: ['stores'] })
    queryClient.invalidateQueries({ queryKey: ['store-entries'] })
    queryClient.invalidateQueries({ queryKey: ['store'] })
  }

  const clear = useMutation({
    mutationFn: (store: StoreSummary) => storesApi.clear(store.scope, store.storeName),
    onSuccess: () => { setClearing(null); refresh() },
  })
  const askClear = (store: StoreSummary) => { clear.reset(); setClearing(store) }
  const storeMenu = (s: StoreSummary): MenuEntry[] => [
    { label: 'Open', icon: <EnterIcon />, onSelect: () => open(s) },
    s.scope !== ALL_FLOWS && s.flowName !== null && { label: 'Go to flow', icon: <Share1Icon />, to: `/flows/${s.scope}` },
    'separator',
    { label: 'Clear store', icon: <TrashIcon />, color: 'red', disabled: s.count === 0, onSelect: () => askClear(s) },
  ]

  return (
    <PageBody>
      <PageHeader
        title="Stores"
        description="What your flows remember between requests. Change a value here and the next request sees it."
        actions={
          <>
            <Text as="label" size="2">
              <Flex gap="2" align="center"><Switch checked={live} onCheckedChange={setLive} /> Live</Flex>
            </Text>
            <Tooltip content="Refresh now">
              <IconButton variant="soft" color="gray" size="2" aria-label="Refresh" onClick={refresh} loading={overview.isRefetching && !live}>
                <ReloadIcon />
              </IconButton>
            </Tooltip>
            <Button onClick={() => setAdding(true)}><PlusIcon /> Add entry</Button>
          </>
        }
      />

      {overview.isError && <ErrorCallout mb="4">{overview.error.message}</ErrorCallout>}
      {overview.data?.locked && (
        <Callout.Root color="amber" size="1" mb="4">
          <Callout.Icon><LockClosedIcon /></Callout.Icon>
          <Callout.Text>A request or a paused debug run has a store transaction open. Changes you make here wait for it to finish.</Callout.Text>
        </Callout.Root>
      )}

      {overview.isPending ? (
        <LoadingState label="Loading stores…" />
      ) : !selected ? (
        overview.data && (
          <Card size="3">
            <EmptyState icon={<ArchiveIcon />} title="Nothing stored yet"
              action={
                <Flex gap="3" wrap="wrap" justify="center">
                  <Button variant="soft" onClick={() => setAdding(true)}><PlusIcon /> Add entry</Button>
                  <Button variant="soft" color="gray" asChild><Link to="/guides/stores"><ReaderIcon /> Read the guide</Link></Button>
                </Flex>
              }>
              Add a Stateful store step to a flow and what it keeps shows up here, or add an entry yourself.
            </EmptyState>
          </Card>
        )
      ) : (
        <div className="stores-layout">
          <nav className="stores-list" aria-label="Stores">
            {listed.map((s) => (
              <RightClickMenu key={idOf(s)} entries={() => storeMenu(s)}>
                <button type="button" className="stores-item" onClick={() => open(s)}
                  aria-current={idOf(s) === idOf(selected) ? 'true' : undefined}>
                  <Flex justify="between" align="center" gap="3">
                    <Text size="2" weight="medium" truncate>{nameOf(s)}</Text>
                    <Badge color="gray" variant="soft" radius="full">{s.count}</Badge>
                  </Flex>
                  <Text as="div" size="1" color="gray" truncate>{scopeLabel(s)}</Text>
                </button>
              </RightClickMenu>
            ))}
          </nav>
          <div className="stores-picker">
            <Select.Root value={idOf(selected)} onValueChange={(id) => { const s = listed.find((x) => idOf(x) === id); if (s) open(s) }}>
              <Select.Trigger aria-label="Store" style={{ width: '100%' }} />
              <Select.Content position="popper">
                {listed.map((s) => <Select.Item key={idOf(s)} value={idOf(s)}>{nameOf(s)} · {scopeLabel(s)} ({s.count})</Select.Item>)}
              </Select.Content>
            </Select.Root>
          </div>
          <StoreEntries key={idOf(selected)} store={selected} live={live} onChanged={refresh} onClear={() => askClear(selected)} />
        </div>
      )}

      {clearing && (
        <ConfirmDialog title={`Clear ${nameOf(clearing)}?`} action="Clear store" error={clear.error} busy={clear.isPending}
          onClose={() => setClearing(null)} onConfirm={() => clear.mutate(clearing)}>
          This deletes every entry in the store, not only the ones shown. This can't be undone.
        </ConfirmDialog>
      )}
      {adding && (
        <AddEntryDialog store={selected} onClose={() => setAdding(false)}
          onSaved={(savedScope, storeName) => {
            setAdding(false)
            refresh()
            open({ scope: savedScope, storeName })
          }} />
      )}
    </PageBody>
  )
}

function StoreEntries({ store, live, onChanged, onClear }: { store: StoreSummary; live: boolean; onChanged: () => void; onClear: () => void }) {
  const [text, setText] = useState('')
  const [search, setSearch] = useState('')
  const [wantedPage, setPage] = useState(1)
  const [pageSize, setPageSize] = usePageSize()
  const [editing, setEditing] = useState<string | null>(null)
  const [deleting, setDeleting] = useState<string | null>(null)
  useEffect(() => {
    // Another search starts again from its first page.
    const timer = window.setTimeout(() => { if (text.trim() !== search) { setSearch(text.trim()); setPage(1) } }, 250)
    return () => window.clearTimeout(timer)
  }, [text, search])

  const entries = useQuery({
    queryKey: ['store-entries', store.scope, store.storeName, search, wantedPage, pageSize],
    queryFn: () => storesApi.entries(store.scope, store.storeName, search, wantedPage, pageSize),
    placeholderData: keepPreviousData,
    refetchInterval: live ? 3000 : false,
  })
  const remove = useMutation({
    mutationFn: (key: string) => storesApi.remove(store.scope, store.storeName, key),
    onSuccess: () => { setDeleting(null); onChanged() },
  })
  const askDelete = (key: string) => { remove.reset(); setDeleting(key) }
  const entryMenu = (key: string): MenuEntry[] => [
    { label: 'Edit', icon: <Pencil1Icon />, onSelect: () => setEditing(key) },
    'separator',
    { label: 'Copy key', icon: <CopyIcon />, onSelect: () => copyText(key) },
    { label: 'Copy template path', icon: <CodeIcon />, onSelect: () => copyText(templatePath(store.storeName, key)) },
    'separator',
    { label: 'Delete', icon: <TrashIcon />, color: 'red', onSelect: () => askDelete(key) },
  ]

  const rows = entries.data?.items ?? []
  const total = entries.data?.total ?? 0
  // The server gives us the last page when entries went and ours is past the end.
  const page = entries.isPlaceholderData ? wantedPage : entries.data?.page ?? wantedPage

  return (
    <Box minWidth="0">
      <Flex justify="between" align="center" gap="3" mb="3">
        <Box minWidth="0">
          <Heading as="h2" size="4" truncate>{nameOf(store)}</Heading>
          <Text as="div" size="2" color="gray" truncate>
            {store.scope === ALL_FLOWS ? 'Shared with all flows' : `Only for ${scopeLabel(store)}`}
          </Text>
        </Box>
        <Button variant="soft" color="red" disabled={store.count === 0} onClick={onClear}><TrashIcon /> Clear store</Button>
      </Flex>
      <Flex gap="3" align="center" mb="3">
        <Box flexGrow="1" maxWidth="340px">
          <TextField.Root placeholder="Search keys and values" aria-label="Search entries" value={text} onChange={(e) => setText(e.target.value)}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>
        </Box>
        <Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }}>{search ? `${total} found` : `${total} ${total === 1 ? 'entry' : 'entries'}`}</Text>
      </Flex>

      {entries.isError && <ErrorCallout mb="4">{entries.error.message}</ErrorCallout>}
      {entries.isPending ? (
        <LoadingState label="Loading entries…" />
      ) : rows.length === 0 ? (
        !entries.isError && (
          <Card size="3">
            {search
              ? <EmptyState compact icon={<MagnifyingGlassIcon />} title="Nothing matches">Try another part of a key or value.</EmptyState>
              : <EmptyState compact icon={<ArchiveIcon />} title="This store is empty">Its entries were deleted or expired. New ones show up here.</EmptyState>}
          </Card>
        )
      ) : (
        <Table.Root variant="surface" size="2">
          <Table.Header>
            <Table.Row>
              <Table.ColumnHeaderCell>Key</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell className="hide-sm">Value</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell className="hide-md">Changed</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell className="hide-md">Expires</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell width="120px" />
            </Table.Row>
          </Table.Header>
          <Table.Body>
            {rows.map((row) => (
              <RightClickMenu key={row.key} entries={() => entryMenu(row.key)}>
                <Table.Row align="center">
                  <Table.Cell className="stores-key">
                    <Code variant="ghost" size="2" truncate title={row.key}>{row.key || '(empty key)'}</Code>
                    <Text as="div" size="1" color="gray" truncate className="show-sm stores-phone-value">{row.preview}</Text>
                  </Table.Cell>
                  <Table.Cell className="hide-sm stores-value"><Code variant="ghost" color="gray" size="2" truncate>{row.preview}</Code></Table.Cell>
                  <Table.Cell className="hide-md"><Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }}>{formatTime(row.updatedAt)}</Text></Table.Cell>
                  <Table.Cell className="hide-md">
                    <Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }} title={row.expiresAt ? formatTime(row.expiresAt) : undefined}>
                      {row.expiresAt ? timeLeft(row.expiresAt) : 'Never'}
                    </Text>
                  </Table.Cell>
                  <Table.Cell justify="end">
                    <Flex gap="2" justify="end" align="center">
                      <Button variant="soft" onClick={() => setEditing(row.key)}>Edit</Button>
                      <Tooltip content="Delete">
                        <IconButton variant="soft" color="red" aria-label={`Delete ${row.key}`} onClick={() => askDelete(row.key)}><TrashIcon /></IconButton>
                      </Tooltip>
                    </Flex>
                  </Table.Cell>
                </Table.Row>
              </RightClickMenu>
            ))}
          </Table.Body>
        </Table.Root>
      )}
      {total > PAGE_SIZES[0] && (
        <Box mt="4">
          <Pager page={page} pageCount={Math.max(1, Math.ceil(total / pageSize))} onPage={setPage} label={rangeText(entries.data, pageSize)}>
            <PageSizeSelect size={pageSize} onSize={(size) => { setPageSize(size); setPage(pageAfterResize(page, pageSize, size)) }} />
          </Pager>
        </Box>
      )}

      {editing !== null && (
        <EditEntryDialog store={store} entryKey={editing} onClose={() => setEditing(null)} onSaved={() => { setEditing(null); onChanged() }} />
      )}
      {deleting !== null && (
        <ConfirmDialog title="Delete this entry?" action="Delete entry" error={remove.error} busy={remove.isPending}
          onClose={() => setDeleting(null)} onConfirm={() => remove.mutate(deleting)}>
          {nameOf(store)} forgets “{deleting}”. This can't be undone.
        </ConfirmDialog>
      )}
    </Box>
  )
}
