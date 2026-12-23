import { useEffect, useMemo, useState, type ReactNode } from 'react'
import {
  Badge, Box, Button, Callout, Card, Code, Dialog, Flex, IconButton, SegmentedControl, Table, Text, Tooltip,
} from '@radix-ui/themes'
import { CopyIcon, DownloadIcon, EnterFullScreenIcon, ExclamationTriangleIcon, ExternalLinkIcon, FileIcon } from '@radix-ui/react-icons'
import {
  blobType, bytesToBase64, contentTypeParam, decodeLossy, detectKind, formatSize, hexDump, isRasterImage, mediaType, parseMultipart,
  prettyMarkup, type BodyKind, type MultipartPart,
} from '../body'
import { prettyJson } from '../format'

/** Bodies longer than this (in characters) are shown without colours, which would freeze the page. */
const MaxHighlightLength = 200_000

const MODES: Record<BodyKind, string[]> = {
  empty: [],
  json: ['Pretty', 'Raw'],
  text: ['Wrap', 'No wrap'],
  xml: ['Pretty', 'Raw'],
  html: ['Pretty', 'Raw', 'Preview'],
  form: ['Table', 'Raw'],
  multipart: ['Parts', 'Raw'],
  image: ['Preview', 'Hex'],
  binary: ['Hex', 'Base64', 'As text'],
}

interface Props {
  bytes: Uint8Array
  /** Full size of the body; larger than bytes.length when history only kept part of it. */
  size: number
  contentType: string | null
  truncated?: boolean
  /** Server URL for the raw body; used for Download when given. */
  downloadUrl?: string
  fileName?: string
  /** Most the scroll box may grow to. Default 360; "none" fills the parent. */
  maxHeight?: number | string
  /** Title for the "Open in a dialog" button; leave out to hide the button. */
  expandTitle?: string
}

/** Shows a request or response body in the most useful way for its content type. */
export function BodyViewer({ bytes, size, contentType, truncated, downloadUrl, fileName = 'body', maxHeight = 360, expandTitle }: Props) {
  const kind = useMemo(() => detectKind(contentType, bytes), [contentType, bytes])
  const modes = MODES[kind]
  const [mode, setMode] = useState(modes[0] ?? '')
  const text = useMemo(() => decodeLossy(bytes), [bytes])
  const blobUrl = useBlobUrl(bytes, blobType(mediaType(contentType)))
  const parts = useMemo(() => {
    const boundary = kind === 'multipart' ? contentTypeParam(contentType, 'boundary') : null
    return boundary ? parseMultipart(bytes, boundary) : []
  }, [kind, contentType, bytes])
  const copyable = kind !== 'image' && kind !== 'binary' && kind !== 'empty'

  return (
    // minWidth 0 + width 100%: the body never widens its container; long lines scroll inside the body box instead.
    <Flex direction="column" gap="2" flexGrow="1" style={{ minHeight: 0, minWidth: 0, width: '100%' }}>
      <Flex gap="2" align="center" wrap="wrap">
        <Badge color="gray" variant="soft">{contentType || 'no content type'}</Badge>
        <Text size="1" color="gray">{formatSize(size)}</Text>
        <Box flexGrow="1" />
        {modes.length > 1 && (
          <SegmentedControl.Root size="1" value={mode} onValueChange={setMode}>
            {modes.map((m) => <SegmentedControl.Item key={m} value={m}>{m}</SegmentedControl.Item>)}
          </SegmentedControl.Root>
        )}
        {copyable && (
          <Tooltip content="Copy">
            <IconButton size="1" variant="soft" color="gray" aria-label="Copy body" onClick={() => navigator.clipboard.writeText(text)}>
              <CopyIcon />
            </IconButton>
          </Tooltip>
        )}
        {expandTitle && kind !== 'empty' && (
          <Dialog.Root>
            <Tooltip content="Open in a dialog">
              <Dialog.Trigger>
                <IconButton size="1" variant="soft" color="gray" aria-label="Open body in a dialog"><EnterFullScreenIcon /></IconButton>
              </Dialog.Trigger>
            </Tooltip>
            <Dialog.Content maxWidth="1400px" size="4" aria-describedby={undefined} style={{ height: '90vh', display: 'flex', flexDirection: 'column' }}>
              <Flex justify="between" align="center" mb="3">
                <Dialog.Title mb="0">{expandTitle}</Dialog.Title>
                <Dialog.Close><Button variant="soft" color="gray">Close</Button></Dialog.Close>
              </Flex>
              <BodyViewer bytes={bytes} size={size} contentType={contentType} truncated={truncated}
                downloadUrl={downloadUrl} fileName={fileName} maxHeight="none" />
            </Dialog.Content>
          </Dialog.Root>
        )}
        {kind !== 'empty' && (
          <Tooltip content="Download">
            <IconButton size="1" variant="soft" color="gray" aria-label="Download body" asChild>
              <a href={downloadUrl ?? blobUrl} download={fileName}><DownloadIcon /></a>
            </IconButton>
          </Tooltip>
        )}
      </Flex>

      {truncated && (
        <Callout.Root color="amber" size="1">
          <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
          <Callout.Text>
            Only the first {formatSize(bytes.length)} of {formatSize(size)} was stored (DevEcho:MaxCapturedBodyLength).
            Download gives you the stored part.
          </Callout.Text>
        </Callout.Root>
      )}

      {/* Capped height with its own scroll bar, so a large body never blows out the page. */}
      <Box flexGrow="1" style={{
        minHeight: 160, maxHeight, overflow: 'auto', minWidth: 0, maxWidth: '100%', background: 'var(--gray-a2)', borderRadius: 'var(--radius-3)',
      }}>
        <Box p="3" height={kind === 'html' && mode === 'Preview' ? '100%' : undefined}>
          <BodyContent kind={kind} mode={mode} bytes={bytes} text={text} parts={parts} blobUrl={blobUrl} />
        </Box>
      </Box>
    </Flex>
  )
}

function BodyContent({ kind, mode, bytes, text, parts, blobUrl }: {
  kind: BodyKind
  mode: string
  bytes: Uint8Array
  text: string
  parts: MultipartPart[]
  blobUrl: string
}) {
  switch (kind) {
    case 'empty':
      return <Text size="2" color="gray">No body.</Text>
    case 'json': {
      if (mode === 'Raw') return <Pre wrap>{text}</Pre>
      const pretty = prettyJson(text)
      if (pretty === null) return <Pre>{text}</Pre>
      // Colouring a huge body freezes the page; past this size it's shown plain.
      return <Pre>{pretty.length > MaxHighlightLength ? pretty : highlightJson(pretty)}</Pre>
    }
    case 'text':
      return <Pre wrap={mode === 'Wrap'}>{text}</Pre>
    case 'xml':
      return <Pre>{mode === 'Pretty' ? prettyMarkup(text) : text}</Pre>
    case 'html':
      if (mode === 'Preview') {
        // Empty sandbox: no scripts, forms, popups or same-origin access.
        // White in both themes: pages that set no background assume a white one (black default text).
        return <iframe title="HTML preview" sandbox="" srcDoc={text}
          style={{ display: 'block', width: '100%', height: '100%', minHeight: 320, border: 0, background: 'white', borderRadius: 'var(--radius-2)' }} />
      }
      return <Pre>{mode === 'Pretty' ? prettyMarkup(text) : text}</Pre>
    case 'form': {
      if (mode === 'Raw') return <Pre wrap>{text}</Pre>
      const fields = [...new URLSearchParams(text).entries()]
      return (
        <Table.Root size="1">
          <Table.Header>
            <Table.Row><Table.ColumnHeaderCell>Field</Table.ColumnHeaderCell><Table.ColumnHeaderCell>Value</Table.ColumnHeaderCell></Table.Row>
          </Table.Header>
          <Table.Body>
            {fields.map(([name, value], i) => (
              <Table.Row key={i}>
                <Table.Cell><Code variant="ghost">{name}</Code></Table.Cell>
                <Table.Cell><Code variant="ghost" style={{ wordBreak: 'break-all' }}>{value}</Code></Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table.Root>
      )
    }
    case 'multipart': {
      if (mode === 'Raw') return <Pre wrap>{text}</Pre>
      if (parts.length === 0) return <Text size="2" color="gray">Could not split this multipart body. Switch to Raw.</Text>
      return (
        <Flex direction="column" gap="2">
          {parts.map((part, i) => <MultipartPartCard key={i} part={part} />)}
        </Flex>
      )
    }
    case 'image':
      return mode === 'Hex' ? <HexView bytes={bytes} /> : blobUrl ? <ImagePreview src={blobUrl} /> : null
    case 'binary':
      if (mode === 'Base64') return <Pre wrap>{bytesToBase64(bytes.subarray(0, 64 * 1024))}</Pre>
      if (mode === 'As text') return <Pre>{decodeLossy(bytes.subarray(0, 64 * 1024))}</Pre>
      return <HexView bytes={bytes} />
  }
}

function Pre({ children, wrap }: { children: ReactNode; wrap?: boolean }) {
  return (
    <Code variant="ghost" size="2" style={{
      display: 'block', whiteSpace: wrap ? 'pre-wrap' : 'pre', overflowWrap: wrap ? 'anywhere' : undefined,
    }}>
      {children}
    </Code>
  )
}

function HexView({ bytes }: { bytes: Uint8Array }) {
  return (
    <>
      {bytes.length > 4096 && <Text as="p" size="1" color="gray" mb="2">Showing the first 4 KB. Download for the rest.</Text>}
      <Pre>{hexDump(bytes)}</Pre>
    </>
  )
}

function ImagePreview({ src }: { src: string }) {
  const [size, setSize] = useState<string | null>(null)
  return (
    <Flex direction="column" gap="2" align="start">
      <Box p="2" style={{
        borderRadius: 'var(--radius-2)',
        background: 'repeating-conic-gradient(var(--gray-a4) 0% 25%, transparent 0% 50%) 50% / 16px 16px',
      }}>
        <img src={src} alt="Body preview" style={{ maxWidth: '100%', maxHeight: 300, display: 'block' }}
          onLoad={(e) => setSize(`${e.currentTarget.naturalWidth} × ${e.currentTarget.naturalHeight}`)} />
      </Box>
      {size && <Text size="1" color="gray">{size} px</Text>}
    </Flex>
  )
}

function MultipartPartCard({ part }: { part: MultipartPart }) {
  const [showHex, setShowHex] = useState(false)
  const type = mediaType(part.contentType)
  const url = useBlobUrl(part.bytes, blobType(type))
  const isFile = part.fileName !== null

  if (!isFile) {
    return (
      <Card size="1">
        <Flex gap="3" align="center">
          <Badge variant="soft">field</Badge>
          <Code variant="ghost">{part.name}</Code>
          <Text size="2" style={{ wordBreak: 'break-all' }}>{decodeLossy(part.bytes)}</Text>
        </Flex>
      </Card>
    )
  }

  const isImage = isRasterImage(type)
  const isText = type.startsWith('text/') || type.includes('json') || type.includes('xml')
  return (
    <Card size="1">
      <Flex gap="3" align="start">
        {isImage
          ? url && <img src={url} alt={part.fileName ?? ''} style={{ width: 64, height: 64, objectFit: 'cover', borderRadius: 'var(--radius-2)' }} />
          : <FileIcon width={24} height={24} color="var(--gray-9)" />}
        <Flex direction="column" gap="1" flexGrow="1" style={{ minWidth: 0 }}>
          <Flex gap="2" align="center" wrap="wrap">
            <Badge variant="soft" color="violet">file</Badge>
            <Code variant="ghost">{part.name}</Code>
            <Text size="2" weight="medium">{part.fileName}</Text>
          </Flex>
          <Text size="1" color="gray">{part.contentType ?? 'no content type'} · {formatSize(part.bytes.length)}</Text>
          {isText && (
            <Code variant="ghost" size="1" style={{ whiteSpace: 'pre', display: 'block', color: 'var(--gray-11)' }}>
              {decodeLossy(part.bytes.subarray(0, 2048)).split('\n').slice(0, 3).join('\n')}
            </Code>
          )}
          {showHex && <HexView bytes={part.bytes} />}
        </Flex>
        <Flex gap="1" flexShrink="0">
          {isImage && (
            <Button size="1" variant="soft" color="gray" asChild>
              <a href={url} target="_blank" rel="noreferrer"><ExternalLinkIcon /> Open</a>
            </Button>
          )}
          {!isImage && !isText && (
            <Button size="1" variant="soft" color="gray" onClick={() => setShowHex((v) => !v)}>
              {showHex ? 'Hide hex' : 'View hex'}
            </Button>
          )}
          <Button size="1" variant="soft" asChild>
            <a href={url} download={part.fileName ?? 'part'}><DownloadIcon /> Download</a>
          </Button>
        </Flex>
      </Flex>
    </Card>
  )
}

/** Object URL for the bytes, created and revoked inside one effect so StrictMode re-runs can't leave a dead URL. */
function useBlobUrl(bytes: Uint8Array, type: string): string {
  const [url, setUrl] = useState('')
  useEffect(() => {
    const created = URL.createObjectURL(new Blob([bytes as BlobPart], { type }))
    setUrl(created)
    return () => URL.revokeObjectURL(created)
  }, [bytes, type])
  return url
}

/** Colours JSON tokens using Radix colour variables. Returns React nodes, never HTML. */
function highlightJson(json: string): ReactNode[] {
  const pattern = /("(?:\\u[a-fA-F0-9]{4}|\\[^u]|[^\\"])*"(?:\s*:)?|\b(?:true|false|null)\b|-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?)/g
  const nodes: ReactNode[] = []
  let last = 0
  for (const match of json.matchAll(pattern)) {
    const token = match[0]
    const index = match.index ?? 0
    if (index > last) nodes.push(json.slice(last, index))
    const color = token.startsWith('"')
      ? token.trimEnd().endsWith(':') ? 'var(--accent-11)' : 'var(--green-11)'
      : /true|false|null/.test(token) ? 'var(--purple-11)' : 'var(--orange-11)'
    nodes.push(<span key={index} style={{ color }}>{token}</span>)
    last = index + token.length
  }
  nodes.push(json.slice(last))
  return nodes
}
