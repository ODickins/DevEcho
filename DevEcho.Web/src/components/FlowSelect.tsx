import { useContext, useMemo } from 'react'
import { Link } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import { Button, Flex, Text } from '@radix-ui/themes'
import { ChevronDownIcon, ExternalLinkIcon } from '@radix-ui/react-icons'
import { api } from '../api'
import { FlowScope } from './helper/HelperScope'
import { OptionPicker, type PickerOption } from './OptionPicker'

/** Picks another flow, by group, and opens the picked one in a new tab. */
export function FlowSelect({ value, onChange }: { value: unknown; onChange: (value: unknown) => void }) {
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  const editing = useContext(FlowScope)?.flowId
  const options = useMemo<PickerOption[]>(() => (flows.data ?? [])
    .filter((f) => f.id !== editing)
    .sort((a, b) => (a.group ? 0 : 1) - (b.group ? 0 : 1) || (a.group ?? '').localeCompare(b.group ?? '') || a.name.localeCompare(b.name))
    .map((f) => ({ value: f.id, group: f.group || 'No group', label: `${f.name} (${f.method} ${f.pathTemplate})`, keywords: f.description ?? '' })),
  [flows.data, editing])
  const id = typeof value === 'string' ? value.toLowerCase() : ''
  const current = flows.data?.find((f) => f.id === id)
  const label = current ? current.name : id && !flows.isPending ? 'A flow we no longer have' : flows.isPending ? 'Loading…' : 'Choose a flow…'
  return (
    <Flex gap="3" align="center" wrap="wrap">
      <OptionPicker options={options} value={id} onPick={(o) => onChange(o.value)} searchPlaceholder={`Search ${options.length} flows`}
        trigger={(
          <Button variant="surface" color="gray" className="flow-select">
            <Text truncate style={{ minWidth: 0 }}>
              {label}{current && <Text color="gray"> {current.method} {current.pathTemplate}</Text>}
            </Text>
            <ChevronDownIcon />
          </Button>
        )} />
      {current && (
        <Button asChild variant="soft" color="gray">
          <Link to={`/flows/${current.id}`} target="_blank"><ExternalLinkIcon /> Open flow</Link>
        </Button>
      )}
    </Flex>
  )
}

/** The name of a flow a step calls, for read-only views. */
export function FlowName({ id }: { id: string }) {
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  const flow = flows.data?.find((f) => f.id === id.toLowerCase())
  if (!flow) return <Text size="2">{flows.isPending ? 'Loading…' : 'A flow we no longer have'}</Text>
  return <Text size="2">{flow.name} <Text color="gray">{flow.method} {flow.pathTemplate}</Text></Text>
}
