import {
  Badge, Box, Button, Callout, Card, Code, Flex, Heading, Separator, Switch, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import { ArrowLeftIcon, ArrowRightIcon, EnterIcon, LockClosedIcon, PauseIcon, PlayIcon, PlusIcon, TrashIcon } from '@radix-ui/react-icons'
import { useEffect, useState } from 'react'
import { RESPONSE_SETUP, SECTION, type Branch, type Condition, type ProcessorStep, type ProcessorType } from '../api'
import type { MenuEntry } from './ActionMenu'
import { ConditionRow } from './ConditionRow'
import { ProcessorCard } from './ProcessorCard'
import { ProcessorPills } from './ProcessorPills'
import { ProcessorPicker } from './ProcessorPicker'
import { FieldError } from './FieldError'
import { StepScope } from './helper/HelperScope'
import { onLeave, useValidation } from './ValidationScope'
import { errorsWithin, exact, indexes, unclaimedBranchErrors } from '../validation'

interface Props {
  branch: Branch
  index: number
  processorTypes: ProcessorType[]
  /** The errors to show (already filtered to touched fields, or all after a save attempt). */
  errors: Record<string, string[]>
  /** Opens this step; a new seq opens it again (e.g. after another failed save). */
  jumpStep?: { step: number; seq: number } | null
  onChange: (branch: Branch) => void
}

export function newStep(type: ProcessorType): ProcessorStep {
  const settings: Record<string, unknown> = {}
  for (const field of type.fields) {
    if (field.default !== null && field.default !== undefined) settings[field.key] = structuredClone(field.default)
  }
  return { type: type.type, enabled: true, settings }
}

const NEW_CONDITION: Condition = { source: 'header', key: '', operator: 'equals', value: '', ignoreCase: false }

export function BranchCard({ branch, index, processorTypes, errors, jumpStep, onChange }: Props) {
  const prefix = `branches[${index}]`
  const validation = useValidation()
  const otherErrors = unclaimedBranchErrors(errors, index)
  const typesByName = new Map(processorTypes.map((t) => [t.type, t]))
  const set = (patch: Partial<Branch>) => onChange({ ...branch, ...patch })
  const bodyWriter = branch.processors.map((p) => typesByName.get(p.type)).find((t) => t?.isBodyWriter)

  const setCondition = (i: number, condition: Condition) => {
    const before = branch.conditions[i]
    set({ conditions: branch.conditions.map((c, j) => (j === i ? condition : c)) })
    // Picked values are checked straight away; typed ones when focus leaves the condition.
    if (before.source !== condition.source || before.operator !== condition.operator || before.ignoreCase !== condition.ignoreCase) {
      validation.touch(`${prefix}.conditions[${i}]`)
    }
  }
  const removeCondition = (i: number) => {
    set({ conditions: branch.conditions.filter((_, j) => j !== i) })
    validation.remap(`${prefix}.conditions`, indexes(branch.conditions.length).filter((j) => j !== i))
    validation.check()
  }
  const setProcessor = (i: number, step: ProcessorStep) =>
    set({ processors: branch.processors.map((p, j) => (j === i ? step : p)) })
  const [selectedStep, setSelectedStep] = useState(jumpStep?.step ?? 0)
  useEffect(() => {
    if (jumpStep) setSelectedStep(jumpStep.step)
    // Only a new jump moves the selection; the step number alone changes as steps move.
  }, [jumpStep?.seq])
  const count = branch.processors.length
  const current = Math.min(selectedStep, Math.max(count - 1, 0))
  const lockedIndex = branch.processors[0]?.type === RESPONSE_SETUP ? 0 : -1
  const reorder = (from: number, to: number) => {
    const next = [...branch.processors]
    const order = indexes(next.length)
    const [step] = next.splice(from, 1)
    const [was] = order.splice(from, 1)
    next.splice(to, 0, step)
    order.splice(to, 0, was)
    set({ processors: next })
    validation.remap(`${prefix}.processors`, order)
    validation.touch(exact(`${prefix}.processors`))
    // Keep the open pill open wherever it moved to.
    setSelectedStep(current === from ? to : current > from && current <= to ? current - 1 : current < from && current >= to ? current + 1 : current)
  }
  const moveProcessor = (i: number, delta: number) => reorder(i, i + delta)
  const removeProcessor = (i: number) => {
    set({ processors: branch.processors.filter((_, j) => j !== i) })
    validation.remap(`${prefix}.processors`, indexes(count).filter((j) => j !== i))
    validation.touch(exact(`${prefix}.processors`))
    setSelectedStep(Math.max(0, i <= current ? current - 1 : current))
  }
  const stepHasErrors = (i: number) => {
    const p = `${prefix}.processors[${i}]`
    return Object.keys(errors).some((k) => (k === p || k.startsWith(p + '.')) && errors[k]?.length)
  }
  /** Right-clicking a step's pill or header: the same things its header has buttons for. */
  const stepMenu = (i: number): MenuEntry[] => {
    const step = branch.processors[i]
    const open: MenuEntry = i !== current && { label: 'Open', icon: <EnterIcon />, onSelect: () => setSelectedStep(i) }
    if (i === lockedIndex) return [open, 'separator', { note: 'Always runs first' }]
    return [
      open,
      {
        label: step.enabled ? 'Disable' : 'Enable',
        icon: step.enabled ? <PauseIcon /> : <PlayIcon />,
        onSelect: () => { setProcessor(i, { ...step, enabled: !step.enabled }); validation.check() },
      },
      'separator',
      { label: 'Move earlier', icon: <ArrowLeftIcon />, disabled: i <= lockedIndex + 1, onSelect: () => moveProcessor(i, -1) },
      { label: 'Move later', icon: <ArrowRightIcon />, disabled: i >= count - 1, onSelect: () => moveProcessor(i, 1) },
      'separator',
      { label: 'Delete', icon: <TrashIcon />, color: 'red', onSelect: () => removeProcessor(i) },
    ]
  }
  const stepName = (i: number) => {
    const step = branch.processors[i]
    const title = step?.type === SECTION && typeof step.settings?.title === 'string' ? step.settings.title.trim() : ''
    return step?.name?.trim() || title || typesByName.get(step?.type)?.name || step?.type
  }

  return (
    <Card
      size={{ initial: '2', sm: '3' }}
      variant={branch.isCatchAll ? 'classic' : 'surface'}
      style={{
        opacity: branch.enabled ? 1 : 0.6,
        background: branch.isCatchAll ? 'var(--gray-a3)' : undefined,
      }}
    >
      <Flex direction="column" gap="4">
        {branch.isCatchAll ? (
          <Flex gap="3" align="center">
            <Tooltip content="Every flow ends with a Catch-all. It can't be deleted, moved or given conditions.">
              <Badge size="2" radius="full" color="gray" variant="solid" className="num-badge num-badge-lg"><LockClosedIcon /></Badge>
            </Tooltip>
            <Box flexGrow="1">
              <Heading size="3" color="gray">Catch-all</Heading>
              <Text size="1" color="gray">Answers every request the branches above didn't match.</Text>
              <FieldError errors={errorsWithin(errors, `${prefix}.name`)} />
            </Box>
            <Tooltip content={branch.enabled
              ? 'Turn off to let unmatched requests fall through to other flows'
              : 'Off: unmatched requests fall through to other flows'}>
              <Switch color="gray" checked={branch.enabled}
                onCheckedChange={(enabled) => { set({ enabled }); validation.check() }} />
            </Tooltip>
          </Flex>
        ) : (
          <>
            <Flex gap="3" align="center">
              <Badge size="2" radius="full" variant="solid" className="num-badge num-badge-lg">{index + 1}</Badge>
              <Box flexGrow="1">
                <TextField.Root size="3" value={branch.name} placeholder="Branch name"
                  onChange={(e) => set({ name: e.target.value })} onBlur={() => validation.touch(`${prefix}.name`)} />
              </Box>
              <Tooltip content={branch.enabled ? 'Branch enabled' : 'Branch disabled'}>
                <Switch checked={branch.enabled} onCheckedChange={(enabled) => { set({ enabled }); validation.check() }} />
              </Tooltip>
            </Flex>
            <FieldError errors={errorsWithin(errors, `${prefix}.name`)} />
            {branch.isDraft && (
              <Callout.Root color="amber" size="1">
                <Callout.Text>
                  <Flex gap="3" align="center" justify="between">
                    <span>Recorded by a Proxy step from a real reply. It stays off until you keep it.</span>
                    <Button size="1" color="amber"
                      onClick={() => { set({ isDraft: false, enabled: true }); validation.check() }}>Keep</Button>
                  </Flex>
                </Callout.Text>
              </Callout.Root>
            )}

            <Box>
              <Flex justify="between" align="baseline" mb="3" gap="3" wrap="wrap">
                <Heading as="h3" size="3">When</Heading>
                <Text size="1" color="gray">
                  {branch.conditions.length === 0 ? 'No conditions yet, so this branch matches every request.' : 'All of these must be true.'}
                </Text>
              </Flex>
              <Flex direction="column" gap="3">
                {branch.conditions.map((condition, i) => (
                  <Box key={i} onBlur={onLeave(() => validation.touch(`${prefix}.conditions[${i}]`))}>
                    <StepScope.Provider value={{ branch, index: 0, condition: true }}>
                      <ConditionRow
                        condition={condition}
                        errors={errorsWithin(errors, `${prefix}.conditions[${i}]`)}
                        onChange={(c) => setCondition(i, c)}
                        onRemove={() => removeCondition(i)}
                      />
                    </StepScope.Provider>
                  </Box>
                ))}
                <Box>
                  <Button variant="soft" color="gray"
                    onClick={() => { set({ conditions: [...branch.conditions, { ...NEW_CONDITION }] }); validation.check() }}>
                    <PlusIcon /> Add condition
                  </Button>
                </Box>
              </Flex>
            </Box>
          </>
        )}

        <FieldError errors={otherErrors.length ? otherErrors : undefined} />

        <Separator size="4" />

        <Box>
          <Flex justify="between" align="baseline" mb="3" gap="3" wrap="wrap">
            <Heading as="h3" size="3">Processors</Heading>
            <Text size="1" color="gray">
              Run in order. Templates see <Code size="1">request</Code>, <Code size="1">response</Code>,{' '}
              <Code size="1">previous</Code>, <Code size="1">steps</Code> and <Code size="1">vars</Code>.
            </Text>
          </Flex>
          <FieldError errors={errors[`${prefix}.processors`]} />
          <Flex direction="column" gap="3">
            <ProcessorPills
              steps={branch.processors}
              typesByName={typesByName}
              selected={current}
              lockedIndex={lockedIndex}
              hasErrors={stepHasErrors}
              onSelect={setSelectedStep}
              onReorder={reorder}
              menuFor={stepMenu}
            >
              <ProcessorPicker processorTypes={processorTypes} bodyWriter={bodyWriter}
                onPick={(t) => {
                  // A step that looks at the finished answer (Check response) stays at the end.
                  const last = t.runsLast ? -1 : branch.processors.findIndex((p) => typesByName.get(p.type)?.runsLast)
                  const at = last < 0 ? count : last
                  set({ processors: branch.processors.toSpliced(at, 0, newStep(t)) })
                  if (at < count) validation.remap(`${prefix}.processors`, indexes(count).toSpliced(at, 0, -1))
                  // Only the list and the pick are touched: the new step's fields stay quiet until visited.
                  validation.touch(exact(`${prefix}.processors`))
                  validation.touch(`${prefix}.processors[${at}].type`)
                  setSelectedStep(at)
                }} />
            </ProcessorPills>
            <Text size="1" color="gray">Click a step to open it, drag it to change the order, or right-click it for more.</Text>

            {count > 0 && (
              <StepScope.Provider value={{ branch, index: current }}>
                <ProcessorCard
                  key={current}
                  step={branch.processors[current]}
                  type={typesByName.get(branch.processors[current].type)}
                  index={current}
                  locked={current === lockedIndex}
                  canMoveUp={current > lockedIndex + 1}
                  canMoveDown={current > lockedIndex && current < count - 1}
                  errorPrefix={`${prefix}.processors[${current}]`}
                  errors={errors}
                  onChange={(s) => setProcessor(current, s)}
                  onMove={(delta) => moveProcessor(current, delta)}
                  onRemove={() => removeProcessor(current)}
                  menu={() => stepMenu(current)}
                />
              </StepScope.Provider>
            )}

            {count > 1 && (
              <Flex justify="between" gap="3">
                <Button variant="ghost" color="gray" disabled={current === 0} onClick={() => setSelectedStep(current - 1)}>
                  <ArrowLeftIcon /> {current > 0 ? `${current}. ${stepName(current - 1)}` : 'Previous'}
                </Button>
                <Button variant="ghost" color="gray" disabled={current >= count - 1} onClick={() => setSelectedStep(current + 1)}>
                  {current < count - 1 ? `${current + 2}. ${stepName(current + 1)}` : 'Next'} <ArrowRightIcon />
                </Button>
              </Flex>
            )}
          </Flex>
        </Box>
      </Flex>
    </Card>
  )
}
