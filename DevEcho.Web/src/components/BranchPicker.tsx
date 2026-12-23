import { useState } from 'react'
import {
  Badge, Box, Button, Flex, IconButton, Popover, ScrollArea, Separator, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  ArrowDownIcon, ArrowUpIcon, ChevronDownIcon, LockClosedIcon, MagnifyingGlassIcon, PauseIcon, PlayIcon, PlusIcon, TrashIcon,
} from '@radix-ui/react-icons'
import type { Branch } from '../api'
import { RightClickMenu, type MenuEntry } from './ActionMenu'
import { ConfirmDialog } from './ConfirmDialog'
import { branchStatus, describeConditions } from '../branches'
import { statusColor } from '../format'

interface Props {
  branches: Branch[]
  selected: number
  /** Branch indexes that have validation errors. */
  withErrors: Set<number>
  onSelect: (index: number) => void
  onAdd: () => void
  onMove: (index: number, delta: number) => void
  onRemove: (index: number) => void
  onSwitch: (index: number, enabled: boolean) => void
}

function StatusBadge({ branch }: { branch: Branch }) {
  const status = branchStatus(branch)
  const code = Number(status)
  return <Badge color={Number.isNaN(code) ? 'violet' : statusColor(code)} variant="soft">{status}</Badge>
}

/** Dropdown for choosing which branch to edit, with a filter box for flows with many branches. */
export function BranchPicker({ branches, selected, withErrors, onSelect, onAdd, onMove, onRemove, onSwitch }: Props) {
  const [open, setOpen] = useState(false)
  const [filter, setFilter] = useState('')
  const [deleting, setDeleting] = useState<number | null>(null)
  const current = branches[selected]
  const regularCount = branches.filter((b) => !b.isCatchAll).length
  const term = filter.trim().toLowerCase()
  const visible = branches
    .map((branch, index) => ({ branch, index }))
    .filter(({ branch }) => !term
      || branch.name.toLowerCase().includes(term)
      || describeConditions(branch).toLowerCase().includes(term))

  const canMoveUp = (index: number) => !branches[index]?.isCatchAll && index > 0
  const canMoveDown = (index: number) => !branches[index]?.isCatchAll && index < regularCount - 1
  const menuFor = (index: number): MenuEntry[] => {
    const branch = branches[index]
    if (!branch) return []
    return [
      {
        label: branch.enabled ? 'Disable' : 'Enable',
        icon: branch.enabled ? <PauseIcon /> : <PlayIcon />,
        onSelect: () => onSwitch(index, !branch.enabled),
      },
      'separator',
      ...(branch.isCatchAll ? [{ note: 'Always last' }] : [
        { label: 'Move up', icon: <ArrowUpIcon />, disabled: !canMoveUp(index), onSelect: () => onMove(index, -1) },
        { label: 'Move down', icon: <ArrowDownIcon />, disabled: !canMoveDown(index), onSelect: () => onMove(index, 1) },
        'separator' as const,
        { label: 'Delete', icon: <TrashIcon />, color: 'red' as const, onSelect: () => setDeleting(index) },
      ]),
    ]
  }

  return (
    <Flex gap="2" align="center" wrap="wrap" className="branch-picker">
      <Popover.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) setFilter('') }}>
        <RightClickMenu entries={() => menuFor(selected)}>
          <Popover.Trigger>
            <Button className="branch-picker-trigger" variant="surface" color="gray" size="3" style={{ flexGrow: 1, flexBasis: 0, minWidth: 0, overflow: 'hidden', justifyContent: 'space-between' }}>
              <Flex gap="2" align="center" style={{ minWidth: 0, flexShrink: 1, overflow: 'hidden' }}>
                {current?.isCatchAll ? <LockClosedIcon /> : <Badge radius="full" variant="solid" className="num-badge">{selected + 1}</Badge>}
                <Text weight="medium" truncate style={{ minWidth: 0, flexShrink: 1, maxWidth: '60%' }}>{current?.name || 'Unnamed branch'}</Text>
                {current?.isDraft && <Badge color="amber" variant="soft">Draft</Badge>}
                {current && <StatusBadge branch={current} />}
                <Text size="1" color="gray" truncate style={{ minWidth: 0, flexShrink: 3 }}>{current ? describeConditions(current) : ''}</Text>
              </Flex>
              <Flex gap="2" align="center" flexShrink="0">
                <Text size="1" color="gray" wrap="nowrap">{branches.length} branches</Text>
                <ChevronDownIcon />
              </Flex>
            </Button>
          </Popover.Trigger>
        </RightClickMenu>
        <Popover.Content width="560px" align="start">
          <Flex direction="column" gap="2">
            <TextField.Root placeholder="Filter branches" value={filter} autoFocus onChange={(e) => setFilter(e.target.value)}>
              <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
            </TextField.Root>
            <ScrollArea type="auto" scrollbars="vertical" style={{ maxHeight: 360 }}>
              <Flex direction="column" gap="1" pr="2">
                {visible.map(({ branch, index }) => (
                  <RightClickMenu key={index} entries={() => menuFor(index)}>
                    <Button
                      variant={index === selected ? 'soft' : 'ghost'}
                      color="gray"
                      highContrast={!branch.isCatchAll}
                      style={{ justifyContent: 'flex-start', height: 'auto', padding: '8px', margin: 0, opacity: branch.enabled ? 1 : 0.6 }}
                      onClick={() => { onSelect(index); setOpen(false); setFilter('') }}
                    >
                      <Flex gap="3" align="center" width="100%">
                        {branch.isCatchAll
                          ? <Badge radius="full" color="gray" variant="solid" className="num-badge"><LockClosedIcon /></Badge>
                          : <Badge radius="full" variant="solid" className="num-badge">{index + 1}</Badge>}
                        <Box flexGrow="1" style={{ minWidth: 0, textAlign: 'left' }}>
                          <Text as="div" size="2" weight="medium" color={branch.isCatchAll ? 'gray' : undefined} truncate>
                            {branch.name || 'Unnamed branch'}
                            {!branch.enabled && <Text color="gray" weight="regular"> (off)</Text>}
                            {branch.isDraft && <Badge ml="2" color="amber" variant="soft">Draft</Badge>}
                          </Text>
                          <Text as="div" size="1" color="gray" truncate>{describeConditions(branch)}</Text>
                        </Box>
                        {withErrors.has(index) && <Badge color="red">Fix</Badge>}
                        <StatusBadge branch={branch} />
                      </Flex>
                    </Button>
                  </RightClickMenu>
                ))}
                {visible.length === 0 && <Text size="2" color="gray">No branches match.</Text>}
              </Flex>
            </ScrollArea>
            <Separator size="4" />
            <Button variant="soft" onClick={() => { onAdd(); setOpen(false); setFilter('') }}>
              <PlusIcon /> Add branch
            </Button>
          </Flex>
        </Popover.Content>
      </Popover.Root>

      <Tooltip content="Move branch up">
        <IconButton variant="soft" color="gray" size="3" aria-label="Move branch up"
          disabled={!canMoveUp(selected)} onClick={() => onMove(selected, -1)}>
          <ArrowUpIcon />
        </IconButton>
      </Tooltip>
      <Tooltip content="Move branch down">
        <IconButton variant="soft" color="gray" size="3" aria-label="Move branch down"
          disabled={!canMoveDown(selected)} onClick={() => onMove(selected, 1)}>
          <ArrowDownIcon />
        </IconButton>
      </Tooltip>
      <IconButton variant="soft" color="red" size="3" aria-label="Delete branch" disabled={!current || current.isCatchAll}
        onClick={() => setDeleting(selected)}>
        <TrashIcon />
      </IconButton>
      {deleting !== null && (
        <ConfirmDialog title={`Delete “${branches[deleting]?.name || 'Unnamed branch'}”?`} action="Delete branch"
          onClose={() => setDeleting(null)} onConfirm={() => { onRemove(deleting); setDeleting(null) }}>
          Its conditions and processors are removed when you save the flow.
        </ConfirmDialog>
      )}
    </Flex>
  )
}
