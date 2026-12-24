import { Box, Code, Table, Text } from '@radix-ui/themes'

/**
 * Header list with a capped height and its own scroll bar, so a request with many
 * headers never pushes the page out. The column titles stay visible while scrolling.
 */
export function HeaderTable({ headers, maxHeight = 240 }: { headers: Record<string, string> | null; maxHeight?: number | string }) {
  const entries = Object.entries(headers ?? {})
  if (entries.length === 0) return <Text as="p" size="2" color="gray">No headers.</Text>
  return (
    <Box style={{ maxHeight, overflow: 'auto', border: '1px solid var(--gray-a5)', borderRadius: 'var(--radius-3)' }}>
      <Table.Root size="1">
        <Table.Header style={{ position: 'sticky', top: 0, background: 'var(--color-panel-solid)', zIndex: 1 }}>
          <Table.Row>
            <Table.ColumnHeaderCell width="38%">Name</Table.ColumnHeaderCell>
            <Table.ColumnHeaderCell>Value</Table.ColumnHeaderCell>
          </Table.Row>
        </Table.Header>
        <Table.Body>
          {entries.map(([name, value]) => (
            <Table.Row key={name}>
              <Table.Cell><Text size="1" color="gray">{name}</Text></Table.Cell>
              <Table.Cell><Code variant="ghost" size="1" style={{ wordBreak: 'break-all' }}>{value}</Code></Table.Cell>
            </Table.Row>
          ))}
        </Table.Body>
      </Table.Root>
    </Box>
  )
}
