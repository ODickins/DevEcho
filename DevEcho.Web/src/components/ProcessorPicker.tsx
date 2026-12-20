import { useMemo, useState } from 'react'
import { Badge, Box, Button, Flex, Popover, ScrollArea, Text, TextField } from '@radix-ui/themes'
import { MagnifyingGlassIcon, PlusIcon } from '@radix-ui/react-icons'
import { PROCESSOR_GROUPS, RESPONSE_SETUP, type ProcessorCategory, type ProcessorType } from '../api'

interface Props {
  processorTypes: ProcessorType[]
  /** The branch's body writer, if it has one: other body writers can't be added. */
  bodyWriter?: ProcessorType
  onPick: (type: ProcessorType) => void
}

/**
 * Add processor: pick a group on the left, then a processor on the right, or search across all of them.
 * Same two-step shape as the Fake data picker.
 */
export function ProcessorPicker({ processorTypes, bodyWriter, onPick }: Props) {
  const types = useMemo(() => processorTypes.filter((t) => t.type !== RESPONSE_SETUP), [processorTypes])
  const groups = useMemo(() => {
    const known = PROCESSOR_GROUPS.filter((g) => types.some((t) => t.category === g.category))
    // A processor in a category the UI doesn't know yet still shows, under Other.
    const other = types.some((t) => !PROCESSOR_GROUPS.some((g) => g.category === t.category))
    return other ? [...known, { category: 'other' as const, label: 'Other', hint: undefined as string | undefined }] : known
  }, [types])

  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const [group, setGroup] = useState<ProcessorCategory | 'other'>(groups[0]?.category ?? 'body')
  const term = search.trim().toLowerCase()
  const inGroup = (t: ProcessorType, category: ProcessorCategory | 'other') =>
    category === 'other' ? !PROCESSOR_GROUPS.some((g) => g.category === t.category) : t.category === category
  const groupOf = (t: ProcessorType) => groups.find((g) => inGroup(t, g.category))?.label ?? 'Other'

  const matches = term
    ? types.filter((t) => t.name.toLowerCase().includes(term) || t.description.toLowerCase().includes(term) || t.type.includes(term)
      || groupOf(t).toLowerCase().includes(term))
    : types.filter((t) => inGroup(t, group))
  const blocked = (t: ProcessorType) => t.isBodyWriter && !!bodyWriter
  const current = groups.find((g) => g.category === group)

  const pick = (t: ProcessorType) => {
    if (blocked(t)) return
    onPick(t)
    setOpen(false)
    setSearch('')
  }

  return (
    <Popover.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) setSearch('') }}>
      <Popover.Trigger>
        <Button size="2" radius="full" variant="outline" color="gray">
          <PlusIcon /> Add processor
        </Button>
      </Popover.Trigger>
      <Popover.Content width="640px" maxWidth="calc(100vw - 24px)" align="start" style={{ overflowX: 'hidden' }}>
        <Flex direction="column" gap="3">
          <TextField.Root placeholder={`Search ${types.length} processors`} value={search} autoFocus
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => {
              const first = matches.find((t) => !blocked(t))
              if (e.key === 'Enter' && first) pick(first)
            }}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>
          <Flex gap="3" className="processor-picker-body">
            {!term && (
              <Box className="processor-picker-groups">
                <ScrollArea type="auto" scrollbars="vertical">
                  <Flex direction="column" gap="1" pr="2">
                    {groups.map((g) => (
                      <Button key={g.category} size="2" variant={g.category === group ? 'soft' : 'ghost'}
                        color={g.category === group ? undefined : 'gray'} highContrast={g.category !== group}
                        style={{ justifyContent: 'space-between', margin: 0 }} onClick={() => setGroup(g.category)}>
                        {g.label}
                        <Text size="1" color="gray">{types.filter((t) => inGroup(t, g.category)).length}</Text>
                      </Button>
                    ))}
                  </Flex>
                </ScrollArea>
              </Box>
            )}
            <Box flexGrow="1" minWidth="0">
              <ScrollArea type="auto" scrollbars="vertical">
                <Flex direction="column" gap="1" pr="3">
                  {!term && current?.hint && <Text size="1" color="gray" mx="2" mb="1">{current.hint}</Text>}
                  {bodyWriter && matches.some((t) => t.isBodyWriter) && (
                    <Text size="1" color="amber" mx="2" mb="1">This branch already has {bodyWriter.name}. Remove it to pick another body writer.</Text>
                  )}
                  {matches.map((t) => (
                    <Button key={t.type} size="3" variant="ghost" color="gray" highContrast disabled={blocked(t)}
                      className="processor-picker-item" onClick={() => pick(t)}>
                      <Flex direction="column" align="start" gap="1" minWidth="0" width="100%">
                        <Flex gap="2" align="center">
                          <Text size="2" weight="medium">{t.name}</Text>
                          {t.isBodyWriter && <Badge size="1" variant="soft">Body writer</Badge>}
                          {term && <Text size="1" color="gray">{groupOf(t)}</Text>}
                        </Flex>
                        <Text size="1" color="gray" className="processor-picker-description">{t.description}</Text>
                      </Flex>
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
