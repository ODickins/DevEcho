import { useEffect, useMemo, useRef, useState } from 'react'
import { Link, useNavigate, useSearchParams } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Dialog, Badge, Box, Button, Callout, Card, Code, DropdownMenu, Flex, Heading, IconButton, Link as TextLink, Select, Switch, Text, TextArea,
  TextField,
} from '@radix-ui/themes'
import { CopyIcon, CounterClockwiseClockIcon, IdCardIcon, LayersIcon, DotsHorizontalIcon, Link2Icon, TrashIcon } from '@radix-ui/react-icons'
import {
  ApiError, api, flowToInput, HTTP_METHODS, RESPONSE_SETUP, type Branch, type Flow, type FlowInput, type FlowValidation,
  type ProcessorType,
} from '../api'
import {
  countErrors, errorsWithin, exact, firstError, indexes, isWithin, remapErrors, remapTouched, renderedStepKeys, unclaimedFlowErrors,
  visibleErrors, type Errors,
} from '../validation'
import { ValidationScope, type ValidationApi } from './ValidationScope'
import { BranchCard, newStep } from './BranchCard'
import { BranchPicker } from './BranchPicker'
import { TestDialog } from './TestDialog'
import { DebugDialog } from './DebugDialog'
import { ExampleRequestCard } from './ExampleRequestCard'
import { FlowScope } from './helper/HelperScope'
import { ScribanHelp } from './ScribanHelp'
import { FlowVersionsDialog } from './FlowVersions'
import { GroupField } from './GroupField'
import { flowCallers, nameList } from '../flowCalls'
import { FieldError } from './FieldError'
import { ErrorCallout, PageBody, PageHeader } from './Page'

function newBranch(name: string, types: ProcessorType[] | undefined, isCatchAll = false): Branch {
  const responseSetup = types?.find((t) => t.type === RESPONSE_SETUP)
  return {
    name,
    enabled: true,
    isCatchAll,
    conditions: [],
    processors: responseSetup ? [newStep(responseSetup)] : [{ type: RESPONSE_SETUP, enabled: true, settings: { statusCode: '200' } }],
  }
}

function emptyFlow(types: ProcessorType[] | undefined): FlowInput {
  return {
    name: '',
    description: '',
    method: 'GET',
    pathTemplate: '/',
    priority: 0,
    enabled: true,
    group: '',
    branches: [newBranch('Catch-all', types, true)],
  }
}


export function FlowEditor({ flow }: { flow?: Flow }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const processorTypes = useQuery({ queryKey: ['processors'], queryFn: api.processors })

  const [original] = useState<FlowInput>(() => (flow ? flowToInput(flow) : emptyFlow(processorTypes.data)))
  const [draft, setDraft] = useState<FlowInput>(original)
  // Every error the server reported for the draft; only the visible ones (see validation.ts) are shown.
  const [errors, setErrors] = useState<Errors>({})
  // Paths the user has left or picked a value in. After a save attempt everything shows.
  const [touched, setTouched] = useState<Set<string>>(() => new Set())
  const [showAll, setShowAll] = useState(false)
  const [saveError, setSaveError] = useState<string | null>(null)
  const [checkingSave, setCheckingSave] = useState(false)
  const [confirmDelete, setConfirmDelete] = useState(false)
  const [showVersions, setShowVersions] = useState(false)
  // The step to open after a failed save: BranchCard selects it when seq changes.
  const [jump, setJump] = useState<{ branch: number; step: number | null; seq: number } | null>(null)
  // An unchanged group isn't sent: it may have been renamed or deleted elsewhere since the editor opened.
  const outgoing: FlowInput = flow && draft.group === original.group ? { ...draft, group: undefined } : draft
  const dirty = JSON.stringify(draft) !== JSON.stringify(original)

  // Checking the draft: each request bumps seq and aborts the one before, so an older answer never wins.
  const checkSeq = useRef(0)
  const checkAbort = useRef<AbortController | null>(null)
  const lastChecked = useRef<string | null>(null)
  const savingCheck = useRef(false)
  const [checkTick, setCheckTick] = useState(0)

  /** Asks the server about a draft. 'stale' when a newer check (or Discard) replaced it; throws when the server can't answer. */
  const validate = async (input: FlowInput, force = false): Promise<FlowValidation | 'stale' | 'same'> => {
    const body = JSON.stringify(input)
    // Leaving a field without changing anything needs no new request: the errors are already for this draft.
    if (!force && body === lastChecked.current) return 'same'
    // Save's own check is running: let it finish rather than abort it for a blur.
    if (!force && savingCheck.current) return 'stale'
    checkAbort.current?.abort()
    const controller = new AbortController()
    checkAbort.current = controller
    const mine = ++checkSeq.current
    lastChecked.current = body
    try {
      const result = await api.validateFlow(input, flow?.id, controller.signal)
      if (mine !== checkSeq.current) return 'stale'
      setErrors(result.errors ?? {})
      return result
    } catch (e) {
      if (mine !== checkSeq.current || (e instanceof DOMException && e.name === 'AbortError')) return 'stale'
      lastChecked.current = null
      throw e
    } finally {
      if (checkAbort.current === controller) checkAbort.current = null
    }
  }

  const stopChecking = () => {
    checkAbort.current?.abort()
    checkSeq.current++
    lastChecked.current = null
  }

  // Runs after the render that holds the change, so the check always sees the newest draft.
  useEffect(() => {
    if (checkTick === 0) return
    // A failed check on blur stays quiet: Save still checks, and the server has the last word.
    validate(draft).catch(() => {})
  }, [checkTick])

  useEffect(() => () => checkAbort.current?.abort(), [])

  const validation: ValidationApi = {
    touch: (path) => {
      setTouched((prev) => (prev.has(path) ? prev : new Set(prev).add(path)))
      setCheckTick((t) => t + 1)
    },
    check: () => setCheckTick((t) => t + 1),
    remap: (list, order) => {
      setTouched((prev) => remapTouched(prev, list, order))
      setErrors((prev) => remapErrors(prev, list, order))
    },
    isTouched: (path) => showAll || [...touched].some((t) => isWithin(path, t)),
  }

  const update = (patch: Partial<FlowInput>) => setDraft((d) => ({ ...d, ...patch }))
  const updateBranch = (index: number, branch: Branch) =>
    update({ branches: draft.branches.map((b, i) => (i === index ? branch : b)) })
  const moveBranch = (index: number, delta: number) => {
    const next = [...draft.branches]
    const order = indexes(next.length)
    const [branch] = next.splice(index, 1)
    const [was] = order.splice(index, 1)
    next.splice(index + delta, 0, branch)
    order.splice(index + delta, 0, was)
    update({ branches: next })
    validation.remap('branches', order)
    validation.touch(exact('branches'))
    setSelected(index + delta)
  }
  const removeBranch = (index: number) => {
    update({ branches: draft.branches.filter((_, i) => i !== index) })
    validation.remap('branches', indexes(draft.branches.length).filter((i) => i !== index))
    validation.touch(exact('branches'))
    setSelected(Math.max(0, index - 1))
  }
  const addBranch = () => {
    // New branches go just above the Catch-all, which always stays last.
    const branches = [...draft.branches]
    const order = indexes(branches.length)
    const catchAll = branches.findIndex((b) => b.isCatchAll)
    const at = catchAll < 0 ? branches.length : catchAll
    branches.splice(at, 0, newBranch(`Branch ${at + 1}`, processorTypes.data))
    order.splice(at, 0, -1)
    update({ branches })
    validation.remap('branches', order)
    validation.touch(exact('branches'))
    setSelected(at)
  }

  // Selected branch lives in the URL (?branch=n) so it survives saves and reloads.
  const [searchParams, setSearchParams] = useSearchParams()
  const selected = Number(searchParams.get('branch') ?? 0) || 0
  const setSelected = (index: number) =>
    setSearchParams((params) => {
      params.set('branch', String(index))
      return params
    }, { replace: true })
  const selectedIndex = Math.min(selected, Math.max(0, draft.branches.length - 1))
  const selectedBranch = draft.branches[selectedIndex]
  const rendered = useMemo(() => renderedStepKeys(draft, processorTypes.data ?? []), [draft, processorTypes.data])
  const shown = visibleErrors(errors, touched, showAll, rendered)
  const otherFlowErrors = unclaimedFlowErrors(shown)
  const branchesWithErrors = new Set(
    Object.keys(shown)
      .map((key) => /^branches\[(\d+)\]/.exec(key)?.[1])
      .filter((i): i is string => i !== undefined)
      .map(Number),
  )

  /** Shows every problem after a save attempt and opens the first branch and step that has one. */
  const showProblems = (found: Errors, message: string | null) => {
    setErrors(found)
    setShowAll(true)
    const count = countErrors(found)
    setSaveError(message?.trim()
      || (count === 0 ? 'We need a few changes before we can save this flow.'
        : count === 1 ? '1 field needs fixing.' : `${count} fields need fixing.`))
    // Only one branch and one step show at a time, so jump to the first one with a problem.
    const first = firstError(found)
    if (first) {
      setSelected(first.branch)
      setJump((j) => ({ ...first, seq: (j?.seq ?? 0) + 1 }))
    }
  }

  const save = useMutation({
    mutationFn: (input: FlowInput) => (flow ? api.updateFlow(flow.id, input) : api.createFlow(input)),
    onSuccess: async (saved) => {
      setErrors({})
      setSaveError(null)
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      if (!flow) navigate(`/flows/${saved.id}`)
    },
    onError: (error) => {
      // The check before saving should catch these; this is the fallback when it couldn't run or missed something.
      if (error instanceof ApiError && Object.keys(error.errors).length > 0) {
        showProblems(error.errors, null)
      } else {
        setSaveError(error.message)
      }
    },
  })

  /** Save checks the draft first and only sends it when the server finds nothing to fix. */
  const trySave = async () => {
    const input = outgoing
    setShowAll(true)
    setSaveError(null)
    setCheckingSave(true)
    let result: FlowValidation | 'stale' | 'same' | null
    savingCheck.current = true
    try {
      result = await validate(input, true)
    } catch {
      // We couldn't check (e.g. an older server without the check): save anyway and let the server decide.
      result = null
    } finally {
      savingCheck.current = false
      setCheckingSave(false)
    }
    if (result === 'stale' || result === 'same') return
    if (result && (!result.valid || countErrors(result.errors) > 0)) {
      showProblems(result.errors ?? {}, result.errorMessage)
      return
    }
    save.mutate(input)
  }

  const discard = () => {
    stopChecking()
    setDraft(original)
    setErrors({})
    setTouched(new Set())
    setShowAll(false)
    setSaveError(null)
  }

  const duplicate = useMutation({
    mutationFn: () => api.duplicateFlow(flow!.id),
    onSuccess: async (copy) => {
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      navigate(`/flows/${copy.id}`)
    },
  })

  const remove = useMutation({
    mutationFn: () => api.deleteFlow(flow!.id),
    onSuccess: async () => {
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      navigate('/flows')
    },
  })


  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows, enabled: !!flow })
  const callersById = useMemo(() => flowCallers(flows.data), [flows.data])
  const callers = (flow && callersById.get(flow.id)) ?? []

  const title = flow ? (flow.name || 'Unnamed flow') : (draft.name || 'New flow')
  const statusBadge = dirty
    ? <Badge color="amber" variant="soft" radius="full">Unsaved changes</Badge>
    : draft.enabled && flow?.group && flow.groupEnabled === false
      ? <Badge color="gray" variant="soft" radius="full">Group is off</Badge>
    : draft.enabled
      ? <Badge color="green" variant="soft" radius="full">Enabled</Badge>
      : <Badge color="gray" variant="soft" radius="full">Off</Badge>

  return (
    <PageBody>
      <PageHeader
        crumbs={[{ label: 'Flows', to: '/flows' }, { label: title }]}
        title={title}
        badge={statusBadge}
        actions={
          <>
            {flow && (
              <DropdownMenu.Root>
                <DropdownMenu.Trigger>
                  <IconButton variant="ghost" color="gray" size="3" aria-label="More actions">
                    <DotsHorizontalIcon />
                  </IconButton>
                </DropdownMenu.Trigger>
                <DropdownMenu.Content align="end">
                  <DropdownMenu.Item asChild>
                    <Link to={`/history?flowId=${flow.id}`}><CounterClockwiseClockIcon /> View history</Link>
                  </DropdownMenu.Item>
                  <DropdownMenu.Item onSelect={() => setShowVersions(true)}><LayersIcon /> Earlier versions</DropdownMenu.Item>
                  <DropdownMenu.Item onSelect={() => duplicate.mutate()}><CopyIcon /> Duplicate</DropdownMenu.Item>
                  <DropdownMenu.Item onSelect={() => { void navigator.clipboard.writeText(flow.id) }}><IdCardIcon /> Copy flow id</DropdownMenu.Item>
                  <DropdownMenu.Separator />
                  <DropdownMenu.Item color="red" onSelect={() => setConfirmDelete(true)}><TrashIcon /> Delete flow</DropdownMenu.Item>
                </DropdownMenu.Content>
              </DropdownMenu.Root>
            )}
            {dirty && (
              <Button variant="outline" color="gray" highContrast
                onClick={discard}>
                Discard
              </Button>
            )}
            <TestDialog flow={outgoing} flowId={flow?.id} onSaveExample={(exampleRequest) => update({ exampleRequest })} />
            <DebugDialog flow={outgoing} flowId={flow?.id} />
            <Button disabled={!dirty && !!flow} loading={checkingSave || save.isPending} onClick={trySave}>
              {flow ? 'Save flow' : 'Create flow'}
            </Button>
          </>
        }
      />

      {flow && <FlowVersionsDialog flow={flow} dirty={dirty} open={showVersions} onOpenChange={setShowVersions} />}

      {flow && (
        <Dialog.Root open={confirmDelete} onOpenChange={setConfirmDelete}>
          <Dialog.Content maxWidth="440px">
            <Dialog.Title>Delete “{flow.name}”?</Dialog.Title>
            <Dialog.Description size="2">
              {callers.length > 0
                ? `${nameList(callers)} ${callers.length === 1 ? 'calls' : 'call'} this flow. Take out the Call flow step there first.`
                : `Requests to ${flow.pathTemplate} will stop matching this flow. Its earlier versions go too. We keep its history until retention removes it.`}
            </Dialog.Description>
            <Flex gap="3" mt="5" justify="end">
              <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
              <Dialog.Close><Button color="red" disabled={callers.length > 0} onClick={() => remove.mutate()}>Delete flow</Button></Dialog.Close>
            </Flex>
          </Dialog.Content>
        </Dialog.Root>
      )}

      {saveError && <ErrorCallout mb="4">{saveError}</ErrorCallout>}
      {duplicate.isError && <ErrorCallout mb="4">{duplicate.error.message}</ErrorCallout>}
      {remove.isError && <ErrorCallout mb="4">{remove.error.message}</ErrorCallout>}

      {callers.length > 0 && (
        <Callout.Root size="1" color="gray" mb="4">
          <Callout.Icon><Link2Icon /></Callout.Icon>
          <Callout.Text>
            Called by {callers.slice(0, 5).map((f, i) => (
              <span key={f.id}>{i > 0 && ', '}<TextLink asChild><Link to={`/flows/${f.id}`}>{f.name}</Link></TextLink></span>
            ))}{callers.length > 5 && ` and ${callers.length - 5} more`}. Changes here change what {callers.length === 1 ? 'it answers' : 'they answer'},
            and the calls work even while this flow is off.
          </Callout.Text>
        </Callout.Root>
      )}

      <Flex direction="column" gap="5">
        <Card size={{ initial: '2', sm: '3' }}>
          <Flex direction="column" gap="4">
            <Flex gap="4" wrap="wrap" align="end">
              <Box flexGrow="1" minWidth="240px">
                <Text as="label" size="2" weight="medium" className="form-label">Name
                  <TextField.Root size="2" value={draft.name} placeholder="Name"
                    onChange={(e) => update({ name: e.target.value })} onBlur={() => validation.touch('name')} />
                </Text>
                <FieldError errors={errorsWithin(shown, 'name')} />
              </Box>
              <Box width="220px">
                <Text as="div" size="2" weight="medium" className="form-label">Group
                  <GroupField value={draft.group ?? null} onChange={(group) => { update({ group }); validation.check() }}
                    onBlur={() => validation.touch('group')} />
                </Text>
                <FieldError errors={errorsWithin(shown, 'group')} />
              </Box>
              <Text as="label" size="2" weight="medium" style={{ paddingBottom: 6 }}>
                <Flex gap="2" align="center">
                  <Switch checked={draft.enabled}
                    onCheckedChange={(enabled) => { update({ enabled }); validation.check() }} />
                  Enabled
                </Flex>
              </Text>
            </Flex>

            <Flex gap="4" wrap="wrap" align="start">
              <Box width="150px">
                <Text as="div" size="2" weight="medium" className="form-label">Method
                <Select.Root value={draft.method} onValueChange={(method) => { update({ method }); validation.touch('method') }}>
                  <Select.Trigger style={{ width: '100%' }} />
                  <Select.Content>
                    {HTTP_METHODS.map((m) => <Select.Item key={m} value={m}>{m}</Select.Item>)}
                  </Select.Content>
                </Select.Root>
                </Text>
                <FieldError errors={errorsWithin(shown, 'method')} />
              </Box>
              <Box flexGrow="1" minWidth="280px">
                <Text as="label" size="2" weight="medium" className="form-label">Path
                  <TextField.Root value={draft.pathTemplate} placeholder="/path/{id}"
                    style={{ fontFamily: 'var(--code-font-family)' }}
                    onChange={(e) => update({ pathTemplate: e.target.value })}
                    onBlur={() => validation.touch('pathTemplate')} />
                </Text>
                <Text as="p" size="1" color="gray" mt="2">
                  Use <Code size="1">{'{name}'}</Code> for route values and <Code size="1">{'{**rest}'}</Code> to match everything below.
                </Text>
                <FieldError errors={errorsWithin(shown, 'pathTemplate')} />
              </Box>
              <Box width="120px">
                <Text as="label" size="2" weight="medium" className="form-label">Priority
                  <TextField.Root type="number" value={String(draft.priority)}
                    onChange={(e) => update({ priority: Number.parseInt(e.target.value || '0', 10) || 0 })}
                    onBlur={() => validation.touch('priority')} />
                </Text>
                <Text as="p" size="1" color="gray" mt="2">Higher wins.</Text>
                <FieldError errors={errorsWithin(shown, 'priority')} />
              </Box>
            </Flex>

            <Text as="label" size="2" weight="medium" className="form-label">Description
              <TextArea rows={2} value={draft.description ?? ''} placeholder="Optional notes for your team"
                onChange={(e) => update({ description: e.target.value })}
                onBlur={() => validation.touch('description')} />
            </Text>
            <FieldError errors={errorsWithin(shown, 'description')} />
            <FieldError errors={otherFlowErrors.length ? otherFlowErrors : undefined} />
          </Flex>
        </Card>

        <ExampleRequestCard flow={draft} errors={errorsWithin(shown, 'exampleRequest')}
          onChange={(exampleRequest) => update({ exampleRequest })} />

        <Flex direction="column" gap="3">
          <Flex justify="between" align="end" gap="4" wrap="wrap">
            <Box>
              <Heading as="h2" size="4">Branches</Heading>
              <Text as="p" size="2" color="gray" mt="1" style={{ maxWidth: 620 }}>
                Checked top to bottom. The first branch whose conditions all pass builds the response,
                and the Catch-all answers everything else.
              </Text>
            </Box>
            <ScribanHelp />
          </Flex>
          <FieldError errors={shown.branches} />

          <BranchPicker
            branches={draft.branches}
            selected={selectedIndex}
            withErrors={branchesWithErrors}
            onSelect={(i) => { setJump(null); setSelected(i) }}
            onAdd={addBranch}
            onMove={(delta) => moveBranch(selectedIndex, delta)}
            onRemove={() => removeBranch(selectedIndex)}
          />

          {selectedBranch && (
            <FlowScope.Provider value={{ flow: draft, flowId: flow?.id }}>
              <ValidationScope.Provider value={validation}>
                <BranchCard
                  key={selectedIndex}
                  branch={selectedBranch}
                  index={selectedIndex}
                  processorTypes={processorTypes.data ?? []}
                  errors={shown}
                  jumpStep={jump && jump.branch === selectedIndex && jump.step !== null ? { step: jump.step, seq: jump.seq } : null}
                  onChange={(b) => updateBranch(selectedIndex, b)}
                />
              </ValidationScope.Provider>
            </FlowScope.Provider>
          )}
        </Flex>
      </Flex>
    </PageBody>
  )
}
