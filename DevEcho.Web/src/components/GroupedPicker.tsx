import { useMemo } from 'react'
import { Button, Text } from '@radix-ui/themes'
import { ChevronDownIcon } from '@radix-ui/react-icons'
import type { ProcessorField } from '../api'
import { OptionPicker, type PickerOption } from './OptionPicker'

/** A field's "group.item" options with "Group › Item" labels, as picker options. */
export function groupedOptions(field: ProcessorField | undefined): PickerOption[] {
  return (field?.options ?? []).map((v, i) => {
    const [group, label] = (field?.optionLabels?.[i] ?? v).split(' › ')
    return { value: v, group: label ? group : 'Other', label: label ?? group }
  })
}

/** The two-step picker as a form control that shows the chosen option, for a groupedSelect field. */
export function GroupedPicker({ field, value, onChange }: { field: ProcessorField; value: unknown; onChange: (value: unknown) => void }) {
  const options = useMemo(() => groupedOptions(field), [field])
  const current = options.find((o) => o.value === value)
  return (
    <OptionPicker options={options} value={value} onPick={(o) => onChange(o.value)} searchPlaceholder={`Search ${options.length} kinds, e.g. vin`}
      trigger={(
        <Button variant="surface" color="gray" style={{ width: '100%', minWidth: 0, justifyContent: 'space-between' }}>
          <Text truncate style={{ minWidth: 0 }}>
            {current ? <><Text color="gray">{current.group} › </Text>{current.label}</> : typeof value === 'string' && value ? value : 'Choose…'}
          </Text>
          <ChevronDownIcon />
        </Button>
      )} />
  )
}
