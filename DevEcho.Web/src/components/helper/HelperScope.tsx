import { createContext, useContext } from 'react'
import type { Branch, FlowInput } from '../../api'

/** The flow being edited, so a template helper deep in a processor form can run the steps before it. */
export const FlowScope = createContext<{ flow: FlowInput; flowId?: string } | null>(null)

/** The branch and the step whose settings are showing. */
export const StepScope = createContext<{ branch: Branch; index: number } | null>(null)

/** Everything the helper needs, or null outside a flow editor (then no helper is offered). */
export function useHelperScope() {
  const flow = useContext(FlowScope)
  const step = useContext(StepScope)
  return flow && step ? { ...flow, ...step } : null
}
