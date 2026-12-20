import { useState } from 'react'
import { Box, Card, Flex, Heading, ScrollArea, Switch, Table, Text } from '@radix-ui/themes'
import { ArrowDownIcon, ArrowUpIcon } from '@radix-ui/react-icons'
import { LineChart, type Point } from './LineChart'
import type { StatsRange } from '../api'

/** Shared pieces of the Dashboard: number formats, stat tiles, chart cards and section headings. */

export const RANGE_LABEL: Record<StatsRange, string> = { '1h': 'last hour', '24h': 'last 24 hours', '7d': 'last 7 days' }

export function ms(value: number): string {
  if (value >= 1000) return `${(value / 1000).toFixed(value >= 10_000 ? 0 : 1)} s`
  return `${value >= 100 ? value.toFixed(0) : value.toFixed(1)} ms`
}

export function percent(value: number): string {
  return `${(value * 100).toFixed(value > 0 && value < 0.1 ? 1 : 0)}%`
}

export function count(value: number): string {
  return value >= 10_000 ? `${(value / 1000).toFixed(0)}k` : Number.isInteger(value) ? String(value) : value.toFixed(1)
}

export function bytes(value: number): string {
  const units = ['B', 'KB', 'MB', 'GB', 'TB']
  let v = value
  let u = 0
  while (v >= 1024 && u < units.length - 1) { v /= 1024; u++ }
  return `${u === 0 || v >= 100 ? v.toFixed(0) : v.toFixed(1)} ${units[u]}`
}

/** Time labels for a chart: hours and minutes, plus the weekday on the 7 day range. */
export function timeFormatFor(range: string) {
  return (time: Date) => range === '7d'
    ? time.toLocaleString(undefined, { weekday: 'short', hour: '2-digit', minute: '2-digit' })
    : time.toLocaleTimeString(undefined, { hour: '2-digit', minute: '2-digit' })
}

/** "5 min" or "2 h", for chart subtitles. */
export function perBucket(bucketMinutes: number): string {
  return bucketMinutes >= 60 ? `${bucketMinutes / 60} h` : `${bucketMinutes} min`
}

export interface Change {
  delta: number
  /** Show as percentage points rather than relative %. */
  points?: boolean
}

export function change(now: number, before: number): Change | null {
  if (before === 0) return null
  return { delta: (now - before) / before }
}

export function Tile({ label, value, change, lowerIsBetter, hint }: {
  label: string
  value: string
  change?: Change | null
  lowerIsBetter?: boolean
  hint?: string
}) {
  const flat = !change || Math.abs(change.delta) < 0.005
  const better = change && (lowerIsBetter ? change.delta < 0 : change.delta > 0)
  return (
    <Card size="3">
      <Text as="div" size="2" color="gray" mb="2">{label}</Text>
      <Text as="div" size="7" weight="bold" style={{ letterSpacing: '-0.02em', fontVariantNumeric: 'tabular-nums' }}>{value}</Text>
      <Text as="div" size="1" color="gray" mt="2">
        {hint ?? (change === undefined ? '' : change === null ? 'No data for the previous period' : flat ? 'Same as the previous period' : (
          <Flex as="span" gap="1" align="center">
            <Text color={better ? 'green' : 'red'}>
              {change.delta > 0 ? <ArrowUpIcon /> : <ArrowDownIcon />}
            </Text>
            <Text color={better ? 'green' : 'red'}>
              {change.points
                ? `${(Math.abs(change.delta) * 100).toFixed(1)} pts`
                : `${(Math.abs(change.delta) * 100).toFixed(0)}%`}
            </Text>
            <span>vs previous period</span>
          </Flex>
        ))}
      </Text>
    </Card>
  )
}

export function ChartCard({ title, subtitle, points, formatValue, formatTime, label, columnLabel }: {
  title: string
  subtitle: string
  points: Point[]
  formatValue: (v: number) => string
  formatTime: (t: Date) => string
  label: string
  columnLabel: string
}) {
  const [table, setTable] = useState(false)
  return (
    <Card size="3">
      <Flex justify="between" align="start" mb="4" gap="3">
        <Box>
          <Heading as="h2" size="3">{title}</Heading>
          <Text as="p" size="1" color="gray" mt="1">{subtitle}</Text>
        </Box>
        <Text as="label" size="1" color="gray">
          <Flex gap="2" align="center"><Switch size="1" checked={table} onCheckedChange={setTable} /> Show as table</Flex>
        </Text>
      </Flex>
      {table ? (
        <ScrollArea type="auto" scrollbars="vertical" style={{ height: 220 }}>
          <Table.Root size="1">
            <Table.Header>
              <Table.Row>
                <Table.ColumnHeaderCell>From</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell justify="end">{columnLabel}</Table.ColumnHeaderCell>
              </Table.Row>
            </Table.Header>
            <Table.Body>
              {points.map((p) => (
                <Table.Row key={p.time.toISOString()}>
                  <Table.Cell>{formatTime(p.time)}</Table.Cell>
                  <Table.Cell justify="end">{p.value === null ? '–' : formatValue(p.value)}</Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Root>
        </ScrollArea>
      ) : (
        <LineChart points={points} formatValue={formatValue} formatTime={formatTime} label={label} />
      )}
    </Card>
  )
}
