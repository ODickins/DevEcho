import { Badge, Box, Card, Flex, IconButton, Switch, Text, Tooltip } from '@radix-ui/themes'
import { ArrowLeftIcon, ArrowRightIcon, Cross2Icon, LockClosedIcon } from '@radix-ui/react-icons'
import type { ProcessorField, ProcessorStep, ProcessorType } from '../api'
import { effectiveSettings, isFieldVisible, ProcessorFieldEditor } from './ProcessorFieldEditor'
import { ProcessorExtras } from './ProcessorExtras'
import { RightClickMenu, type MenuEntry } from './ActionMenu'
import { FieldError } from './FieldError'
import { StepTitle } from './StepTitle'
import { onLeave, useValidation } from './ValidationScope'
import { checksNow, unclaimedStepErrors } from '../validation'

interface Props {
  step: ProcessorStep
  type: ProcessorType | undefined
  index: number
  /** Response Setup at the top of a branch: always on, can't move or be removed. */
  locked: boolean
  canMoveUp: boolean
  canMoveDown: boolean
  errorPrefix: string
  errors: Record<string, string[]>
  onChange: (step: ProcessorStep) => void
  onMove: (delta: number) => void
  onRemove: () => void
  /** What right-clicking the header offers. */
  menu: () => MenuEntry[]
}

export function ProcessorCard({ step, type, index, locked, canMoveUp, canMoveDown, errorPrefix, errors, onChange, onMove, onRemove, menu }: Props) {
  const settings = step.settings ?? {}
  const prefix = errorPrefix
  const validation = useValidation()
  // Shown as the step runs; only what's changed here is written back.
  const shown = effectiveSettings(type, settings)
  const fields = type?.fields.filter((field) => isFieldVisible(field, shown)) ?? []
  // Errors no field below shows (an unknown type, a hidden setting, a rule across settings): listed under the header.
  const otherErrors = unclaimedStepErrors(errors, prefix, fields.map((f) => f.key))
  // A saved secret belongs to where the step sends. Any setting can change that, so its error shows as soon as one is left.
  const sentSecrets = fields.filter((f) => JSON.stringify(settings[f.key] ?? '').includes('"enc:to:')).map((f) => f.key)
  const setField = (field: ProcessorField, value: unknown) => {
    const before = settings[field.key]
    onChange({ ...step, settings: { ...settings, [field.key]: value } })
    // Picks, uploads and added or removed rows are checked now; typing waits until focus leaves the field.
    if (checksNow(field, before, value)) validation.touch(`${prefix}.${field.key}`)
  }

  return (
    <Card size="1" variant="surface" style={{ padding: 0, opacity: step.enabled ? 1 : 0.6 }}>
      <RightClickMenu entries={menu}>
        <Flex className="proc-head" justify="between" align="center" gap="3">
          <Flex gap="3" align="center" style={{ minWidth: 0 }}>
            <Badge variant="soft" radius="full" size="2" className="num-badge num-badge-lg">
              {index + 1}
            </Badge>
            <Box style={{ minWidth: 0 }}>
              <Flex gap="2" align="center" wrap="wrap">
                <StepTitle name={step.name} fallback={type?.name ?? step.type} invalid={!!errors[`${prefix}.name`]}
                  onChange={(name) => { onChange({ ...step, name }); validation.touch(`${prefix}.name`) }} />
                {step.name?.trim() && <Text size="1" color="gray">{type?.name ?? step.type}</Text>}
                {type?.isBodyWriter && <Badge size="1" variant="soft">Body writer</Badge>}
              </Flex>
              <Text as="div" size="1" color="gray" truncate>
                {type?.description ?? 'This processor type is not available on the server.'}
              </Text>
            </Box>
          </Flex>
          {locked ? (
            <Tooltip content="Every branch starts with Response setup. It always runs and can't be moved or removed.">
              <Flex gap="1" align="center" flexShrink="0">
                <LockClosedIcon color="var(--gray-10)" />
                <Text size="1" color="gray">Always first</Text>
              </Flex>
            </Tooltip>
          ) : (
            <Flex gap="3" align="center" flexShrink="0">
              <Tooltip content={step.enabled ? 'On: this step runs' : 'Off: this step is skipped'}>
                <Switch size="1" checked={step.enabled}
                  onCheckedChange={(enabled) => { onChange({ ...step, enabled }); validation.check() }}
                  aria-label="Run this processor" />
              </Tooltip>
              <Flex gap="1" align="center">
                <IconButton size="2" variant="ghost" color="gray" disabled={!canMoveUp} onClick={() => onMove(-1)} aria-label="Move earlier">
                  <ArrowLeftIcon />
                </IconButton>
                <IconButton size="2" variant="ghost" color="gray" disabled={!canMoveDown} onClick={() => onMove(1)} aria-label="Move later">
                  <ArrowRightIcon />
                </IconButton>
                <IconButton size="2" variant="ghost" color="gray" onClick={onRemove} aria-label="Remove processor">
                  <Cross2Icon />
                </IconButton>
              </Flex>
            </Flex>
          )}
        </Flex>
      </RightClickMenu>

      <Flex direction="column" gap="4" p="4">
        <FieldError errors={otherErrors.length ? otherErrors : undefined} />
        <FieldError errors={errors[`${prefix}.name`]} />
        <div className="field-grid">
          {fields.map((field) => (
            <div key={field.key} className={`field-cell field-${fieldSize(field)}`}
              onBlur={onLeave(() => [field.key, ...sentSecrets].forEach((key) => validation.touch(`${prefix}.${key}`)))}>
              <ProcessorFieldEditor
                field={field}
                value={shown[field.key]}
                errors={fieldErrors(errors, `${prefix}.${field.key}`, field)}
                showRequired={validation.isTouched(`${prefix}.${field.key}`)}
                settings={shown}
                onChange={(value) => setField(field, value)}
              />
            </div>
          ))}
        </div>
        <ProcessorExtras step={step} onSetting={(key, value) => {
          onChange({ ...step, settings: { ...settings, [key]: value } })
          validation.touch(`${prefix}.${key}`)
        }} />
      </Flex>
    </Card>
  )
}

/** A field's own errors, plus errors in its rows ("actions[0].field") labelled by row and column. */
function fieldErrors(errors: Record<string, string[]>, key: string, field: ProcessorField): string[] | undefined {
  const own = errors[key] ?? []
  const nested = Object.entries(errors).flatMap(([k, messages]) => {
    const match = k.startsWith(`${key}[`) ? /^\[(\d+)\]\.(.+)$/.exec(k.slice(key.length)) : null
    if (!match) return []
    const column = field.columns?.find((c) => c.key === match[2])?.label ?? match[2]
    return messages.map((m) => `Row ${Number(match[1]) + 1}, ${column}: ${m}`)
  })
  const all = [...own, ...nested]
  return all.length ? all : undefined
}

/** How much of the row a setting needs: short ones (numbers, choices, switches) share a row, editors and tables take it all. */
function fieldSize(field: ProcessorField): 'short' | 'medium' | 'full' | 'switch' {
  switch (field.kind) {
    // A switch gets a row of its own, so it never sits level with another field's label.
    case 'switch':
      return 'switch'
    case 'number':
    case 'select':
      return 'short'
    case 'text':
    case 'password':
    case 'expression':
    case 'groupedSelect':
      return 'medium'
    default:
      return 'full'
  }
}
