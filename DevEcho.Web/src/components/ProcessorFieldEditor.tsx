import { useRef, useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import {
  Badge, Box, Button, Card, Flex, IconButton, Select, Spinner, Switch, Text, TextArea, TextField,
} from '@radix-ui/themes'
import { Cross2Icon, DownloadIcon, LockClosedIcon, PlusIcon, UploadIcon } from '@radix-ui/react-icons'
import { api, fileContentUrl, type JsonObject, type ProcessorField, type ProcessorType } from '../api'
import { FieldError } from './FieldError'
import { CodeEditor, guessLanguage } from './code/CodeEditor'
import { SchemaBuilder } from './SchemaBuilder'
import { GroupedPicker } from './GroupedPicker'
import { formatSize } from '../body'
import { TemplateHelperButton } from './helper/TemplateHelperButton'
import { FlowSelect } from './FlowSelect'
import { ScribanField } from './helper/ScribanField'
import { languageForContentType, templateLanguage } from './code/languages'

interface Header {
  name: string
  value: string
  secret?: boolean
}

interface Props {
  field: ProcessorField
  value: unknown
  errors?: string[]
  /** Show "is required" for an empty required field; off until the field is touched or a save is tried. */
  showRequired?: boolean
  onChange: (value: unknown) => void
  /** The processor's other settings: a template next to a contentType setting is highlighted in that type's language. */
  settings?: JsonObject
}

/** A step's settings with what the server uses for the ones left out, so a step saved before a setting existed shows as it runs. */
export function effectiveSettings(type: ProcessorType | undefined, settings: JsonObject | null | undefined): JsonObject {
  return { ...type?.defaults, ...settings }
}

/** True when a field's visibleWhen ("key=a|b") matches the current settings. */
export function isFieldVisible(field: ProcessorField, settings: JsonObject): boolean {
  if (!field.visibleWhen) return true
  // "a=x|y&b=z": every &-joined condition must hold; | lists the allowed values.
  return field.visibleWhen.split('&').every((condition) => {
    const [key, values] = condition.split('=', 2)
    const current = settings[key]
    const text = current === undefined || current === null ? '' : String(current)
    return (values ?? '').split('|').includes(text)
  })
}

/** Renders the right Radix control for a processor setting, based on the field kind the server describes. */
export function ProcessorFieldEditor({ field, value, errors, showRequired = true, onChange, settings }: Props) {
  if (field.kind === 'switch') {
    return (
      <Box>
        <Text as="label" size="2">
          <Flex gap="2" align="center">
            <Switch size="1" checked={value === true} onCheckedChange={onChange} />
            {field.label}
          </Flex>
        </Text>
        {field.help && <Text as="p" size="1" color="gray" mt="1">{field.help}</Text>}
        <FieldError errors={errors} />
      </Box>
    )
  }

  const missing = showRequired && field.required && !(errors && errors.length) && isEmptyValue(value)

  return (
    <Box>
      <Flex justify="between" align="center" mb="2" gap="3">
        <Text as="div" size="2" weight="medium">
          {field.label}{field.required && <Text color="red" aria-hidden> *</Text>}
        </Text>
        {field.kind === 'code' && field.key === 'schema' && <SchemaBuilder onBuild={onChange} />}
        {field.kind === 'template' && (
          <TemplateHelperButton label={field.label} field={field.key} value={asText(value)}
            contentType={templateContentType(field, settings, asText(value))} onChange={onChange} />
        )}
      </Flex>
      <Control field={field} value={value} onChange={onChange} settings={settings} />
      {field.help && <Text as="p" size="1" color="gray" mt="1">{field.help}</Text>}
      <FieldError errors={missing ? [`${field.label} is required.`] : errors} />
    </Box>
  )
}

function asText(value: unknown): string {
  return typeof value === 'string' ? value : ''
}

/**
 * The content type a template writes, so the helper knows how to insert values and what to check: the step's own
 * content type, its Content-Type header, or an email's or log's format. Undefined when nothing says, which the helper
 * reads as JSON, so text that plainly isn't JSON or XML counts as text.
 */
function templateContentType(field: ProcessorField, settings: JsonObject | undefined, text: string): string | undefined {
  const setting = field.key === 'resultBody' ? settings?.resultContentType : settings?.contentType
  if (typeof setting === 'string') return setting
  if (field.key === 'body' && typeof settings?.bodyFormat === 'string') return settings.bodyFormat === 'html' ? 'text/html' : 'text/plain'
  if (Array.isArray(settings?.headers)) {
    const header = (settings.headers as Header[]).find((h) => h.name?.trim().toLowerCase() === 'content-type')
    if (header?.value && !header.value.includes('{{')) return header.value
  }
  return text.trim() === '' || /^\s*(\[|\{(?!\{)|<|\{\{)/.test(text) ? undefined : 'text/plain'
}

function isEmptyValue(value: unknown) {
  return value === null || value === undefined || (typeof value === 'string' && value.trim() === '') || (Array.isArray(value) && value.length === 0)
}

function Control({ field, value, onChange, settings }: Omit<Props, 'errors' | 'showRequired'>) {
  switch (field.kind) {
    case 'template':
    case 'code': {
      const text = typeof value === 'string' ? value : ''
      const contentType = typeof settings?.contentType === 'string' ? settings.contentType : undefined
      const language = field.kind === 'template' ? templateLanguage(contentType, text)
        : field.key === 'xmlSchema' ? 'xml'
        : field.key === 'openApi' && !/^\s*[[{]/.test(text) ? 'yaml'
          : field.key === 'body' && contentType ? languageForContentType(contentType)
            : field.key === 'expression' ? 'plaintext' : guessLanguage(text)
      return (
        <CodeEditor value={text} language={language} minHeight={field.kind === 'code' || text.includes('\n') ? 140 : 60}
          maxHeight={420} label={field.label} onChange={(v) => onChange(v)} />
      )
    }
    case 'longText':
      return (
        <TextArea value={typeof value === 'string' ? value : ''} rows={4} resize="vertical" aria-label={field.label}
          placeholder="Write a note" onChange={(e) => onChange(e.target.value)} />
      )
    case 'expression':
      return (
        <ScribanField expression label={field.label} field={field.key} value={asText(value)} placeholder="e.g. request.json.id" onChange={onChange} />
      )
    case 'number':
      return <NumberControl field={field} value={value} onChange={onChange} />
    case 'select':
      return <SelectControl field={field} value={value} onChange={onChange} />
    case 'groupedSelect':
      return <GroupedPicker field={field} value={value} onChange={onChange} />
    case 'headers':
      return <HeadersEditor value={Array.isArray(value) ? (value as Header[]) : []} canBeSecret={field.canBeSecret} onChange={onChange} />
    case 'password':
      return <PasswordControl value={value} onChange={onChange} />
    case 'file':
      return <FileControl value={typeof value === 'string' ? value : null} onChange={onChange} />
    case 'flow':
      return <FlowSelect value={value} onChange={onChange} />
    case 'rows':
      return <RowsEditor field={field} value={Array.isArray(value) ? (value as JsonObject[]) : []} onChange={onChange} />
    default:
      return field.scriban ? (
        <ScribanField label={field.label} field={field.key} value={asText(value)} block={field.scriban === 'block'} onChange={onChange} />
      ) : (
        <TextField.Root value={asText(value)} onChange={(e) => onChange(e.target.value)} />
      )
  }
}

/** Radix Select can't hold an empty value, so '' is mapped to a placeholder token. */
const EMPTY = '__empty__'

function SelectControl({ field, value, onChange }: Omit<Props, 'errors' | 'showRequired'>) {
  const options = field.options ?? []
  const current = value === null || value === undefined ? '' : String(value)
  return (
    <Select.Root value={current === '' ? EMPTY : current} onValueChange={(v) => onChange(v === EMPTY ? '' : v)}>
      <Select.Trigger style={{ width: '100%', minWidth: 0 }} />
      <Select.Content>
        {options.map((o, i) => (
          <Select.Item key={o || EMPTY} value={o || EMPTY}>{field.optionLabels?.[i] ?? o}</Select.Item>
        ))}
      </Select.Content>
    </Select.Root>
  )
}

/** A secret as the server gives it back: encrypted, so there's nothing to show. */
function isSaved(value: unknown) {
  return typeof value === 'string' && value.startsWith('enc:')
}

function PasswordControl({ value, onChange, label, inRow }: {
  value: unknown
  onChange: (value: unknown) => void
  label?: string
  /** In a table row, which is narrow on a phone. */
  inRow?: boolean
}) {
  if (isSaved(value)) {
    return (
      <Flex gap={inRow ? '2' : '3'} align="center" wrap="wrap">
        <Badge color="green" variant="soft" size="2"><LockClosedIcon /> {inRow ? 'Saved' : 'Saved (encrypted)'}</Badge>
        <Button size="1" variant="soft" color="gray" onClick={() => onChange('')}>Replace</Button>
      </Flex>
    )
  }
  return (
    <TextField.Root type="password" autoComplete="new-password" aria-label={label} value={typeof value === 'string' ? value : ''}
      placeholder="Encrypted when you save" onChange={(e) => onChange(e.target.value)} />
  )
}

function FileControl({ value, onChange }: { value: string | null; onChange: (value: unknown) => void }) {
  const input = useRef<HTMLInputElement>(null)
  const [uploading, setUploading] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const file = useQuery({ queryKey: ['file', value], queryFn: () => api.file(value!), enabled: !!value, retry: false })

  const upload = async (picked: File | undefined) => {
    if (!picked) return
    setUploading(true)
    setError(null)
    try {
      const saved = await api.uploadFile(picked)
      onChange(saved.id)
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setUploading(false)
      if (input.current) input.current.value = ''
    }
  }

  return (
    <Box>
      <input ref={input} type="file" hidden onChange={(e) => upload(e.target.files?.[0])} />
      {value ? (
        <Card size="1" variant="surface">
          <Flex justify="between" align="center" gap="3">
            <Box minWidth="0">
              {file.data ? (
                <>
                  <Text as="div" size="2" weight="medium" truncate>{file.data.fileName}</Text>
                  <Text as="div" size="1" color="gray">{file.data.contentType} · {formatSize(file.data.size)}</Text>
                </>
              ) : file.isError ? (
                <Text size="2" color="red">This file is no longer stored. Upload it again.</Text>
              ) : (
                <Spinner />
              )}
            </Box>
            <Flex gap="2" flexShrink="0">
              {file.data && (
                <Button size="1" variant="soft" color="gray" asChild>
                  <a href={fileContentUrl(value)} download={file.data.fileName}><DownloadIcon /> Download</a>
                </Button>
              )}
              <Button size="1" variant="soft" loading={uploading} onClick={() => input.current?.click()}>
                <UploadIcon /> Replace
              </Button>
            </Flex>
          </Flex>
        </Card>
      ) : (
        <Button variant="soft" loading={uploading} onClick={() => input.current?.click()}>
          <UploadIcon /> Upload a file
        </Button>
      )}
      {error && <Text as="p" size="1" color="red" mt="1">{error}</Text>}
    </Box>
  )
}

function newRow(field: ProcessorField): JsonObject {
  const row: JsonObject = {}
  for (const column of field.columns ?? []) {
    if (column.default !== null && column.default !== undefined) row[column.key] = structuredClone(column.default)
  }
  return row
}

function RowsEditor({ field, value, onChange }: { field: ProcessorField; value: JsonObject[]; onChange: (value: unknown) => void }) {
  const columns = field.columns ?? []
  const set = (index: number, key: string, v: unknown) =>
    onChange(value.map((row, i) => (i === index ? { ...row, [key]: v } : row)))

  return (
    <Flex direction="column" gap="2">
      {value.length > 0 && (
        <Flex direction="column" gap="2" style={{ maxHeight: 320, overflowY: 'auto', overflowX: 'hidden', paddingRight: 8 }}>
          <Flex gap="2" pr="6">
            {columns.map((c) => (
              <Box key={c.key} flexGrow="1" flexBasis="0" minWidth="0"><Text size="1" color="gray" truncate>{c.label}</Text></Box>
            ))}
          </Flex>
          {value.map((row, index) => (
            <Flex key={index} gap="2" align="center">
              {columns.map((c) => (
                <Box key={c.key} flexGrow="1" flexBasis="0" minWidth="0">
                  <RowCell column={c} rowsKey={field.key} row={row} onChange={(v) => set(index, c.key, v)} />
                </Box>
              ))}
              <IconButton variant="ghost" color="gray" aria-label="Remove row"
                onClick={() => onChange(value.filter((_, i) => i !== index))}>
                <Cross2Icon />
              </IconButton>
            </Flex>
          ))}
        </Flex>
      )}
      <Box>
        <Button size="2" variant="soft" color="gray" onClick={() => onChange([...value, newRow(field)])}>
          <PlusIcon /> Add row
        </Button>
      </Box>
    </Flex>
  )
}

function RowCell({ column, rowsKey, row, onChange }: { column: ProcessorField; rowsKey: string; row: JsonObject; onChange: (value: unknown) => void }) {
  if (!isFieldVisible(column, row)) return <Text size="1" color="gray">n/a</Text>
  const value = row[column.key]
  switch (column.kind) {
    case 'select':
      return <SelectControl field={column} value={value} onChange={onChange} />
    case 'groupedSelect':
      return <GroupedPicker field={column} value={value} onChange={onChange} />
    case 'switch':
      return <Switch size="1" checked={value === true} onCheckedChange={onChange} />
    case 'password':
      return <PasswordControl inRow value={value} onChange={onChange} />
    case 'number':
      return <NumberControl field={column} value={value} onChange={onChange} compact />
    default: {
      if (column.scriban || column.kind === 'expression') {
        const block = column.scriban === 'block'
        return (
          <ScribanField label={column.label} field={`${rowsKey}.${column.key}`} value={asText(value)} placeholder={column.label}
            expression={column.kind === 'expression'} block={block}
            contentType={block ? templateContentType(column, row, asText(value)) : undefined} onChange={onChange} />
        )
      }
      return (
        <TextField.Root value={asText(value)} placeholder={column.label} spellCheck={false}
          onChange={(e) => onChange(e.target.value)} />
      )
    }
  }
}

function HeadersEditor({ value, canBeSecret, onChange }: { value: Header[]; canBeSecret?: boolean; onChange: (value: Header[]) => void }) {
  const set = (index: number, patch: Partial<Header>) =>
    onChange(value.map((h, i) => (i === index ? { ...h, ...patch } : h)))
  // A saved secret can't be shown, so taking the mark off starts with an empty value.
  const setSecret = (index: number, secret: boolean) =>
    onChange(value.map((h, i) => (i === index ? { name: h.name, value: !secret && isSaved(h.value) ? '' : h.value, ...(secret && { secret }) } : h)))

  return (
    <Flex direction="column" gap="2">
      <Flex direction="column" gap="2" style={{ maxHeight: 240, overflowY: 'auto', overflowX: 'hidden', paddingRight: 8 }}>
      {canBeSecret && value.length > 0 && (
        <Flex gap="2" align="center">
          <Box width="35%" minWidth="0"><Text as="div" size="1" color="gray">Name</Text></Box>
          <Box flexGrow="1" minWidth="0"><Text as="div" size="1" color="gray">Value</Text></Box>
          <Text as="div" size="1" color="gray" className="secret-cell">Secret</Text>
          <Box width="27px" />
        </Flex>
      )}
      {value.map((header, index) => (
        <Flex key={index} gap="2" align="center">
          <Box width="35%" minWidth="0">
            <TextField.Root placeholder="key" value={header.name}
              onChange={(e) => set(index, { name: e.target.value })} />
          </Box>
          <Box flexGrow="1" minWidth="0">
            {canBeSecret && header.secret ? (
              <PasswordControl inRow label={header.name.trim() ? `${header.name.trim()} header` : 'Header value'} value={header.value}
                onChange={(value) => set(index, { value: asText(value) })} />
            ) : (
              <ScribanField label={header.name.trim() ? `${header.name.trim()} header` : 'Header value'} placeholder="Value or {{ template }}"
                value={header.value ?? ''} onChange={(value) => set(index, { value })} />
            )}
          </Box>
          {canBeSecret && (
            <Flex justify="center" className="secret-cell">
              <Switch size="1" checked={header.secret === true} onCheckedChange={(secret) => setSecret(index, secret)}
                aria-label={`Keep ${header.name.trim() || 'this value'} secret`} />
            </Flex>
          )}
          <IconButton variant="ghost" color="gray" aria-label="Remove header"
            onClick={() => onChange(value.filter((_, i) => i !== index))}>
            <Cross2Icon />
          </IconButton>
        </Flex>
      ))}
      </Flex>
      <Box>
        <Button size="2" variant="soft" color="gray" onClick={() => onChange([...value, { name: '', value: '' }])}>
          <PlusIcon /> Add header
        </Button>
      </Box>
    </Flex>
  )
}

/** The problem with a number setting, or null when it's a whole number inside the field's range. */
export function numberProblem(field: ProcessorField, value: unknown): string | null {
  if (value === null || value === undefined || value === '') return null
  const range = field.min != null && field.max != null ? ` between ${field.min} and ${field.max}` : ''
  const n = typeof value === 'number' ? value : /^\s*-?\d+\s*$/.test(String(value)) ? Number(value) : NaN
  if (!Number.isInteger(n)) return `Enter a whole number${range}.`
  if ((field.min != null && n < field.min) || (field.max != null && n > field.max)) return `Enter a whole number${range}.`
  return null
}

/** Whole-number box. Text that isn't a number is kept (so you can see and fix it) and flagged straight away. */
function NumberControl({ field, value, onChange, compact }: { field: ProcessorField; value: unknown; onChange: (v: unknown) => void; compact?: boolean }) {
  const text = value === null || value === undefined ? '' : String(value)
  const problem = numberProblem(field, value)
  const input = (
    <TextField.Root inputMode="numeric" value={text} color={problem ? 'red' : undefined}
      aria-invalid={!!problem} placeholder={field.min != null && field.max != null ? `${field.min}–${field.max}` : undefined}
      onChange={(e) => {
        const raw = e.target.value
        onChange(raw.trim() === '' ? null : /^\s*-?\d+\s*$/.test(raw) ? Number(raw) : raw)
      }} />
  )
  if (compact) return input
  return (
    <Box>
      {input}
      {problem && <Text as="p" size="1" color="red" mt="1">{problem}</Text>}
    </Box>
  )
}
