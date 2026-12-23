import { Box, Callout, Flex, RadioCards, ScrollArea, Text } from '@radix-ui/themes'
import { ExclamationTriangleIcon } from '@radix-ui/react-icons'
import type { FlowImportResult, ImportConflict } from '../api'

const CONFLICTS: { value: ImportConflict; title: string; text: string }[] = [
  { value: 'skip', title: 'Keep mine', text: 'Flows whose method and path already exist are left alone.' },
  { value: 'replace', title: 'Replace', text: 'The file’s version overwrites the existing flow.' },
  { value: 'keep', title: 'Add both', text: 'Adds a second flow; the higher priority answers first.' },
]

/** What to do about flows that already answer the same method and path. */
export function ConflictPicker({ value: conflict, onChange, title = 'When a flow with the same method and path exists' }: {
  value: ImportConflict
  onChange: (value: ImportConflict) => void
  title?: string
}) {
  return (
    <Box>
      <Text as="div" size="2" weight="medium" mb="2">{title}</Text>
      <RadioCards.Root value={conflict} onValueChange={(v) => onChange(v as ImportConflict)} columns={{ initial: '1', sm: '3' }} gap="2">
        {CONFLICTS.map((c) => (
          <RadioCards.Item key={c.value} value={c.value} style={{ alignItems: 'start', justifyContent: 'start' }}>
            <Flex direction="column" gap="1">
              <Text size="2" weight="medium">{c.title}</Text>
              <Text size="1" color="gray">{c.text}</Text>
            </Flex>
          </RadioCards.Item>
        ))}
      </RadioCards.Root>
    </Box>
  )
}

/** What an import did: added, replaced, left alone and refused. */
export function ImportSummary({ result }: { result: FlowImportResult }) {
  const lines: [string, string[]][] = [['Added', result.created], ['Replaced', result.replaced], ['Already there, left alone', result.skipped],
    ['Not used, a later one in the file has the same method and path', result.repeated ?? []]]
  return (
    <Box mt="4">
      <ScrollArea type="auto" scrollbars="vertical" style={{ maxHeight: 260 }}>
        <Flex direction="column" gap="3" pr="3">
          {lines.filter(([, names]) => names.length > 0).map(([label, names]) => (
            <Box key={label}>
              <Text as="div" size="2" weight="medium">{label} ({names.length})</Text>
              {names.map((n) => <Text key={n} as="div" size="1" color="gray">{n}</Text>)}
            </Box>
          ))}
          {result.problems.length > 0 && (
            <Callout.Root color="red" size="1">
              <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
              <Flex direction="column" gap="1" style={{ gridColumn: '2' }}>
                <Callout.Text weight="medium">Not imported ({result.problems.length})</Callout.Text>
                {result.problems.map((p) => (
                  <Callout.Text key={p.index} size="1">
                    {p.name || `Flow ${p.index + 1}`}: {Object.values(p.errors).flat().join(' ')}
                  </Callout.Text>
                ))}
              </Flex>
            </Callout.Root>
          )}
          {lines.every(([, n]) => n.length === 0) && result.problems.length === 0 && <Text size="2" color="gray">The file had nothing to import.</Text>}
        </Flex>
      </ScrollArea>
    </Box>
  )
}
