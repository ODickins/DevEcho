import { Box, Callout, Text } from '@radix-ui/themes'
import { CheckCircledIcon, CrossCircledIcon, ExclamationTriangleIcon, MinusCircledIcon } from '@radix-ui/react-icons'
import type { StepLog } from '../api'

/** How a step went: fine, failed, skipped, or fine but with something to look at. */
export function StepIcon({ step }: { step: StepLog }) {
  const style = { flexShrink: 0 }
  if (!step.success) return <CrossCircledIcon color="var(--red-9)" style={style} aria-label="Failed" />
  if (step.skipped) return <MinusCircledIcon color="var(--gray-9)" style={style} aria-label="Skipped" />
  if (step.problems?.length) return <ExclamationTriangleIcon color="var(--amber-11)" style={style} aria-label="Doesn't match the spec" />
  return <CheckCircledIcon color="var(--green-9)" style={style} aria-label="Done" />
}

/** Says that the answer went out but isn't what the spec promises, and why. A step that failed shows its own error instead. */
export function SpecMismatch({ steps, size = '2' }: { steps: StepLog[]; size?: '1' | '2' }) {
  const problems = steps.flatMap((s) => (s.success ? s.problems ?? [] : []))
  if (problems.length === 0) return null
  return (
    <Callout.Root color="amber" size={size}>
      <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
      <Box minWidth="0">
        <Text as="p" size={size} weight="medium">This answer doesn't match the OpenAPI spec</Text>
        <ul className="spec-problems">
          {problems.map((problem) => <li key={problem}><Text size={size}>{problem}</Text></li>)}
        </ul>
      </Box>
    </Callout.Root>
  )
}
