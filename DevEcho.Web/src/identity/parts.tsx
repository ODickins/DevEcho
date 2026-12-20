import { useState, type ReactNode } from 'react'
import { Badge, Box, Code, Flex, IconButton, SegmentedControl, Table, Text, TextField, Tooltip } from '@radix-ui/themes'
import { CheckIcon, CopyIcon, Cross2Icon } from '@radix-ui/react-icons'
import type { Claims, SamlAttribute } from './identityApi'

/**
 * Copies text, and shows a tick for a moment.
 * inline (default) is a small ghost button for use beside text. field is a 32px soft button
 * that lines up with size 2 inputs and buttons in the same row.
 */
export function CopyButton({ value, label = 'Copy', look = 'inline' }: { value: string; label?: string; look?: 'inline' | 'field' }) {
  const [copied, setCopied] = useState(false)
  return (
    <Tooltip content={copied ? 'Copied' : label}>
      <IconButton size={look === 'field' ? '2' : '1'} variant={look === 'field' ? 'soft' : 'ghost'} color="gray" aria-label={label}
        onClick={() => {
          void navigator.clipboard?.writeText(value)
          setCopied(true)
          window.setTimeout(() => setCopied(false), 1500)
        }}>
        {copied ? <CheckIcon /> : <CopyIcon />}
      </IconButton>
    </Tooltip>
  )
}

/** Chips with an input: Enter or comma adds, the cross removes. For roles, scopes, redirect addresses. */
export function TagInput({ values, onChange, placeholder, mono }: {
  values: string[]
  onChange: (values: string[]) => void
  placeholder: string
  mono?: boolean
}) {
  const [draft, setDraft] = useState('')
  const commit = () => {
    const parts = draft.split(/[,\n]/).map((p) => p.trim()).filter((p) => p.length > 0 && !values.includes(p))
    if (parts.length > 0) onChange([...values, ...parts])
    setDraft('')
  }
  return (
    <Flex direction="column" gap="2">
      {values.length > 0 && (
        <Flex gap="2" wrap="wrap">
          {values.map((value) => (
            <Badge key={value} size="2" variant="soft" color="gray" className="tag-chip" style={mono ? { fontFamily: 'var(--code-font-family)' } : undefined}>
              <span className="tag-chip-text">{value}</span>
              <button type="button" className="tag-chip-remove" aria-label={`Remove ${value}`} onClick={() => onChange(values.filter((v) => v !== value))}>
                <Cross2Icon width="12" height="12" />
              </button>
            </Badge>
          ))}
        </Flex>
      )}
      <TextField.Root size="2" value={draft} placeholder={placeholder} onChange={(e) => setDraft(e.target.value)} onBlur={commit}
        style={mono ? { fontFamily: 'var(--code-font-family)' } : undefined}
        onKeyDown={(e) => {
          if (e.key === 'Enter' || e.key === ',') {
            e.preventDefault()
            commit()
          } else if (e.key === 'Backspace' && draft === '' && values.length > 0) {
            onChange(values.slice(0, -1))
          }
        }} />
    </Flex>
  )
}

const TIME_CLAIMS = new Set(['exp', 'iat', 'nbf', 'auth_time'])

function ClaimValue({ name, value }: { name: string; value: unknown }) {
  if (Array.isArray(value) && value.every((v) => typeof v === 'string' || typeof v === 'number')) {
    return (
      <Flex gap="1" wrap="wrap">
        {value.map((v, i) => <Badge key={i} variant="soft" color={name === 'roles' ? 'indigo' : 'gray'}>{String(v)}</Badge>)}
      </Flex>
    )
  }

  if (value !== null && typeof value === 'object') {
    return <Code size="2" variant="ghost" style={{ whiteSpace: 'pre-wrap', wordBreak: 'break-all' }}>{JSON.stringify(value)}</Code>
  }

  if (TIME_CLAIMS.has(name) && typeof value === 'number') {
    return (
      <Flex gap="2" wrap="wrap" align="baseline">
        <Code size="2" variant="ghost">{value}</Code>
        <Text size="1" color="gray">{new Date(value * 1000).toLocaleString()}</Text>
      </Flex>
    )
  }

  return <Code size="2" variant="ghost" style={{ wordBreak: 'break-all' }}>{typeof value === 'string' ? value : JSON.stringify(value)}</Code>
}

/** Claims as a two-column table, with a switch to see the raw JSON. */
export function ClaimsView({ claims, empty }: { claims: Claims | null; empty?: ReactNode }) {
  const [mode, setMode] = useState<'table' | 'json'>('table')
  if (!claims) return <Text size="2" color="gray">{empty ?? 'Nothing is sent.'}</Text>
  const json = JSON.stringify(claims, null, 2)
  return (
    <Flex direction="column" gap="3">
      <Flex justify="between" align="center" gap="3">
        <SegmentedControl.Root size="1" value={mode} onValueChange={(v) => setMode(v as 'table' | 'json')}>
          <SegmentedControl.Item value="table">Claims</SegmentedControl.Item>
          <SegmentedControl.Item value="json">JSON</SegmentedControl.Item>
        </SegmentedControl.Root>
        <CopyButton value={json} label="Copy JSON" />
      </Flex>
      {mode === 'json' ? (
        <pre className="code-block">{json}</pre>
      ) : (
        <Box className="claims-scroll">
          <Table.Root size="1" variant="ghost">
            <Table.Body>
              {Object.entries(claims).map(([name, value]) => (
                <Table.Row key={name}>
                  <Table.RowHeaderCell className="claim-name"><Code size="2" variant="ghost" color="gray">{name}</Code></Table.RowHeaderCell>
                  <Table.Cell><ClaimValue name={name} value={value} /></Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Root>
        </Box>
      )}
    </Flex>
  )
}

export function SamlAttributesView({ nameId, nameIdFormat, attributes }: { nameId: string | null; nameIdFormat?: string; attributes: SamlAttribute[] }) {
  return (
    <Box className="claims-scroll">
      <Table.Root size="1" variant="ghost">
        <Table.Body>
          <Table.Row>
            <Table.RowHeaderCell className="claim-name"><Text size="2" weight="medium">NameID</Text></Table.RowHeaderCell>
            <Table.Cell>
              <Flex direction="column" gap="1">
                <Code size="2" variant="ghost">{nameId}</Code>
                {nameIdFormat && <Text size="1" color="gray">{nameIdFormat}</Text>}
              </Flex>
            </Table.Cell>
          </Table.Row>
          {attributes.map((a) => (
            <Table.Row key={a.name}>
              <Table.RowHeaderCell className="claim-name">
                <Code size="1" variant="ghost" color="gray" style={{ wordBreak: 'break-all' }}>{a.name}</Code>
              </Table.RowHeaderCell>
              <Table.Cell>
                <Flex gap="1" wrap="wrap">
                  {a.values.map((v, i) => <Badge key={i} variant="soft" color="gray" style={{ whiteSpace: 'normal', wordBreak: 'break-all' }}>{v}</Badge>)}
                </Flex>
              </Table.Cell>
            </Table.Row>
          ))}
        </Table.Body>
      </Table.Root>
    </Box>
  )
}

/** Round initials avatar for a person. */
export function Initials({ name, size = 40 }: { name: string; size?: number }) {
  const letters = name.split(/\s+/).filter(Boolean).slice(0, 2).map((p) => p[0]?.toUpperCase()).join('') || '?'
  return (
    <Flex align="center" justify="center" flexShrink="0" className="initials" aria-hidden
      style={{ width: size, height: size, fontSize: size * 0.38 }}>
      {letters}
    </Flex>
  )
}
