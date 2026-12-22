import { Box, Button, Flex, IconButton, Switch, TextField } from '@radix-ui/themes'
import { Cross2Icon, PlusIcon } from '@radix-ui/react-icons'
import { ScribanField } from './helper/ScribanField'

export interface Row {
  name: string
  value: string
  enabled: boolean
}

/** Editable name/value list with per-row enable checkboxes (query params, headers, form fields). */
export function KeyValueRows({ rows, onChange, namePlaceholder, addLabel, templates }: {
  rows: Row[]
  onChange: (rows: Row[]) => void
  namePlaceholder: string
  addLabel: string
  /** Values are Scriban templates (the example request), so each gets the template helper. */
  templates?: boolean
}) {
  const set = (index: number, patch: Partial<Row>) => onChange(rows.map((r, i) => (i === index ? { ...r, ...patch } : r)))
  return (
    <Flex direction="column" gap="3">
      {rows.map((row, index) => (
        <Flex key={index} gap="3" align="center" style={{ opacity: row.enabled ? 1 : 0.5 }}>
          <Switch checked={row.enabled} onCheckedChange={(enabled) => set(index, { enabled })} aria-label="Send this row" />
          <Box width="40%">
            <TextField.Root size="2" placeholder={namePlaceholder} value={row.name}
              style={{ fontFamily: 'var(--code-font-family)' }} onChange={(e) => set(index, { name: e.target.value })} />
          </Box>
          <Box flexGrow="1" minWidth="0">
            {templates ? (
              <ScribanField label={row.name.trim() || 'Value'} placeholder="Value or {{ template }}" value={row.value}
                onChange={(value) => set(index, { value })} />
            ) : (
              <TextField.Root size="2" placeholder="value" value={row.value}
                style={{ fontFamily: 'var(--code-font-family)' }} onChange={(e) => set(index, { value: e.target.value })} />
            )}
          </Box>
          <IconButton size="2" variant="ghost" color="gray" aria-label="Remove" onClick={() => onChange(rows.filter((_, i) => i !== index))}>
            <Cross2Icon />
          </IconButton>
        </Flex>
      ))}
      <Box>
        <Button size="2" variant="soft" color="gray" onClick={() => onChange([...rows, { name: '', value: '', enabled: true }])}>
          <PlusIcon /> {addLabel}
        </Button>
      </Box>
    </Flex>
  )
}
