import { useMemo, type ReactNode } from 'react'
import { Badge, Box, Flex, Tabs, Text } from '@radix-ui/themes'
import type { DebugExchange, StoredBody } from '../api'
import { base64ToBytes, formatSize } from '../body'
import { methodColor, statusColor } from '../format'
import { BodyViewer } from './BodyViewer'
import { HeaderTable } from './HeaderTable'
import { ConnectionClosedNote } from './TestDialog'

/** A finished debug run: the request that came in beside the response that went out. */
export function DebugExchangePanes({ exchange, elapsedMs }: { exchange: DebugExchange; elapsedMs: number }) {
  const mono = { fontFamily: 'var(--code-font-family)' }
  return (
    <>
      <MessagePane title="Request" className="debug-settings" headers={exchange.requestHeaders} body={exchange.requestBody}
        summary={
          <>
            <Badge size="2" color={methodColor(exchange.method)} variant="soft" style={mono}>{exchange.method}</Badge>
            <Text size="2" truncate title={exchange.path + (exchange.queryString ?? '')} style={{ ...mono, flex: '1 1 0', minWidth: 0 }}>
              {exchange.path}{exchange.queryString}
            </Text>
          </>
        } />
      <MessagePane title="Response" className="debug-state" headers={exchange.responseHeaders} body={exchange.responseBody}
        note={exchange.connectionClosed && <ConnectionClosedNote />}
        summary={
          <>
            <Badge size="2" color={statusColor(exchange.statusCode)} variant="soft" style={mono}>{exchange.statusCode}</Badge>
            <Text size="1" color="gray">{elapsedMs.toFixed(1)} ms</Text>
            <Text size="1" color="gray">{formatSize(exchange.responseBody.size)}</Text>
          </>
        } />
    </>
  )
}

function MessagePane({ title, className, summary, note, headers, body }: {
  title: string
  className: string
  summary: ReactNode
  note?: ReactNode
  headers: Record<string, string>
  body: StoredBody
}) {
  const bytes = useMemo(() => base64ToBytes(body.data), [body.data])
  return (
    <Flex direction="column" className={className} style={{ minHeight: 0, border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)' }}>
      <Flex align="center" gap="3" px="4" pt="3">
        <Text size="2" weight="medium">{title}</Text>
        {summary}
      </Flex>
      {note && <Box px="4" pt="3">{note}</Box>}
      {/* Without a body (most GETs) the headers are the part worth seeing. */}
      <Tabs.Root defaultValue={body.size > 0 ? 'body' : 'headers'} style={{ display: 'flex', flexDirection: 'column', minHeight: 0, flexGrow: 1 }}>
        <Tabs.List size="2" mt="2" style={{ flexShrink: 0 }}>
          <Tabs.Trigger value="body">Body</Tabs.Trigger>
          <Tabs.Trigger value="headers">Headers ({Object.keys(headers).length})</Tabs.Trigger>
        </Tabs.List>
        <Tabs.Content value="body" className="fill-tab">
          <BodyViewer bytes={bytes} size={body.size} contentType={body.contentType} fileName={`debug-${title.toLowerCase()}`}
            expandTitle={`${title} body`} maxHeight="none" />
        </Tabs.Content>
        <Tabs.Content value="headers" className="fill-tab">
          <HeaderTable headers={headers} maxHeight="100%" />
        </Tabs.Content>
      </Tabs.Root>
    </Flex>
  )
}
