import { useEffect, useMemo, useRef, useState, type CSSProperties } from 'react'
import {
  Badge, Box, Button, Callout, Dialog, Flex, Grid, IconButton, Kbd, ScrollArea, Switch, Tabs, Text,
  TextField, Tooltip,
} from '@radix-ui/themes'
import {
  ExclamationTriangleIcon, LockClosedIcon, MagicWandIcon, PaperPlaneIcon, Pencil1Icon, PlayIcon, ReloadIcon,
  ResumeIcon, TargetIcon, TrackNextIcon,
} from '@radix-ui/react-icons'
import { api, BREAKPOINT, type DebugSession, type FlowInput, type JsonObject } from '../api'
import { StepIcon } from './StepOutcome'
import { CodeEditor } from './code/CodeEditor'
import { StepSettings } from './StepSettings'
import { DebugExchangePanes } from './DebugExchangePanes'
import { statusColor } from '../format'
import { stepNumbers } from '../flowCalls'
import { blankDraft, RequestEditor, toRequest, useExample, HistoryLink, RoutingNote, useSwitchedOff, type Draft } from './TestDialog'

type StateTab = 'vars' | 'response' | 'request' | 'steps' | 'store'
const TABS: StateTab[] = ['vars', 'response', 'request', 'steps', 'store']

/**
 * Steps through a flow one processor at a time, showing the state each processor hands to the next.
 * Runs the flow as it is in the editor, otherwise like a real request: recorded in History once the last step is done.
 */
export function DebugDialog({ flow, flowId }: { flow: FlowInput; flowId?: string }) {
  const [open, setOpen] = useState(false)
  const [draft, setDraft] = useState<Draft>(() => blankDraft(flow))
  const pathRef = useRef<HTMLInputElement>(null)
  const [session, setSession] = useState<DebugSession | null>(null)
  /** snapshots[i] is the state before processor i ran (so the last one is the live state). */
  const [snapshots, setSnapshots] = useState<JsonObject[]>([])
  const [viewing, setViewing] = useState<number | null>(null)
  const [breakpoints, setBreakpoints] = useState<Set<string>>(new Set())
  const [fake, setFake] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const [tab, setTab] = useState<StateTab>('vars')
  const [editing, setEditing] = useState<string | null>(null)
  const sessionId = useRef<string | null>(null)
  const example = useExample(flow, setDraft)
  const off = useSwitchedOff(flow, flowId)

  const end = () => {
    if (sessionId.current) api.debugEnd(sessionId.current).catch(() => {})
    sessionId.current = null
  }

  // Leaving the page with a session still open (navigating away, not closing the dialog) ends it too, so it
  // doesn't hold a store transaction until the server prunes it.
  useEffect(() => () => {
    if (sessionId.current) api.debugEnd(sessionId.current).catch(() => {})
  }, [])

  const onOpenChange = (next: boolean) => {
    if (next) {
      setDraft(blankDraft(flow))
      example.load()
      setSession(null)
      setSnapshots([])
      setError(null)
      setEditing(null)
    } else {
      end()
    }
    setOpen(next)
  }

  const run = async (work: () => Promise<void>) => {
    setBusy(true)
    setError(null)
    try {
      await work()
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setBusy(false)
    }
  }

  const start = () => run(async () => {
    end()
    const started = await api.debugStart(flow, toRequest(draft), flowId, fake)
    sessionId.current = started.sessionId
    setSession(started)
    setSnapshots([started.state])
    setViewing(null)
    setEditing(null)
  })

  const advance = (untilPause: boolean) => run(async () => {
    if (!session?.sessionId) return
    let current = session
    const added: JsonObject[] = []
    do {
      current = await api.debugStep(current.sessionId!)
      added.push(current.state)
      // A red dot pauses before its step; a Breakpoint step that asked to pause stops straight after it.
    } while (untilPause && !current.finished && !current.paused && !breakpoints.has(current.processors[current.position]?.key))
    setSession(current)
    setSnapshots((s) => [...s, ...added])
    setViewing(null)
    setEditing(null)
  })

  const saveState = () => run(async () => {
    if (!session?.sessionId || editing === null) return
    let parsed: { vars?: JsonObject; response?: JsonObject }
    try {
      parsed = JSON.parse(editing)
    } catch (e) {
      throw new Error(`That isn't valid JSON: ${e instanceof Error ? e.message : e}`)
    }
    const r = parsed.response as Record<string, unknown> | undefined
    const updated = await api.debugSetState(session.sessionId, {
      vars: parsed.vars,
      response: r && {
        statusCode: typeof r.status_code === 'number' ? r.status_code : undefined,
        headers: (r.headers as Record<string, string> | undefined) ?? undefined,
        contentType: typeof r.content_type === 'string' ? r.content_type : r.content_type === null ? '' : undefined,
        body: typeof r.body === 'string' ? r.body : undefined,
      },
    })
    setSession(updated)
    setSnapshots((s) => [...s.slice(0, -1), updated.state])
    setEditing(null)
  })

  const toggleFake = (value: boolean) => {
    setFake(value)
    if (session?.sessionId && !session.finished) {
      run(async () => setSession(await api.debugFake(session.sessionId!, value)))
    }
  }

  const toggleBreakpoint = (key: string) => setBreakpoints((b) => {
    const next = new Set(b)
    if (next.has(key)) next.delete(key)
    else next.add(key)
    return next
  })

  // Visual Studio keys: F5 starts or continues, F10 steps over, Shift+F5 stops, Ctrl+Shift+F5 restarts.
  // A ref keeps the listener on the latest state without re-binding it on every render.
  const keys = useRef<(e: KeyboardEvent) => void>(() => {})
  keys.current = (e) => {
    if (!['F5', 'F10'].includes(e.key) || e.altKey || e.metaKey) return
    // Always swallow these while the dialog is open, so F5 never reloads the page and loses the session.
    e.preventDefault()
    e.stopPropagation()
    if (busy || editing !== null || e.repeat) return
    const canStep = !!session?.sessionId && !session.finished
    if (e.key === 'F10') {
      if (!e.shiftKey && !e.ctrlKey && canStep) advance(false)
      return
    }
    if (e.ctrlKey && e.shiftKey) {
      start()
    } else if (e.shiftKey) {
      if (session) { end(); setSession(null); setSnapshots([]) }
    } else if (!e.ctrlKey) {
      if (!session) start()
      else if (canStep) advance(true)
    }
  }
  useEffect(() => {
    if (!open) return
    const onKey = (e: KeyboardEvent) => keys.current(e)
    window.addEventListener('keydown', onKey, true)
    return () => window.removeEventListener('keydown', onKey, true)
  }, [open])

  const live = snapshots.length - 1
  const shown = viewing ?? live
  const state = snapshots[shown]
  const previous = shown > 0 ? snapshots[shown - 1] : undefined
  const nextProcessor = session && !session.finished ? session.processors[session.position] : undefined
  // The step whose settings we show: the one picked from the list, else the one about to run, else the last that ran.
  const settingsIndex = !session ? -1 : viewing !== null ? viewing - 1 : session.finished ? session.steps.length - 1 : session.position
  const settingsStep = session?.processors[settingsIndex]
  const numbers = stepNumbers(session?.processors ?? [])
  // Once finished we show the whole request and response, until a step is picked from the list.
  const exchange = session?.finished ? session.exchange : null
  const showExchange = !!exchange && viewing === null

  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Trigger>
        <Button variant="outline" color="gray" highContrast><TargetIcon /> Debug</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="1400px" size={{ initial: '2', sm: '4' }}
        // Start in the path box: focusing the switch first would pop its tooltip open.
        onOpenAutoFocus={(e) => { e.preventDefault(); pathRef.current?.focus() }}
        style={{ height: '90vh', display: 'flex', flexDirection: 'column' }}>
        <Flex justify="between" align="start" mb="4" gap="4" wrap="wrap">
          <Box style={{ flex: '1 1 320px' }}>
            <Dialog.Title mb="1">Debug “{flow.name || 'New flow'}”</Dialog.Title>
            <Dialog.Description size="2" color="gray">
              Runs one processor at a time so you can see, and change, the state each one passes on. Otherwise it’s a real request: it shows up in History once it finishes.
            </Dialog.Description>
          </Box>
          <Tooltip content="Off, webhooks, emails, proxies and callbacks really go out. On, each returns a stand-in reply instead.">
            <Text as="label" size="2">
              <Flex gap="2" align="center">
                <Switch checked={fake} onCheckedChange={toggleFake} /> Fake outside calls
              </Flex>
            </Text>
          </Tooltip>
        </Flex>

        <Flex gap="3" mb="4" align="center" wrap="wrap">
          <Badge size="3" color="gray" variant="soft" style={{ height: 40, padding: '0 16px', fontFamily: 'var(--code-font-family)' }}>
            {flow.method !== 'ANY' && <LockClosedIcon />} {draft.method}
          </Badge>
          <Box style={{ flex: '1 1 220px' }}>
            <TextField.Root ref={pathRef} size="3" value={draft.path} disabled={!!session}
              style={{ fontFamily: 'var(--code-font-family)' }}
              onChange={(e) => setDraft((d) => ({ ...d, path: e.target.value }))} />
          </Box>
          {!session && example.has && (
            <Tooltip content="Fill the request from the flow's example, with new fake data">
              <Button size="3" variant="soft" color="gray" loading={example.loading} onClick={example.load}><MagicWandIcon /> Example</Button>
            </Tooltip>
          )}
          {session ? (
            <>
              <Tooltip content={<>Stop and edit the request <Kbd>Shift+F5</Kbd></>}>
                <Button size="3" variant="soft" color="gray" disabled={busy} onClick={() => { end(); setSession(null); setSnapshots([]) }}>
                  <Pencil1Icon /> Edit request
                </Button>
              </Tooltip>
              <Tooltip content={<>Restart from the first step <Kbd>Ctrl+Shift+F5</Kbd></>}>
                <Button size="3" variant="soft" disabled={busy} onClick={start}><ReloadIcon /> Restart</Button>
              </Tooltip>
            </>
          ) : (
            <Button size="3" loading={busy} onClick={start}><PlayIcon /> Start debugging <ShortcutKey>F5</ShortcutKey></Button>
          )}
        </Flex>

        {(error ?? example.error) && (
          <Callout.Root color="red" mb="3" size="1">
            <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
            <Callout.Text>{error ?? example.error}</Callout.Text>
          </Callout.Root>
        )}

        {!session ? (
          <Flex direction="column" style={{ flexGrow: 1, minHeight: 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
            <RequestEditor draft={draft} onChange={(patch) => setDraft((d) => ({ ...d, ...patch }))} flowId={flowId} />
          </Flex>
        ) : (
          <Grid gap="4" className="debug-grid">
            <Flex direction="column" gap="3" className="debug-steps" style={{ minHeight: 0 }}>
              <Flex gap="2" wrap="wrap">
                <Button style={{ flexGrow: 1 }} disabled={busy || session.finished || editing !== null} onClick={() => advance(false)}>
                  <TrackNextIcon /> Step <ShortcutKey>F10</ShortcutKey>
                </Button>
                <Button style={{ flexGrow: 1 }} variant="soft" disabled={busy || session.finished || editing !== null} onClick={() => advance(true)}>
                  <ResumeIcon /> Run to next pause <ShortcutKey>F5</ShortcutKey>
                </Button>
              </Flex>
              <Box style={{ flexGrow: 1, minHeight: 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
                <ScrollArea type="auto" scrollbars="vertical" style={{ height: '100%' }}>
                  {/* Fixed width so long notes truncate instead of widening the list and scrolling it sideways. */}
                  <Flex direction="column" gap="1" p="2" className="debug-step-list">
                    {!session.methodMatched || !session.pathMatched || session.branchIndex === null ? (
                      <Text size="2" color="gray" m="2">{session.error}</Text>
                    ) : (
                      <Text size="1" color="gray" mx="2" mb="1">
                        Branch {session.branchIndex + 1}: {session.branchName}
                      </Text>
                    )}
                    {session.processors.map((p, i) => (
                      <StepRow key={p.key} index={i} number={numbers[i]} depth={p.depth} name={p.name} isBreakpointStep={p.type === BREAKPOINT} session={session}
                        breakpoint={breakpoints.has(p.key)} selected={viewing !== null && shown === i + 1}
                        onToggleBreakpoint={() => toggleBreakpoint(p.key)}
                        onView={() => setViewing(Math.min(i + 1, snapshots.length - 1))} />
                    ))}
                    {exchange && (
                      <Button variant="ghost" color="gray" highContrast aria-pressed={showExchange} onClick={() => setViewing(null)}
                        // Lines the icon up with the steps' icons above it.
                        style={{
                          justifyContent: 'flex-start', height: 'auto', gap: 8, padding: '8px 8px 8px 42px', borderRadius: 'var(--radius-2)',
                          background: showExchange ? 'var(--gray-a3)' : undefined,
                        }}>
                        <PaperPlaneIcon /> Request and response
                      </Button>
                    )}
                  </Flex>
                </ScrollArea>
              </Box>
              {session.sessionId && (session.usualFlowName || off) && (
                <RoutingNote usualFlow={session.usualFlowName} off={off} />
              )}
              <Summary session={session} />
            </Flex>

            {showExchange ? <DebugExchangePanes exchange={exchange} elapsedMs={session.elapsedMs} /> : (<>
            <Flex direction="column" className="debug-settings" style={{ minHeight: 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
              <Flex align="center" gap="2" px="4" py="3" style={{ borderBottom: '1px solid var(--gray-a4)' }}>
                <Text size="2" weight="medium" truncate>
                  {settingsStep ? `Step ${numbers[settingsIndex]}: ${settingsStep.name}` : 'Step settings'}
                </Text>
                {settingsStep && settingsStep.depth > 0 && <Text size="1" color="gray" truncate>in {settingsStep.flowName}</Text>}
                {settingsStep && (
                  <Badge size="1" color={viewing === null && !session.finished ? undefined : 'gray'} variant="soft" style={{ flexShrink: 0 }}>
                    {viewing === null && !session.finished ? 'Runs next' : 'Ran'}
                  </Badge>
                )}
              </Flex>
              <ScrollArea type="auto" scrollbars="vertical" className="fit-width" style={{ flexGrow: 1 }}>
                <Box p="4">
                  {settingsStep ? <StepSettings key={settingsIndex} step={settingsStep} /> : <Text size="2" color="gray">No step to show.</Text>}
                </Box>
              </ScrollArea>
            </Flex>

            <Flex direction="column" className="debug-state" style={{ minHeight: 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
              <Flex justify="between" align="center" px="4" pt="3" gap="3">
                <Text size="2" weight="medium">
                  {viewing !== null
                    ? `State after step ${numbers[shown - 1]}: ${session.processors[shown - 1]?.name}`
                    : session.finished
                      ? 'Final state'
                      : `State before step ${numbers[session.position]}: ${nextProcessor?.name}`}
                </Text>
                <Flex gap="2" align="center">
                  {viewing !== null && (
                    <Button size="1" variant="soft" color="gray" onClick={() => setViewing(null)}>{exchange ? 'Request and response' : 'Back to current'}</Button>
                  )}
                  {viewing === null && !session.finished && editing === null && (
                    <Button size="1" variant="soft" onClick={() => setEditing(JSON.stringify(
                      { vars: state?.vars ?? {}, response: editableResponse(state) }, null, 2))}>
                      <Pencil1Icon /> Edit state
                    </Button>
                  )}
                </Flex>
              </Flex>
              {editing !== null ? (
                <Flex direction="column" gap="3" p="4" style={{ flexGrow: 1, minHeight: 0 }}>
                  <Text size="1" color="gray">
                    Change vars or the response, then press Apply. The next step sees your changes.
                  </Text>
                  <Box style={{ flexGrow: 1, minHeight: 0 }}>
                    <CodeEditor value={editing} language="json" fill label="State" onChange={setEditing} />
                  </Box>
                  <Flex gap="2" justify="end">
                    <Button variant="soft" color="gray" onClick={() => setEditing(null)}>Cancel</Button>
                    <Button loading={busy} onClick={saveState}>Apply</Button>
                  </Flex>
                </Flex>
              ) : (
                <Tabs.Root value={tab} onValueChange={(v) => setTab(v as StateTab)}
                  style={{ display: 'flex', flexDirection: 'column', minHeight: 0, flexGrow: 1 }}>
                  <Tabs.List size="2" mt="2">
                    {TABS.map((t) => (
                      <Tabs.Trigger key={t} value={t}>
                        {t}{previous && changed(state?.[t], previous?.[t]) && <span className="changed-dot" role="img" aria-label="changed" title="Changed in the last step" />}
                      </Tabs.Trigger>
                    ))}
                  </Tabs.List>
                  <ScrollArea type="auto" scrollbars="both" style={{ flexGrow: 1 }}>
                    <Box p="3">
                      <JsonDiff value={state?.[tab]} previous={previous?.[tab]} />
                    </Box>
                  </ScrollArea>
                </Tabs.Root>
              )}
            </Flex>
            </>)}
          </Grid>
        )}

        <Flex justify="end" mt="4">
          <Dialog.Close><Button size="2" variant="soft" color="gray">Close</Button></Dialog.Close>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

/** Small key cap inside a button, so people can see the keyboard shortcut. */
function ShortcutKey({ children }: { children: string }) {
  return <Kbd size="1" aria-hidden style={{ marginLeft: 2 }}>{children}</Kbd>
}

function editableResponse(state: JsonObject | undefined) {
  const r = (state?.response ?? {}) as Record<string, unknown>
  return { status_code: r.status_code, headers: r.headers, content_type: r.content_type, body: r.body }
}

function StepRow({ index, number, depth, name, isBreakpointStep, session, breakpoint, selected, onToggleBreakpoint, onView }: {
  index: number
  number: string
  /** 1 and up for the steps of a called flow. */
  depth: number
  name: string
  /** A Breakpoint step: Run to next pause stops after it. */
  isBreakpointStep: boolean
  session: DebugSession
  breakpoint: boolean
  selected: boolean
  onToggleBreakpoint: () => void
  onView: () => void
}) {
  const log = session.steps[index]
  const done = index < session.position || (session.finished && !!log)
  const isNext = !session.finished && index === session.position
  const skipped = log ? !!log.skipped : session.finished
  return (
    <Flex align="center" gap="2" px="2" py="1" className="nested-step"
      style={{
        '--depth': depth,
        borderRadius: 'var(--radius-2)',
        background: isNext ? 'var(--accent-a3)' : selected ? 'var(--gray-a3)' : undefined,
        opacity: skipped ? 0.5 : 1,
      } as CSSProperties}>
      <Tooltip content={breakpoint ? 'Remove pause' : 'Pause before this step'}>
        <IconButton size="1" variant="ghost" color={breakpoint ? 'red' : 'gray'} aria-label="Toggle breakpoint"
          onClick={onToggleBreakpoint}>
          <span style={{
            width: 10, height: 10, borderRadius: '50%',
            background: breakpoint ? 'var(--red-9)' : 'transparent',
            border: `1.5px solid ${breakpoint ? 'var(--red-9)' : 'var(--gray-8)'}`,
          }} />
        </IconButton>
      </Tooltip>
      <Button variant="ghost" color="gray" highContrast disabled={!done} onClick={onView}
        style={{ flex: '1 1 0', minWidth: 0, overflow: 'hidden', justifyContent: 'flex-start', margin: 0, height: 'auto', padding: '4px 6px' }}>
        <Flex gap="2" align="center" width="100%">
          {done && log ? (
            <StepIcon step={log} />
          ) : isNext ? <PlayIcon color="var(--accent-9)" /> : <span style={{ width: 15 }} />}
          <Box flexGrow="1" style={{ textAlign: 'left', minWidth: 0 }}>
            <Flex gap="2" align="center" style={{ minWidth: 0 }}>
              <Text as="div" size="2" truncate>{number}. {name}</Text>
              {isBreakpointStep && <Badge size="1" color="red" variant="soft" style={{ flexShrink: 0 }}>Pauses</Badge>}
            </Flex>
            {log?.note && !skipped && <Text as="div" size="1" color="gray" truncate>{log.note}</Text>}
            {log?.error && <Text as="div" size="1" color="red" truncate>{log.error}</Text>}
            {skipped && <Text as="div" size="1" color="gray">Skipped</Text>}
          </Box>
          {log && <Text size="1" color="gray" style={{ flexShrink: 0, whiteSpace: 'nowrap' }}>{log.durationMs.toFixed(0)} ms</Text>}
        </Flex>
      </Button>
    </Flex>
  )
}

function Summary({ session }: { session: DebugSession }) {
  if (!session.finished) {
    return <Text size="1" color="gray">Click a finished step to see the state it left. Red dots pause Run to next pause before their step; Breakpoint steps pause after themselves.</Text>
  }
  const response = session.state.response as Record<string, unknown> | undefined
  const status = typeof response?.status_code === 'number' ? response.status_code : null
  return (
    <Callout.Root size="1" color={session.error ? 'red' : 'green'}>
      <Callout.Text>
        <Flex direction="column" gap="1">
          <span>
            Finished{status !== null && <> with <Badge color={statusColor(status)}>{status}</Badge></>} in {session.elapsedMs.toFixed(0)} ms.
          </span>
          {session.stopReason && <span>{session.stopReason}</span>}
          {session.error && <span>{session.error}</span>}
          {session.storeOutcome && <span>Store transaction: {session.storeOutcome}</span>}
          <span><HistoryLink id={session.historyId} /></span>
        </Flex>
      </Callout.Text>
    </Callout.Root>
  )
}

function pretty(value: unknown): string {
  return value === undefined ? '' : JSON.stringify(value, null, 2)
}

function changed(a: unknown, b: unknown): boolean {
  return pretty(a) !== pretty(b)
}

/** Pretty JSON with the lines that differ from the previous state highlighted. */
function JsonDiff({ value, previous }: { value: unknown; previous: unknown }) {
  const lines = useMemo(() => {
    const current = pretty(value).split('\n')
    if (previous === undefined) return current.map((text) => ({ text, changed: false }))
    const before = new Map<string, number>()
    for (const line of pretty(previous).split('\n')) before.set(line, (before.get(line) ?? 0) + 1)
    return current.map((text) => {
      const left = before.get(text) ?? 0
      if (left > 0) {
        before.set(text, left - 1)
        return { text, changed: false }
      }
      return { text, changed: true }
    })
  }, [value, previous])

  if (value === undefined || value === null) return <Text size="2" color="gray">Nothing here yet.</Text>
  return (
    <Box style={{ fontFamily: 'var(--code-font-family)', fontSize: 'var(--font-size-1)' }}>
      {lines.map((line, i) => (
        <div key={i} style={{
          whiteSpace: 'pre',
          padding: '0 6px',
          background: line.changed ? 'var(--amber-a4)' : undefined,
          borderLeft: `3px solid ${line.changed ? 'var(--amber-9)' : 'transparent'}`,
        }}>{line.text || ' '}</div>
      ))}
    </Box>
  )
}
