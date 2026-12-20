import { Link } from 'react-router'
import { Card, Flex, Heading, Table, Text } from '@radix-ui/themes'
import type { MailStats, TrafficStats } from '../api'
import { EmptyState } from './Page'
import { count, ms, percent } from './DashboardParts'

/** Dashboard cards for the SMTP inbox and the HTTP proxy. */

export function TopRecipientsCard({ stats }: { stats: MailStats }) {
  return (
    <Card size="3">
      <Heading as="h2" size="3" mb="1">Top email recipients</Heading>
      <Text as="p" size="1" color="gray" mb="4">{`${count(stats.current.recipients)} different addresses in this period`}</Text>
      {stats.topRecipients.length === 0 ? (
        <EmptyState compact title="Nothing yet">No emails in this period.</EmptyState>
      ) : (
        <Table.Root size="2">
          <Table.Header>
            <Table.Row>
              <Table.ColumnHeaderCell>Recipient</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Emails</Table.ColumnHeaderCell>
            </Table.Row>
          </Table.Header>
          <Table.Body>
            {stats.topRecipients.map((r) => (
              <Table.Row key={r.address}>
                <Table.Cell style={{ wordBreak: 'break-all' }}>
                  <Link to={`/inbox?q=${encodeURIComponent(r.address)}&in=recipient`}>{r.address}</Link>
                </Table.Cell>
                <Table.Cell justify="end">{r.received}</Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table.Root>
      )}
    </Card>
  )
}

export function BusiestHostsCard({ stats }: { stats: TrafficStats }) {
  return (
    <Card size="3">
      <Heading as="h2" size="3" mb="1">Busiest proxied hosts</Heading>
      <Text as="p" size="1" color="gray" mb="4">{`${count(stats.current.hosts)} different hosts in this period`}</Text>
      {stats.busiestHosts.length === 0 ? (
        <EmptyState compact title="Nothing yet">No calls through the proxy in this period.</EmptyState>
      ) : (
        <Table.Root size="2">
          <Table.Header>
            <Table.Row>
              <Table.ColumnHeaderCell>Host</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Calls</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Avg</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Errors</Table.ColumnHeaderCell>
            </Table.Row>
          </Table.Header>
          <Table.Body>
            {stats.busiestHosts.map((h) => (
              <Table.Row key={h.host}>
                <Table.Cell style={{ wordBreak: 'break-all' }}>
                  <Link to={`/traffic?host=${encodeURIComponent(h.host)}`}>{h.host}</Link>
                </Table.Cell>
                <Table.Cell justify="end">{h.calls}</Table.Cell>
                <Table.Cell justify="end">{h.avgMs === null ? '–' : ms(h.avgMs)}</Table.Cell>
                <Table.Cell justify="end">{percent(h.errorRate)}</Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table.Root>
      )}
    </Card>
  )
}

const CALL_TYPES = [
  { key: 'decrypted', label: 'Decrypted HTTPS', color: 'var(--series-1)', note: 'recorded in full while decryption was on' },
  { key: 'tunnelled', label: 'Tunnelled HTTPS', color: 'var(--series-2)', note: 'passed through: host, timing and bytes only' },
  { key: 'plainHttp', label: 'Plain HTTP', color: 'var(--series-3)', note: 'http:// calls, always recorded in full' },
] as const

export function CallTypesCard({ stats }: { stats: TrafficStats }) {
  const total = stats.current.calls
  return (
    <Card size="3" className="viz-root">
      <Heading as="h2" size="3" mb="4">Proxy calls: decrypted vs tunnelled</Heading>
      {total === 0 ? (
        <EmptyState compact title="Nothing yet">No calls through the proxy in this period.</EmptyState>
      ) : (
        <>
          <Flex gap="2px" mb="4" style={{ height: 16 }} role="img" aria-label="Share of calls by type">
            {CALL_TYPES.filter((t) => stats.current[t.key] > 0).map((t) => (
              <div key={t.key} title={`${t.label}: ${stats.current[t.key]}`}
                style={{ flexGrow: stats.current[t.key], background: t.color, borderRadius: 4, minWidth: 4 }} />
            ))}
          </Flex>
          <Flex direction="column" gap="3">
            {CALL_TYPES.map((t) => (
              <Flex key={t.key} gap="2" align="center" wrap="wrap">
                <span style={{ width: 10, height: 10, borderRadius: 2, background: t.color, flexShrink: 0 }} />
                <Text size="2" weight="medium">{t.label}</Text>
                <Text size="2" weight="bold">{stats.current[t.key]}</Text>
                <Text size="1" color="gray">{percent(stats.current[t.key] / total)}, {t.note}</Text>
              </Flex>
            ))}
          </Flex>
        </>
      )}
    </Card>
  )
}
