import { CALL_FLOW, type Flow } from './api'

/** For each called flow's id, the other flows whose steps call it. */
export function flowCallers(flows: Flow[] | undefined): Map<string, Flow[]> {
  const callers = new Map<string, Flow[]>()
  for (const flow of flows ?? []) {
    const called = new Set(flow.branches.flatMap((b) => b.processors)
      .filter((p) => p.type === CALL_FLOW).map((p) => String(p.settings?.flowId ?? '').toLowerCase()))
    for (const id of called) {
      if (id !== flow.id) callers.set(id, [...(callers.get(id) ?? []), flow])
    }
  }
  return callers
}

/** "Orders, Refunds and 2 more". */
export function nameList(flows: Flow[], most = 3): string {
  const names = flows.slice(0, most).map((f) => `“${f.name}”`)
  const more = flows.length - names.length
  if (more > 0) return `${names.join(', ')} and ${more} more`
  return names.length > 1 ? `${names.slice(0, -1).join(', ')} and ${names[names.length - 1]}` : names.join('')
}

/** Numbers steps the way people read them: 1, 2, then 2.1 and 2.2 for the steps of the flow step 2 called, then 3. */
export function stepNumbers(steps: { depth?: number }[]): string[] {
  const counts: number[] = []
  return steps.map((step) => {
    const depth = step.depth ?? 0
    counts.length = Math.min(counts.length, depth + 1)
    while (counts.length <= depth) counts.push(0)
    counts[depth]++
    return counts.join('.')
  })
}
