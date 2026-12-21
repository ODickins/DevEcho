import { useState } from 'react'
import { Link } from 'react-router'
import { useQuery } from '@tanstack/react-query'
import {
  Badge, Callout, Card, Flex, Grid, Heading, SegmentedControl, Table, Text,
} from '@radix-ui/themes'
import { InfoCircledIcon } from '@radix-ui/react-icons'
import { EmptyState, ErrorCallout, LoadingState, PageBody, PageHeader } from '../components/Page'
import { api, type MailStats, type Stats, type StatsRange, type TrafficStats } from '../api'
import { type Point } from '../components/LineChart'
import {
  ChartCard, RANGE_LABEL, Tile, change, count, ms, perBucket, percent, timeFormatFor,
} from '../components/DashboardParts'
import { BusiestHostsCard, CallTypesCard, TopRecipientsCard } from '../components/DashboardServices'

const REFRESH = 15_000

export function DashboardPage() {
  const [range, setRange] = useState<StatsRange>('24h')
  const stats = useQuery({ queryKey: ['stats', range], queryFn: () => api.stats(range), refetchInterval: REFRESH })
  const mail = useQuery({ queryKey: ['stats-mail', range], queryFn: () => api.mailStats(range), refetchInterval: REFRESH })
  const traffic = useQuery({ queryKey: ['stats-traffic', range], queryFn: () => api.trafficStats(range), refetchInterval: REFRESH })
  const loading = [stats, mail, traffic].some((q) => q.isPending)

  return (
    <PageBody>
      <PageHeader
        title="Dashboard"
        description={`Requests we answered, emails we caught and calls through our proxy in the ${RANGE_LABEL[range]}.`}
        actions={
          <>
            <SegmentedControl.Root value={range} onValueChange={(v) => setRange(v as StatsRange)} aria-label="Time range">
              <SegmentedControl.Item value="1h">1h</SegmentedControl.Item>
              <SegmentedControl.Item value="24h">24h</SegmentedControl.Item>
              <SegmentedControl.Item value="7d">7d</SegmentedControl.Item>
            </SegmentedControl.Root>
          </>
        }
      />

      {[
        { q: stats, what: 'request' },
        { q: mail, what: 'email' },
        { q: traffic, what: 'proxy' },
      ].filter(({ q }) => q.isError).map(({ q, what }) => (
        <ErrorCallout key={what} mb="5">
          {`We couldn't load the ${what} numbers: ${q.error?.message}`}{q.data && ' The numbers below are from the last time it answered.'}
        </ErrorCallout>
      ))}

      {loading
        ? <LoadingState label="Loading metrics…" />
        : <DashboardBody stats={stats.data} mail={mail.data} traffic={traffic.data} />}
    </PageBody>
  )
}

function DashboardBody({ stats, mail, traffic }: { stats?: Stats; mail?: MailStats; traffic?: TrafficStats }) {
  const range = stats?.range ?? mail?.range ?? traffic?.range ?? '24h'
  const timeFormat = timeFormatFor(range)
  const empty = (stats?.current.requests ?? 0) + (mail?.current.received ?? 0) + (traffic?.current.calls ?? 0) === 0

  return (
    <Flex direction="column" gap="5">
      {empty && (
        <Callout.Root color="gray" variant="surface">
          <Callout.Icon><InfoCircledIcon /></Callout.Icon>
          <Callout.Text>
            Nothing in the {RANGE_LABEL[range]} yet. Send a request to a flow, an email to our SMTP port, or a call through
            our proxy, or pick a longer range.
          </Callout.Text>
        </Callout.Root>
      )}

      <Grid columns={{ initial: '2', md: '3', xl: '6' }} gap="4">
        {stats && <RequestTiles stats={stats} />}
        {mail && <MailTiles mail={mail} />}
        {traffic && <TrafficTiles traffic={traffic} />}
      </Grid>

      <Grid columns={{ initial: '1', lg: '2' }} gap="5">
        {stats && (
          <>
            <ChartCard title="Requests over time" subtitle={`Requests per ${perBucket(stats.bucketMinutes)}`}
              points={stats.buckets.map((b): Point => ({ time: new Date(b.start), value: b.requests }))}
              formatValue={count} formatTime={timeFormat} label="requests" columnLabel="Requests" />
            <ChartCard title="Average response time" subtitle={`Mean per ${perBucket(stats.bucketMinutes)}; gaps mean no requests`}
              points={stats.buckets.map((b): Point => ({ time: new Date(b.start), value: b.avgMs }))}
              formatValue={ms} formatTime={timeFormat} label="average" columnLabel="Average" />
          </>
        )}
        {traffic && (
          <>
            <ChartCard title="Proxied calls over time" subtitle={`Calls through our proxy per ${perBucket(traffic.bucketMinutes)}`}
              points={traffic.buckets.map((b): Point => ({ time: new Date(b.start), value: b.calls }))}
              formatValue={count} formatTime={timeFormat} label="calls" columnLabel="Calls" />
            <ChartCard title="Proxy response time"
              subtitle={`Mean per ${perBucket(traffic.bucketMinutes)}; tunnels aren't timed, gaps mean no timed calls`}
              points={traffic.buckets.map((b): Point => ({ time: new Date(b.start), value: b.avgMs }))}
              formatValue={ms} formatTime={timeFormat} label="average" columnLabel="Average" />
          </>
        )}
        {mail && (
          <ChartCard title="Emails over time" subtitle={`Emails per ${perBucket(mail.bucketMinutes)}`}
            points={mail.buckets.map((b): Point => ({ time: new Date(b.start), value: b.received }))}
            formatValue={count} formatTime={timeFormat} label="emails" columnLabel="Emails" />
        )}
        {mail && <TopRecipientsCard stats={mail} />}
        {stats && <StatusCard stats={stats} />}
        {stats && <BusiestFlowsCard stats={stats} />}
        {traffic && <CallTypesCard stats={traffic} />}
        {traffic && <BusiestHostsCard stats={traffic} />}
      </Grid>
    </Flex>
  )
}

function RequestTiles({ stats }: { stats: Stats }) {
  const { current, previous } = stats
  return (
    <>
      <Tile label="Requests" value={count(current.requests)} change={change(current.requests, previous.requests)} />
      <Tile label="Avg response time" value={ms(current.avgMs)} change={change(current.avgMs, previous.avgMs)} lowerIsBetter />
      <Tile label="p95 response time" value={ms(current.p95Ms)} change={change(current.p95Ms, previous.p95Ms)} lowerIsBetter />
      <Tile label="Error rate (4xx + 5xx)" value={percent(current.errorRate)}
        change={current.requests && previous.requests ? { delta: current.errorRate - previous.errorRate, points: true } : null} lowerIsBetter />
      <Tile label="No flow matched" value={count(current.fallbackHits)} change={change(current.fallbackHits, previous.fallbackHits)} lowerIsBetter />
      <Tile label="Active flows" value={count(current.activeFlows)} hint="flows that answered at least once" />
    </>
  )
}

function MailTiles({ mail }: { mail: MailStats }) {
  const { current, previous } = mail
  return (
    <>
      <Tile label="Emails received" value={count(current.received)} change={change(current.received, previous.received)} />
      <Tile label="Unread emails" value={count(mail.unread)} hint={`in the inbox now, of ${count(mail.stored)} kept`} />
      <Tile label="Emails from Send email steps" value={count(current.fromSteps)}
        hint={current.received ? `${percent(current.fromSteps / current.received)} of emails received` : 'delivered straight to the inbox'} />
    </>
  )
}

function TrafficTiles({ traffic }: { traffic: TrafficStats }) {
  const { current, previous } = traffic
  return (
    <>
      <Tile label="Proxied calls" value={count(current.calls)} change={change(current.calls, previous.calls)} />
      <Tile label="Proxy response time" value={ms(current.avgMs)} change={change(current.avgMs, previous.avgMs)} lowerIsBetter />
      <Tile label="Proxy error rate" value={percent(current.errorRate)}
        change={current.calls && previous.calls ? { delta: current.errorRate - previous.errorRate, points: true } : null} lowerIsBetter />
    </>
  )
}

function BusiestFlowsCard({ stats }: { stats: Stats }) {
  return (
    <Card size="3">
      <Heading as="h2" size="3" mb="4">Busiest flows</Heading>
      {stats.busiestFlows.length === 0 ? (
        <EmptyState compact title="Nothing yet">No flow answered a request in this period.</EmptyState>
      ) : (
        <Table.Root size="2">
          <Table.Header>
            <Table.Row>
              <Table.ColumnHeaderCell>Flow</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Requests</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Avg</Table.ColumnHeaderCell>
              <Table.ColumnHeaderCell justify="end">Errors</Table.ColumnHeaderCell>
            </Table.Row>
          </Table.Header>
          <Table.Body>
            {stats.busiestFlows.map((f) => (
              <Table.Row key={f.flowId}>
                <Table.Cell><Link to={`/flows/${f.flowId}`}>{f.name}</Link></Table.Cell>
                <Table.Cell justify="end">{f.requests}</Table.Cell>
                <Table.Cell justify="end">{ms(f.avgMs)}</Table.Cell>
                <Table.Cell justify="end">{percent(f.errorRate)}</Table.Cell>
              </Table.Row>
            ))}
          </Table.Body>
        </Table.Root>
      )}
    </Card>
  )
}

const STATUS_PARTS = [
  { key: 'success', label: '2xx', color: 'var(--status-good)', name: 'Success' },
  { key: 'redirect', label: '3xx', color: 'var(--status-neutral)', name: 'Redirect' },
  { key: 'clientError', label: '4xx', color: 'var(--status-serious)', name: 'Client error' },
  { key: 'serverError', label: '5xx', color: 'var(--status-critical)', name: 'Server error' },
] as const

function StatusCard({ stats }: { stats: Stats }) {
  const total = stats.current.requests
  return (
    <Card size="3" className="viz-root">
      <Heading as="h2" size="3" mb="4">Request status codes</Heading>
      {total === 0 ? (
        <EmptyState compact title="Nothing yet">No requests in this period.</EmptyState>
      ) : (
        <>
          <Flex gap="2px" mb="3" style={{ height: 16 }} role="img" aria-label="Share of requests by status class">
            {STATUS_PARTS.filter((p) => stats.status[p.key] > 0).map((p) => (
              <div key={p.key} title={`${p.label}: ${stats.status[p.key]}`}
                style={{ flexGrow: stats.status[p.key], background: p.color, borderRadius: 4, minWidth: 4 }} />
            ))}
          </Flex>
          <Grid columns="2" gap="3">
            {STATUS_PARTS.map((p) => (
              <Flex key={p.key} gap="2" align="center">
                <span style={{ width: 10, height: 10, borderRadius: 2, background: p.color, flexShrink: 0 }} />
                <Badge variant="soft" color="gray">{p.label}</Badge>
                <Text size="2" weight="bold">{stats.status[p.key]}</Text>
                <Text size="1" color="gray">{p.name}, {percent(stats.status[p.key] / total)}</Text>
              </Flex>
            ))}
          </Grid>
        </>
      )}
    </Card>
  )
}
