import { createContext, useContext } from 'react'
import type { Branch, FlowInput } from '../../api'

/** The flow being edited, so a template helper deep in a processor form can run the steps before it. */
export const FlowScope = createContext<{ flow: FlowInput; flowId?: string } | null>(null)

/** The branch and the step whose settings are showing. A branch's own conditions use index 0: no step has run yet. */
export const StepScope = createContext<{ branch: Branch; index: number; condition?: boolean } | null>(null)

export interface HelperScope {
  flow: FlowInput
  flowId?: string
  branch: Branch
  index: number
  condition?: boolean
}

/** The steps a template can read from, or null when it stands alone (the example request), with only helpers and fake data. */
export function useHelperScope(): HelperScope | null {
  const flow = useContext(FlowScope)
  const step = useContext(StepScope)
  return flow && step ? { ...flow, ...step } : null
}
