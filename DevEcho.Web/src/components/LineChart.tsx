import { useEffect, useMemo, useRef, useState } from 'react'
import { Box, Flex, Text } from '@radix-ui/themes'

export interface Point {
  time: Date
  value: number | null
}

interface Props {
  points: Point[]
  formatValue: (value: number) => string
  formatTime: (time: Date) => string
  label: string
  height?: number
}

const PAD = { top: 12, right: 16, bottom: 28, left: 52 }

/** Nice round tick step for a 0..max axis with about four ticks. */
function niceMax(max: number): { top: number; step: number } {
  if (max <= 0) return { top: 1, step: 0.25 }
  const raw = max / 4
  const power = 10 ** Math.floor(Math.log10(raw))
  const step = [1, 2, 2.5, 5, 10].map((m) => m * power).find((s) => s >= raw) ?? raw
  return { top: step * Math.ceil(max / step), step }
}

/** One-series line chart: 2px line, recessive grid, crosshair with a tooltip that snaps to the nearest bucket. */
export function LineChart({ points, formatValue, formatTime, label, height = 220 }: Props) {
  const host = useRef<HTMLDivElement>(null)
  const [width, setWidth] = useState(600)
  const [hover, setHover] = useState<number | null>(null)

  useEffect(() => {
    if (!host.current) return
    const observer = new ResizeObserver(([entry]) => setWidth(Math.max(240, entry.contentRect.width)))
    observer.observe(host.current)
    return () => observer.disconnect()
  }, [])

  const max = Math.max(0, ...points.map((p) => p.value ?? 0))
  const { top, step } = niceMax(max)
  const plotW = width - PAD.left - PAD.right
  const plotH = height - PAD.top - PAD.bottom
  const x = (i: number) => PAD.left + (points.length <= 1 ? 0 : (i / (points.length - 1)) * plotW)
  const y = (v: number) => PAD.top + plotH - (v / top) * plotH

  // Break the line where a bucket has no value (e.g. no requests, so no average).
  const path = useMemo(() => {
    let d = ''
    let pen = false
    points.forEach((p, i) => {
      if (p.value === null) { pen = false; return }
      d += `${pen ? 'L' : 'M'}${x(i).toFixed(1)},${y(p.value).toFixed(1)}`
      pen = true
    })
    return d
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [points, width, top])

  // A bucket with no neighbours to join gives no line, so it gets a dot instead.
  const isolated = points
    .map((p, i) => ({ p, i }))
    .filter(({ p, i }) => p.value !== null && (points[i - 1]?.value ?? null) === null && (points[i + 1]?.value ?? null) === null)

  const ticks = Array.from({ length: Math.round(top / step) + 1 }, (_, i) => i * step)
  const xTickEvery = Math.max(1, Math.ceil(points.length / Math.max(2, Math.floor(plotW / 110))))

  const onMove = (e: React.PointerEvent<SVGRectElement>) => {
    const rect = e.currentTarget.getBoundingClientRect()
    const ratio = (e.clientX - rect.left) / rect.width
    setHover(Math.max(0, Math.min(points.length - 1, Math.round(ratio * (points.length - 1)))))
  }

  const hovered = hover !== null ? points[hover] : null
  const tipLeft = hover !== null ? Math.min(Math.max(x(hover) + 12, 0), width - 170) : 0

  return (
    <Box ref={host} position="relative" className="viz-root">
      <svg width={width} height={height} role="img" aria-label={label} style={{ display: 'block' }}>
        {ticks.map((t) => (
          <g key={t}>
            <line x1={PAD.left} x2={width - PAD.right} y1={y(t)} y2={y(t)} stroke="var(--viz-grid)" strokeWidth={1} />
            <text x={PAD.left - 8} y={y(t)} dy="0.32em" textAnchor="end" fontSize={11} fill="var(--gray-11)">
              {formatValue(t)}
            </text>
          </g>
        ))}
        {points.map((p, i) => i % xTickEvery === 0 && (
          <text key={i} x={x(i)} y={height - 8} textAnchor="middle" fontSize={11} fill="var(--gray-11)">
            {formatTime(p.time)}
          </text>
        ))}
        <path d={path} fill="none" stroke="var(--series-1)" strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />
        {isolated.map(({ p, i }) => (
          <circle key={i} cx={x(i)} cy={y(p.value!)} r={3} fill="var(--series-1)" />
        ))}
        {hovered && (
          <>
            <line x1={x(hover!)} x2={x(hover!)} y1={PAD.top} y2={PAD.top + plotH} stroke="var(--gray-8)" strokeWidth={1} />
            {hovered.value !== null && (
              <circle cx={x(hover!)} cy={y(hovered.value)} r={4} fill="var(--series-1)" stroke="var(--color-panel-solid)" strokeWidth={2} />
            )}
          </>
        )}
        <rect x={PAD.left} y={PAD.top} width={plotW} height={plotH} fill="transparent"
          onPointerMove={onMove} onPointerLeave={() => setHover(null)} />
      </svg>
      {hovered && (
        <Box position="absolute" top="0" p="2" style={{
          left: tipLeft, pointerEvents: 'none', background: 'var(--color-panel-solid)',
          border: '1px solid var(--gray-a6)', borderRadius: 'var(--radius-2)', boxShadow: 'var(--shadow-3)', minWidth: 150,
        }}>
          <Text as="div" size="1" color="gray">{formatTime(hovered.time)}</Text>
          <Flex gap="2" align="center">
            <span style={{ width: 12, height: 2, background: 'var(--series-1)', display: 'inline-block' }} />
            <Text size="2" weight="bold">{hovered.value === null ? 'No data' : formatValue(hovered.value)}</Text>
            <Text size="1" color="gray">{label}</Text>
          </Flex>
        </Box>
      )}
    </Box>
  )
}
