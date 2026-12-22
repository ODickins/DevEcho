import { Box, Flex, IconButton, Select, Switch, Text, TextField, Tooltip } from '@radix-ui/themes'
import { Cross2Icon } from '@radix-ui/react-icons'
import { CONDITION_OPERATORS, CONDITION_SOURCES, type Condition } from '../api'
import { FieldError } from './FieldError'
import { ScribanField } from './helper/ScribanField'

interface Props {
  condition: Condition
  errors?: string[]
  onChange: (condition: Condition) => void
  onRemove: () => void
}

export function ConditionRow({ condition, errors, onChange, onRemove }: Props) {
  const source = CONDITION_SOURCES.find((s) => s.value === condition.source)
  const operator = CONDITION_OPERATORS.find((o) => o.value === condition.operator)
  const isTemplate = condition.source === 'template'
  const set = (patch: Partial<Condition>) => onChange({ ...condition, ...patch })

  return (
    <Box>
      <Flex gap="3" align="center" wrap="wrap">
        <Select.Root value={condition.source} onValueChange={(v) => set({ source: v as Condition['source'] })}>
          <Select.Trigger style={{ width: 160 }} />
          <Select.Content>
            {CONDITION_SOURCES.map((s) => <Select.Item key={s.value} value={s.value}>{s.label}</Select.Item>)}
          </Select.Content>
        </Select.Root>

        {source?.keyLabel && (
          <Box width={condition.source === 'xml' ? '220px' : '170px'}>
            <TextField.Root placeholder={source.keyLabel} value={condition.key ?? ''}
              style={{ fontFamily: 'var(--code-font-family)' }}
              onChange={(e) => set({ key: e.target.value })} />
          </Box>
        )}

        {isTemplate ? (
          <Text size="2" color="gray">renders true:</Text>
        ) : (
          <Select.Root value={condition.operator} onValueChange={(v) => set({ operator: v as Condition['operator'] })}>
            <Select.Trigger style={{ width: 140 }} />
            <Select.Content>
              {CONDITION_OPERATORS.map((o) => <Select.Item key={o.value} value={o.value}>{o.label}</Select.Item>)}
            </Select.Content>
          </Select.Root>
        )}

        {(isTemplate || operator?.needsValue) && (
          <Box flexGrow="1" minWidth="160px">
            {isTemplate ? (
              <ScribanField label="Condition" placeholder="{{ request.json.amount > 100 }}" value={condition.value ?? ''}
                onChange={(value) => set({ value })} />
            ) : (
              <TextField.Root placeholder="value" value={condition.value ?? ''} style={{ fontFamily: 'var(--code-font-family)' }}
                onChange={(e) => set({ value: e.target.value })} />
            )}
          </Box>
        )}

        {!isTemplate && operator?.needsValue && (
          <Tooltip content="Ignore upper/lower case when comparing">
            <Text as="label" size="2" color="gray">
              <Flex gap="2" align="center">
                <Switch size="1" checked={condition.ignoreCase} onCheckedChange={(ignoreCase) => set({ ignoreCase })} />
                Ignore case
              </Flex>
            </Text>
          </Tooltip>
        )}

        <IconButton variant="ghost" color="gray" aria-label="Remove condition" onClick={onRemove}>
          <Cross2Icon />
        </IconButton>
      </Flex>
      {condition.source === 'xml' && (
        <Text as="p" size="1" color="gray" mt="1">
          Namespaces are ignored, so write //Body/Order/Id rather than //soap:Body/ns:Order/ns:Id. Functions work too, e.g. count(//Line).
        </Text>
      )}
      <FieldError errors={errors} />
    </Box>
  )
}
