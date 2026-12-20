import { CONDITION_OPERATORS, CONDITION_SOURCES, RESPONSE_SETUP, type Branch, type Condition } from './api'

/** The status code (or template) set by a branch's Response Setup. */
export function branchStatus(branch: Branch): string {
  const first = branch.processors[0]
  const status = first?.type === RESPONSE_SETUP ? first.settings?.statusCode : undefined
  // Saved flows hold a number; older flows (and new steps) may still hold a string.
  if (typeof status === 'number' && Number.isFinite(status)) return String(status)
  if (typeof status !== 'string' || status.trim() === '') return '200'
  return status.includes('{{') ? 'dynamic' : status.trim()
}

export function describeCondition(c: Condition): string {
  if (c.source === 'template') return `Scriban: ${c.value ?? ''}`
  const source = CONDITION_SOURCES.find((s) => s.value === c.source)?.label ?? c.source
  const operator = CONDITION_OPERATORS.find((o) => o.value === c.operator)
  const subject = c.key ? `${source} ${c.key}` : source
  return operator?.needsValue ? `${subject} ${operator.label} ${c.value ?? ''}` : `${subject} ${operator?.label ?? c.operator}`
}

/** One-line summary of a branch's conditions, e.g. "Header X-ApiKey equals 123 +1 more". */
export function describeConditions(branch: Branch): string {
  if (branch.isCatchAll) return 'Everything the branches above did not match'
  if (branch.conditions.length === 0) return 'No conditions (matches everything)'
  const first = describeCondition(branch.conditions[0])
  return branch.conditions.length > 1 ? `${first} +${branch.conditions.length - 1} more` : first
}
