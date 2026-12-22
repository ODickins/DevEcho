import { useState, type ReactNode } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Badge, Button, Callout, Checkbox, Dialog, DropdownMenu, Flex, IconButton, Switch, Table, Text, TextField } from '@radix-ui/themes'
import { ChevronDownIcon, ChevronRightIcon, DotsHorizontalIcon, DownloadIcon, Pencil1Icon, TrashIcon } from '@radix-ui/react-icons'
import { api, type Flow, type FlowGroup } from '../api'
import { GroupField, MAX_GROUP_NAME } from './GroupField'

/** A stretch of the flows list: a group, or the flows in none (group is null). */
export interface FlowSection {
  group: FlowGroup | null
  flows: Flow[]
}

/** What the table shows, top to bottom: headings and flows. Pages are cut from this. */
export type FlowRow = { section: FlowSection; flow: Flow | null }

const NO_GROUP = 'none'
export const sectionKey = (section: FlowSection) => section.group?.id ?? NO_GROUP

/** Splits flows by group, by name, with the ungrouped ones last. Empty groups are kept only when asked for. */
export function toSections(flows: Flow[], groups: FlowGroup[], keepEmpty: boolean): FlowSection[] {
  const sections: FlowSection[] = groups.map((group) => ({ group, flows: flows.filter((f) => f.group === group.name) }))
  const known = new Set(groups.map((g) => g.name))
  const rest = flows.filter((f) => !f.group || !known.has(f.group))
  return [...sections.filter((s) => keepEmpty || s.flows.length > 0), ...(rest.length > 0 ? [{ group: null, flows: rest }] : [])]
}

/** One page of rows. A page that starts inside a group repeats its heading. */
export function pageRows(rows: FlowRow[], page: number, size: number): FlowRow[] {
  const cut = rows.slice(page * size, (page + 1) * size)
  return cut[0]?.flow ? [{ section: cut[0].section, flow: null }, ...cut] : cut
}

const COLLAPSED_KEY = 'devecho-collapsed-groups'

/** Which groups are folded away, remembered in this browser. */
export function useCollapsed() {
  const [collapsed, setCollapsed] = useState<Set<string>>(() => {
    try {
      const stored: unknown = JSON.parse(localStorage.getItem(COLLAPSED_KEY) ?? '[]')
      return new Set(Array.isArray(stored) ? stored.filter((v): v is string => typeof v === 'string') : [])
    } catch {
      return new Set()
    }
  })
  const toggle = (key: string) => {
    const next = new Set(collapsed)
    if (!next.delete(key)) next.add(key)
    setCollapsed(next)
    try {
      localStorage.setItem(COLLAPSED_KEY, JSON.stringify([...next]))
    } catch {
      // Storage is off: it lasts until the page reloads.
    }
  }
  return { collapsed, toggle }
}

/** A group's heading in the flows table: its switch, name, how many flows it has, and what you can do with it. */
export function GroupHeadingRow({ section, open, onToggleOpen, selecting, checked, onCheck, busy, onSwitch, onRename, onExport, onDelete }: {
  section: FlowSection
  open: boolean
  onToggleOpen: () => void
  selecting: boolean
  checked: boolean | 'indeterminate'
  onCheck: () => void
  busy: boolean
  onSwitch: (enabled: boolean) => void
  onRename: () => void
  onExport: () => void
  onDelete: () => void
}) {
  const { group, flows } = section
  const name = group?.name ?? 'No group'
  return (
    <Table.Row align="center" className="group-row">
      <Table.Cell>
        {selecting
          ? <Checkbox size="3" checked={checked} disabled={flows.length === 0} aria-label={`Select ${name}`} onCheckedChange={onCheck} />
          : group && <Switch checked={group.enabled} disabled={busy} aria-label={`${name} group enabled`} onCheckedChange={onSwitch} />}
      </Table.Cell>
      <Table.Cell colSpan={4}>
        {/* The menu sits by the name, not at the row's far end, which can be scrolled out of view. */}
        <Flex align="center" gap="4">
          <button type="button" className="group-toggle" aria-expanded={open} onClick={onToggleOpen}>
            {open ? <ChevronDownIcon /> : <ChevronRightIcon />}
            <Text size="2" weight="bold" truncate color={group?.enabled === false ? 'gray' : undefined}>{name}</Text>
            <Text size="1" color="gray" style={{ whiteSpace: 'nowrap' }}>{flows.length} flow{flows.length === 1 ? '' : 's'}</Text>
            {group?.enabled === false && <Badge size="1" color="gray" variant="soft">Off</Badge>}
          </button>
          {group && !selecting && (
            <DropdownMenu.Root>
              <DropdownMenu.Trigger>
                <IconButton variant="ghost" color="gray" aria-label={`Actions for ${name}`}><DotsHorizontalIcon /></IconButton>
              </DropdownMenu.Trigger>
              <DropdownMenu.Content align="end">
                <DropdownMenu.Item onSelect={onRename}><Pencil1Icon /> Rename</DropdownMenu.Item>
                <DropdownMenu.Item disabled={flows.length === 0} onSelect={onExport}><DownloadIcon /> Export group</DropdownMenu.Item>
                <DropdownMenu.Separator />
                <DropdownMenu.Item color="red" onSelect={onDelete}><TrashIcon /> Delete group</DropdownMenu.Item>
              </DropdownMenu.Content>
            </DropdownMenu.Root>
          )}
        </Flex>
      </Table.Cell>
    </Table.Row>
  )
}

/** The frame the group dialogs share: a title, a line of help, a form, an error and two buttons. */
function GroupDialog({ title, help, action, color, disabled, pending, error, onSubmit, onClose, children }: {
  title: string
  help: ReactNode
  action: ReactNode
  color?: 'red'
  disabled?: boolean
  pending: boolean
  error?: string
  onSubmit: () => void
  onClose: () => void
  children?: ReactNode
}) {
  return (
    <Dialog.Root open onOpenChange={(open) => { if (!open) onClose() }}>
      <Dialog.Content maxWidth="440px">
        <form onSubmit={(e) => { e.preventDefault(); if (!disabled && !pending) onSubmit() }}>
          <Dialog.Title>{title}</Dialog.Title>
          <Dialog.Description size="2" mb="4">{help}</Dialog.Description>
          {children}
          {error && <Callout.Root color="red" size="1" mt="3"><Callout.Text>{error}</Callout.Text></Callout.Root>}
          <Flex gap="3" mt="5" justify="end">
            <Dialog.Close><Button type="button" variant="soft" color="gray">Cancel</Button></Dialog.Close>
            <Button type="submit" color={color} disabled={disabled} loading={pending}>{action}</Button>
          </Flex>
        </form>
      </Dialog.Content>
    </Dialog.Root>
  )
}

/** Makes a group, or renames one. */
export function GroupNameDialog({ group, onClose }: { group: FlowGroup | null; onClose: () => void }) {
  const queryClient = useQueryClient()
  const [name, setName] = useState(group?.name ?? '')
  const save = useMutation({
    mutationFn: () => (group ? api.updateFlowGroup(group.id, { name }) : api.createFlowGroup(name)),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      onClose()
    },
  })
  return (
    <GroupDialog title={group ? `Rename “${group.name}”` : 'New group'}
      help={group ? 'Its flows stay in it.' : 'It starts empty. Press Select on the Flows page to move flows into it, or pick it while editing a flow.'}
      action={group ? 'Rename' : 'Create group'} disabled={!name.trim()} pending={save.isPending} error={save.error?.message}
      onSubmit={() => save.mutate()} onClose={onClose}>
      <Text as="label" size="2" weight="medium" className="form-label">Name
        <TextField.Root value={name} placeholder="Name" maxLength={MAX_GROUP_NAME} autoFocus onChange={(e) => setName(e.target.value)} />
      </Text>
    </GroupDialog>
  )
}

export function DeleteGroupDialog({ group, flows, onClose }: { group: FlowGroup; flows: Flow[]; onClose: () => void }) {
  const queryClient = useQueryClient()
  const remove = useMutation({
    mutationFn: () => api.deleteFlowGroup(group.id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      onClose()
    },
  })
  const waking = group.enabled ? 0 : flows.filter((f) => f.enabled).length
  return (
    <GroupDialog title={`Delete the group “${group.name}”?`} color="red" action={<><TrashIcon /> Delete group</>}
      help={flows.length === 0 ? 'It has no flows.' : `We keep its ${flows.length === 1 ? 'flow' : `${flows.length} flows`}, under “No group”.`}
      pending={remove.isPending} error={remove.error?.message} onSubmit={() => remove.mutate()} onClose={onClose}>
      {waking > 0 && (
        <Callout.Root color="amber" size="1">
          <Callout.Text>
            The group is off, so {waking === 1 ? '1 flow that is switched on starts' : `${waking} flows that are switched on start`} answering requests again.
          </Callout.Text>
        </Callout.Root>
      )}
    </GroupDialog>
  )
}

export function MoveFlowsDialog({ ids, onMoved, onClose }: { ids: string[]; onMoved: () => void; onClose: () => void }) {
  const queryClient = useQueryClient()
  // Nothing picked to begin with, so nobody takes flows out of their groups by accident.
  const [group, setGroup] = useState<string | null>(null)
  const move = useMutation({
    mutationFn: () => api.moveFlows(ids, group ?? ''),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      onMoved()
    },
  })
  return (
    <GroupDialog title={`Move ${ids.length} flow${ids.length === 1 ? '' : 's'}`}
      help="Pick a group, or make a new one. A flow is in one group at a time, and stops answering while its group is off."
      action="Move" disabled={group === null} pending={move.isPending} error={move.error?.message} onSubmit={() => move.mutate()} onClose={onClose}>
      <Text as="div" size="2" weight="medium" className="form-label">Group
        <GroupField value={group} onChange={setGroup} />
      </Text>
    </GroupDialog>
  )
}
