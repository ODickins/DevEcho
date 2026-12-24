import type { FlowInput, ProcessorField, ProcessorType } from './api'
import { effectiveSettings, isFieldVisible } from './components/ProcessorFieldEditor'

/**
 * Inline validation rules for the flow editor. The server decides what is wrong (POST /flows/validate);
 * this module only decides which of its errors to show, and keeps paths right when lists change.
 *
 * Paths look like the server's keys: `name`, `branches[0].name`, `branches[0].conditions[1]`,
 * `branches[0].processors[2].url`, `branches[0].processors[2].actions[1].field`.
 */

export type Errors = Record<string, string[]>

/**
 * True when `key` is `path` itself or something inside it (`path.x` or `path[n]...`).
 * A path ending in `#` (see `exact`) matches only itself.
 */
export function isWithin(key: string, path: string): boolean {
  if (path.endsWith(EXACT)) return key === path.slice(0, -1)
  return key === path || key.startsWith(path + '.') || key.startsWith(path + '[')
}

const EXACT = '#'

/** A touched path that covers only its own errors, not its items', e.g. a list's "add at least one" error. */
export function exact(path: string): string {
  return path + EXACT
}

const STEP_KEY = /^(branches\[\d+\]\.processors\[\d+\])\.([A-Za-z0-9_$-]+)/

/** For `branches[0].processors[2].actions[1].field`: the step `branches[0].processors[2]` and setting `actions`. */
export function stepSetting(key: string): { step: string; setting: string } | null {
  const match = STEP_KEY.exec(key)
  return match ? { step: match[1], setting: match[2] } : null
}

/** Setting keys the step forms show right now, as `branches[i].processors[j].<key>` (hidden fields left out). */
export function renderedStepKeys(flow: FlowInput, types: ProcessorType[]): Set<string> {
  const byName = new Map(types.map((t) => [t.type, t]))
  const keys = new Set<string>()
  flow.branches.forEach((branch, b) => branch.processors.forEach((step, s) => {
    const prefix = `branches[${b}].processors[${s}]`
    keys.add(`${prefix}.name`)
    const type = byName.get(step.type)
    const settings = effectiveSettings(type, step.settings)
    for (const field of type?.fields ?? []) {
      if (isFieldVisible(field, settings)) keys.add(`${prefix}.${field.key}`)
    }
  }))
  return keys
}

/**
 * The errors to show:
 * - everything once the user has tried to save (`showAll`),
 * - errors at or inside a path the user has touched (left the field, or picked a value),
 * - errors no field renders (e.g. `.type`, a hidden setting) for a step once any part of that step is touched,
 *   so they're never silently hidden.
 * Untouched fields of a freshly added step stay quiet until touched or saved.
 */
export function visibleErrors(errors: Errors, touched: ReadonlySet<string>, showAll: boolean, rendered: ReadonlySet<string>): Errors {
  if (showAll) return errors
  const shown: Errors = {}
  const paths = [...touched]
  for (const [key, messages] of Object.entries(errors)) {
    if (!messages?.length) continue
    let visible = paths.some((path) => isWithin(key, path))
    if (!visible) {
      const at = stepSetting(key)
      if (at && !rendered.has(`${at.step}.${at.setting}`)) visible = paths.some((path) => isWithin(path, at.step))
    }
    if (visible) shown[key] = messages
  }
  return shown
}

/** Messages at `path` and inside it, e.g. a condition's own errors plus `.value` ones. */
export function errorsWithin(errors: Errors, path: string): string[] | undefined {
  const all = Object.entries(errors).filter(([key]) => isWithin(key, path)).flatMap(([, messages]) => messages)
  return all.length ? all : undefined
}

/** Errors under a step that none of its visible fields shows (not `.name`, not a visible setting). `.type` included. */
export function unclaimedStepErrors(errors: Errors, stepPrefix: string, fieldKeys: string[]): string[] {
  const claimed = new Set(['name', ...fieldKeys])
  return Object.entries(errors).flatMap(([key, messages]) => {
    if (key === stepPrefix) return messages
    const at = stepSetting(key)
    return at && at.step === stepPrefix && !claimed.has(at.setting) ? messages : []
  })
}

const BRANCH_KNOWN = /^branches\[\d+\]\.(name|conditions|processors)(\[|\.|$)/
const FLOW_KNOWN = new Set(['name', 'method', 'pathTemplate', 'priority', 'description', 'branches', 'exampleRequest'])

/** Branch-level errors no field shows (anything but name, conditions and processors). */
export function unclaimedBranchErrors(errors: Errors, branch: number): string[] {
  const prefix = `branches[${branch}]`
  return Object.entries(errors).flatMap(([key, messages]) =>
    (key === prefix || key.startsWith(prefix + '.')) && !BRANCH_KNOWN.test(key) ? messages : [])
}

/** Flow-level errors no field shows. */
export function unclaimedFlowErrors(errors: Errors): string[] {
  return Object.entries(errors).flatMap(([key, messages]) => {
    const root = /^[A-Za-z0-9_$]+/.exec(key)?.[0] ?? key
    return FLOW_KNOWN.has(root) ? [] : messages
  })
}

/**
 * The old index at each new position after a list change, -1 for a new item. Apply the same edit to
 * `indexes(n)` as to the list itself, e.g. `const order = indexes(n); order.splice(i, 1)`.
 */
export function indexes(length: number): number[] {
  return Array.from({ length }, (_, i) => i)
}

/**
 * Moves a path to follow its item after `list` (e.g. `branches[0].processors`) was reordered.
 * Returns null when the item was removed. Paths outside the list come back unchanged.
 */
export function remapPath(path: string, list: string, order: number[]): string | null {
  if (!path.startsWith(list + '[')) return path
  const match = /^\[(\d+)\](.*)$/.exec(path.slice(list.length))
  if (!match) return path
  const to = order.indexOf(Number(match[1]))
  return to < 0 ? null : `${list}[${to}]${match[2]}`
}

export function remapErrors(errors: Errors, list: string, order: number[]): Errors {
  const next: Errors = {}
  for (const [key, messages] of Object.entries(errors)) {
    const moved = remapPath(key, list, order)
    if (moved !== null) next[moved] = messages
  }
  return next
}

export function remapTouched(touched: ReadonlySet<string>, list: string, order: number[]): Set<string> {
  const next = new Set<string>()
  for (const path of touched) {
    const moved = remapPath(path, list, order)
    if (moved !== null) next.add(moved)
  }
  return next
}

/** The first branch (and step in it, if the problem is in a step) with an error, in the order they're shown. */
export function firstError(errors: Errors): { branch: number; step: number | null } | null {
  let best: { branch: number; step: number | null } | null = null
  for (const [key, messages] of Object.entries(errors)) {
    if (!messages?.length) continue
    const match = /^branches\[(\d+)\](?:\.processors\[(\d+)\])?/.exec(key)
    if (!match) continue
    const branch = Number(match[1])
    const step = match[2] === undefined ? null : Number(match[2])
    // Branch-level problems (name, conditions) sit above the steps, so they come first within a branch.
    if (!best || branch < best.branch || (branch === best.branch && best.step !== null && (step === null || step < best.step))) {
      best = { branch, step }
    }
  }
  return best
}

export function countErrors(errors: Errors): number {
  return Object.values(errors).filter((messages) => messages?.length).length
}

/** Values the user picks in one go (choices, switches, uploads), so they're checked right away instead of on blur. */
const PICKED = new Set(['select', 'groupedSelect', 'switch', 'file', 'flow'])

/**
 * True when a settings change should be checked straight away: a picked value, a row added or removed,
 * or a picked value inside a row. Typing waits until focus leaves the field.
 */
export function checksNow(field: ProcessorField, before: unknown, after: unknown): boolean {
  if (PICKED.has(field.kind)) return true
  if (field.kind !== 'rows' && field.kind !== 'headers') return false
  const a = Array.isArray(before) ? before : []
  const b = Array.isArray(after) ? after : []
  if (a.length !== b.length) return true
  if (field.kind === 'headers') return b.some((row, i) => row?.secret !== a[i]?.secret)
  for (let i = 0; i < b.length; i++) {
    if (a[i] === b[i]) continue
    const oldRow = (a[i] ?? {}) as Record<string, unknown>
    const newRow = (b[i] ?? {}) as Record<string, unknown>
    for (const column of field.columns ?? []) {
      if (oldRow[column.key] !== newRow[column.key] && PICKED.has(column.kind)) return true
    }
  }
  return false
}
