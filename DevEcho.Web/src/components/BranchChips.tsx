import { Badge, Button, Flex, Popover, Text } from '@radix-ui/themes'
import { LockClosedIcon } from '@radix-ui/react-icons'
import type { Branch } from '../api'
import { branchStatus, describeConditions } from '../branches'
import { statusColor } from '../format'

/**
 * Compact one-line view of a flow's branches: the first branch, "+N more" (opens the full list),
 * and the Catch-all. Keeps list rows the same height however many branches a flow has.
 */
export function BranchChips({ branches }: { branches: Branch[] }) {
  const regular = branches.filter((b) => !b.isCatchAll)
  const catchAll = branches.find((b) => b.isCatchAll)
  const [first, ...rest] = regular

  return (
    <Flex gap="1" align="center" wrap="nowrap" style={{ minWidth: 0 }}>
      {first && <Chip branch={first} number={branches.indexOf(first) + 1} />}
      {rest.length > 0 && (
        <Popover.Root>
          <Popover.Trigger>
            <Button size="1" variant="soft" onClick={(e) => e.stopPropagation()} style={{ flexShrink: 0 }}>
              +{rest.length} more
            </Button>
          </Popover.Trigger>
          <Popover.Content width="380px" onClick={(e) => e.stopPropagation()}>
            <Text as="div" size="1" color="gray" mb="3">{branches.length} branches, checked in order</Text>
            <Flex direction="column" gap="3" style={{ maxHeight: 360, overflowY: 'auto' }}>
              {branches.map((branch, index) => (
                <Flex key={index} gap="2" align="center">
                  {branch.isCatchAll
                    ? <Badge radius="full" color="gray" variant="solid" className="num-badge"><LockClosedIcon /></Badge>
                    : <Badge radius="full" variant="solid" className="num-badge">{index + 1}</Badge>}
                  <Flex direction="column" flexGrow="1" style={{ minWidth: 0 }}>
                    <Text size="2" weight="medium" truncate color={branch.isCatchAll ? 'gray' : undefined}>
                      {branch.name}{!branch.enabled && <Text color="gray" weight="regular"> (off)</Text>}
                    </Text>
                    <Text size="1" color="gray" truncate>{describeConditions(branch)}</Text>
                  </Flex>
                  <Status branch={branch} />
                </Flex>
              ))}
            </Flex>
          </Popover.Content>
        </Popover.Root>
      )}
      {catchAll && <Chip branch={catchAll} number={branches.length} />}
    </Flex>
  )
}

function Chip({ branch, number }: { branch: Branch; number: number }) {
  return (
    <Badge variant="soft" color="gray" highContrast={!branch.isCatchAll} size="1"
      style={{ maxWidth: 180, opacity: branch.enabled ? 1 : 0.5, fontWeight: 400 }}>
      {branch.isCatchAll ? <LockClosedIcon /> : <Text color="gray">{number}.</Text>}
      <Text truncate>{branch.name}</Text>
      <Status branch={branch} />
    </Badge>
  )
}

function Status({ branch }: { branch: Branch }) {
  const status = branchStatus(branch)
  const code = Number(status)
  return <Text size="1" color={Number.isNaN(code) ? 'violet' : statusColor(code)} weight="bold">{status}</Text>
}
