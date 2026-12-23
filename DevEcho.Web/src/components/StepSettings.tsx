import type { ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Badge, Box, Code, Flex, Table, Text } from '@radix-ui/themes'
import { LockClosedIcon } from '@radix-ui/react-icons'
import { api, type DebugProcessor, type JsonObject, type ProcessorField } from '../api'
import { CodeEditor, guessLanguage } from './code/CodeEditor'
import { templateLanguage } from './code/languages'
import { FlowName } from './FlowSelect'
import { isFieldVisible } from './ProcessorFieldEditor'

/** How a step is configured, laid out like its form in the flow editor but read-only. */
export function StepSettings({ step }: { step: DebugProcessor }) {
  const processors = useQuery({ queryKey: ['processors'], queryFn: api.processors, staleTime: Infinity })
  const type = processors.data?.find((p) => p.type === step.type)
  const settings = step.settings ?? {}
  const fields = type?.fields.filter((field) => isFieldVisible(field, settings)) ?? []
  return (
    <Flex direction="column" gap="4">
      {type && <Text as="p" size="1" color="gray">{type.description}</Text>}
      {type && fields.length === 0 && <Text size="2" color="gray">This step has no settings.</Text>}
      {fields.map((field) => (
        <Box key={field.key} minWidth="0">
          <Text as="div" size="1" color="gray" mb="1">{field.label}</Text>
          <Value field={field} value={settings[field.key]} settings={settings} />
        </Box>
      ))}
    </Flex>
  )
}

function Value({ field, value, settings }: { field: ProcessorField; value: unknown; settings: JsonObject }): ReactNode {
  if (field.kind === 'switch') return <Badge color={value === true ? 'green' : 'gray'} variant="soft">{value === true ? 'On' : 'Off'}</Badge>
  if (value === undefined) return <Text size="2" color="gray">Default</Text>
  if (value === null || value === '' || (Array.isArray(value) && value.length === 0)) {
    return <Text size="2" color="gray">Not set</Text>
  }
  switch (field.kind) {
    case 'password':
      return <Badge color="gray" variant="soft"><LockClosedIcon /> Hidden</Badge>
    case 'template':
    case 'code': {
      const text = String(value)
      const contentType = typeof settings.contentType === 'string' ? settings.contentType : undefined
      const language = field.kind === 'template' ? templateLanguage(contentType, text) : field.key === 'xmlSchema' ? 'xml' : guessLanguage(text)
      return <CodeEditor value={text} language={language} readOnly minHeight={40} maxHeight={260} label={field.label} />
    }
    case 'select': {
      const index = field.options?.indexOf(String(value)) ?? -1
      return <Text size="2">{field.optionLabels?.[index] ?? String(value)}</Text>
    }
    case 'file':
      return <FileName id={String(value)} />
    case 'flow':
      return <FlowName id={String(value)} />
    case 'headers':
      return <Rows columns={HEADER_COLUMNS} rows={value as JsonObject[]} hidden={(row) => row.secret === true ? 'value' : null} />
    case 'rows':
      return <Rows columns={field.columns ?? []} rows={value as JsonObject[]} />
    default:
      return field.scriban || field.kind === 'expression'
        ? <Code size="2" variant="soft" style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{String(value)}</Code>
        : <Text as="div" size="2" style={{ whiteSpace: 'pre-wrap', overflowWrap: 'anywhere' }}>{String(value)}</Text>
  }
}

const HEADER_COLUMNS = [
  { key: 'name', label: 'Name', kind: 'text' },
  { key: 'value', label: 'Value', kind: 'text', scriban: 'line' },
] as ProcessorField[]

function Rows({ columns, rows, hidden }: {
  columns: ProcessorField[]
  rows: JsonObject[]
  /** The column of a row that holds a secret. */
  hidden?: (row: JsonObject) => string | null
}) {
  return (
    <Table.Root size="1" variant="surface">
      <Table.Header>
        <Table.Row>{columns.map((c) => <Table.ColumnHeaderCell key={c.key}>{c.label}</Table.ColumnHeaderCell>)}</Table.Row>
      </Table.Header>
      <Table.Body>
        {rows.map((row, i) => (
          <Table.Row key={i}>
            {columns.map((c) => (
              <Table.Cell key={c.key}>
                {isFieldVisible(c, row) ? <Value field={hidden?.(row) === c.key ? { ...c, kind: 'password' } : c} value={row[c.key]} settings={row} /> : <Text size="2" color="gray">n/a</Text>}
              </Table.Cell>
            ))}
          </Table.Row>
        ))}
      </Table.Body>
    </Table.Root>
  )
}

function FileName({ id }: { id: string }) {
  const file = useQuery({ queryKey: ['file', id], queryFn: () => api.file(id), retry: false })
  return <Text size="2">{file.data?.fileName ?? (file.isError ? 'This file is no longer stored.' : 'Loading…')}</Text>
}
