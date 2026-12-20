import { useMemo, useState } from 'react'
import { Box, Button, Flex, Popover, ScrollArea, Text, TextField } from '@radix-ui/themes'
import { ChevronDownIcon, MagnifyingGlassIcon } from '@radix-ui/react-icons'
import type { ProcessorField } from '../api'

interface Option {
  value: string
  group: string
  label: string
}

/**
 * Two-step picker: a group on the left, its options on the right, with a search box across all of them.
 * Options are "group.item"; labels are "Group › Item".
 */
export function GroupedPicker({ field, value, onChange }: { field: ProcessorField; value: unknown; onChange: (value: unknown) => void }) {
  const options = useMemo<Option[]>(() => (field.options ?? []).map((v, i) => {
    const [group, label] = (field.optionLabels?.[i] ?? v).split(' › ')
    return { value: v, group: label ? group : 'Other', label: label ?? group }
  }), [field.options, field.optionLabels])
  const groups = useMemo(() => [...new Set(options.map((o) => o.group))], [options])

  const current = options.find((o) => o.value === value)
  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const [group, setGroup] = useState<string>(current?.group ?? groups[0] ?? '')
  const term = search.trim().toLowerCase()

  const matches = term
    ? options.filter((o) => o.label.toLowerCase().includes(term) || o.group.toLowerCase().includes(term) || o.value.toLowerCase().includes(term))
    : options.filter((o) => o.group === group)

  const pick = (option: Option) => {
    onChange(option.value)
    setOpen(false)
    setSearch('')
  }

  return (
    <Popover.Root open={open} onOpenChange={(o) => { setOpen(o); if (o) setGroup(current?.group ?? groups[0] ?? ''); else setSearch('') }}>
      <Popover.Trigger>
        <Button variant="surface" color="gray" style={{ width: '100%', minWidth: 0, justifyContent: 'space-between' }}>
          <Text truncate style={{ minWidth: 0 }}>
            {current ? <><Text color="gray">{current.group} › </Text>{current.label}</> : typeof value === 'string' && value ? value : 'Choose…'}
          </Text>
          <ChevronDownIcon />
        </Button>
      </Popover.Trigger>
      <Popover.Content width="560px" align="start" style={{ overflowX: 'hidden' }}>
        <Flex direction="column" gap="3">
          <TextField.Root placeholder={`Search ${options.length} kinds, e.g. vin`} value={search} autoFocus
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter' && matches.length > 0) pick(matches[0]) }}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>
          <Flex gap="3" style={{ height: 320 }}>
            {!term && (
              <Box width="170px" flexShrink="0" style={{ borderRight: '1px solid var(--gray-a5)' }}>
                <ScrollArea type="auto" scrollbars="vertical">
                  <Flex direction="column" gap="1" pr="2" style={{ width: 160 }}>
                    {groups.map((g) => (
                      <Button key={g} size="2" variant={g === group ? 'soft' : 'ghost'} color={g === group ? undefined : 'gray'}
                        highContrast={g !== group} style={{ justifyContent: 'space-between', margin: 0 }}
                        onClick={() => setGroup(g)}>
                        {g}
                        <Text size="1" color="gray">{options.filter((o) => o.group === g).length}</Text>
                      </Button>
                    ))}
                  </Flex>
                </ScrollArea>
              </Box>
            )}
            <Box flexGrow="1" minWidth="0">
              <ScrollArea type="auto" scrollbars="vertical">
                {/* Fixed width so the list can't grow wider than the popover and scroll sideways. */}
                <Flex direction="column" gap="1" pr="3" style={{ width: term ? 512 : 334 }}>
                  {matches.map((o) => (
                    <Button key={o.value} size="2" variant={o.value === value ? 'soft' : 'ghost'}
                      color={o.value === value ? undefined : 'gray'} highContrast={o.value !== value}
                      style={{ justifyContent: 'flex-start', margin: 0, minWidth: 0, overflow: 'hidden' }} onClick={() => pick(o)}>
                      <Text truncate>{term && <Text color="gray">{o.group} › </Text>}{o.label}</Text>
                    </Button>
                  ))}
                  {matches.length === 0 && <Text size="2" color="gray" m="2">Nothing matches “{search}”.</Text>}
                </Flex>
              </ScrollArea>
            </Box>
          </Flex>
        </Flex>
      </Popover.Content>
    </Popover.Root>
  )
}
