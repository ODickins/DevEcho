import { CALL_FLOW, type Flow } from './api'

/** The flows whose steps call this one. */
export function callersOf(flowId: string, flows: Flow[] | undefined): Flow[] {
  const id = flowId.toLowerCase()
  return (flows ?? []).filter((f) => f.id !== flowId && f.branches.some((b) => b.processors.some((p) =>
    p.type === CALL_FLOW && String(p.settings?.flowId ?? '').toLowerCase() === id)))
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
