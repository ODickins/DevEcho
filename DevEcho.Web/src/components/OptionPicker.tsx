import { useMemo, useState, type ReactNode } from 'react'
import { Box, Button, Flex, Popover, ScrollArea, Text, TextField } from '@radix-ui/themes'
import { MagnifyingGlassIcon } from '@radix-ui/react-icons'

export interface PickerOption {
  value: string
  group: string
  label: string
  /** More words the search looks in, such as a description. */
  keywords?: string
}

/**
 * Two-step picker in a popover: a group on the left, its options on the right, with a search box across all of them.
 * With renderDetail, the option under the pointer (or focus) is explained below the list.
 */
export function OptionPicker({ options, value, onPick, trigger, searchPlaceholder, mono, renderDetail, detailHeight }: {
  options: PickerOption[]
  value?: unknown
  onPick: (option: PickerOption) => void
  /** The button that opens it. */
  trigger: ReactNode
  searchPlaceholder: string
  /** Show the options in the code font, for names typed in templates. */
  mono?: boolean
  renderDetail?: (option: PickerOption) => ReactNode
  /** Fixed, so the popover doesn't jump as the explanation changes length. */
  detailHeight?: number
}) {
  const groups = useMemo(() => [...new Set(options.map((o) => o.group))], [options])
  const current = options.find((o) => o.value === value)
  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const [picked, setPicked] = useState<string | null>(null)
  const [active, setActive] = useState<PickerOption | null>(null)
  const group = picked ?? current?.group ?? groups[0] ?? ''
  const term = search.trim().toLowerCase()

  const matches = useMemo(() => {
    if (!term) return options.filter((o) => o.group === group)
    // Names first, then groups and descriptions.
    const named = options.filter((o) => o.label.toLowerCase().includes(term) || o.value.toLowerCase().includes(term))
    const rest = options.filter((o) => !named.includes(o) && `${o.group} ${o.keywords ?? ''}`.toLowerCase().includes(term))
    return [...named, ...rest]
  }, [options, term, group])
  const shown = active && matches.includes(active) ? active : matches[0]

  const onOpenChange = (next: boolean) => {
    setOpen(next)
    setSearch('')
    setPicked(null)
    setActive(null)
  }
  const pick = (option: PickerOption) => {
    onPick(option)
    onOpenChange(false)
  }

  return (
    <Popover.Root open={open} onOpenChange={onOpenChange}>
      <Popover.Trigger>{trigger}</Popover.Trigger>
      <Popover.Content width="560px" align="start" style={{ overflowX: 'hidden' }}>
        <Flex direction="column" gap="3">
          <TextField.Root placeholder={searchPlaceholder} value={search} autoFocus
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter' && matches.length > 0) { e.preventDefault(); pick(matches[0]) } }}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>
          <Flex gap="3" style={{ height: detailHeight && detailHeight > 100 ? 260 : 320 }}>
            {!term && (
              <Box className="picker-groups" flexShrink="0" style={{ borderRight: '1px solid var(--gray-a5)' }}>
                <ScrollArea type="auto" scrollbars="vertical" className="fit-width">
                  <Flex direction="column" gap="1" pr="3">
                    {groups.map((g) => (
                      <Button key={g} size="2" variant={g === group ? 'soft' : 'ghost'} color={g === group ? undefined : 'gray'}
                        highContrast={g !== group} style={{ justifyContent: 'space-between', margin: 0 }}
                        onClick={() => { setPicked(g); setActive(null) }}>
                        <Text truncate>{g}</Text>
                        <Text size="1" color="gray">{options.filter((o) => o.group === g).length}</Text>
                      </Button>
                    ))}
                  </Flex>
                </ScrollArea>
              </Box>
            )}
            <Box flexGrow="1" minWidth="0">
              <ScrollArea type="auto" scrollbars="vertical" className="fit-width">
                <Flex direction="column" gap="1" pr="3">
                  {matches.map((o) => (
                    <Button key={o.value} size="2" variant={o.value === value ? 'soft' : 'ghost'}
                      color={o.value === value ? undefined : 'gray'} highContrast={o.value !== value} className={mono ? 'mono' : undefined}
                      style={{ justifyContent: 'flex-start', margin: 0, minWidth: 0, overflow: 'hidden' }}
                      onPointerEnter={() => setActive(o)} onFocus={() => setActive(o)} onClick={() => pick(o)}>
                      <Text truncate>{term && <Text color="gray">{o.group} › </Text>}{o.label}</Text>
                    </Button>
                  ))}
                  {matches.length === 0 && <Text size="2" color="gray" m="2">Nothing matches “{search}”.</Text>}
                </Flex>
              </ScrollArea>
            </Box>
          </Flex>
          {renderDetail && shown && (
            <Box className="picker-detail" style={{ height: detailHeight }}>{renderDetail(shown)}</Box>
          )}
        </Flex>
      </Popover.Content>
    </Popover.Root>
  )
}
