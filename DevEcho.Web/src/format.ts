import type { BadgeProps } from '@radix-ui/themes'

type Color = NonNullable<BadgeProps['color']>

export function methodColor(method: string): Color {
  switch (method.toUpperCase()) {
    case 'GET': return 'blue'
    case 'POST': return 'green'
    case 'PUT': return 'orange'
    case 'PATCH': return 'amber'
    case 'QUERY': return 'cyan'
    case 'DELETE': return 'red'
    case 'ANY': return 'gray'
    default: return 'violet'
  }
}

export function statusColor(status: number): Color {
  if (status >= 500) return 'red'
  if (status >= 400) return 'orange'
  if (status >= 300) return 'blue'
  return 'green'
}

export function formatTime(iso: string): string {
  return new Date(iso).toLocaleString(undefined, {
    month: 'short', day: 'numeric', hour: '2-digit', minute: '2-digit', second: '2-digit',
  })
}

/** Turns a .NET TimeSpan string ("7.00:00:00", "01:00:00") into "7 days" / "1 hour". */
export function formatTimeSpan(value: string): string {
  const match = /^(?:(\d+)\.)?(\d{1,2}):(\d{2}):(\d{2})/.exec(value)
  if (!match) return value
  const [, d, h, m] = match
  const parts: string[] = []
  const days = Number(d ?? 0), hours = Number(h), minutes = Number(m)
  if (days) parts.push(`${days} day${days === 1 ? '' : 's'}`)
  if (hours) parts.push(`${hours} hour${hours === 1 ? '' : 's'}`)
  if (minutes) parts.push(`${minutes} min`)
  return parts.join(' ') || 'forever'
}

/** Pretty-prints JSON bodies; leaves anything else as it is. */
export function prettyBody(body: string | null): string {
  if (!body) return ''
  return prettyJson(body) ?? body
}

/**
 * Re-indents JSON text without parsing its values, so numbers come out exactly as sent:
 * JSON.parse would turn 12345678901234567890 into 12345678901234567000 and 1.10 into 1.1.
 * Returns null when the text isn't valid JSON.
 */
export function prettyJson(text: string, indent = 2): string | null {
  try {
    JSON.parse(text)
  } catch {
    return null
  }

  const out: string[] = []
  const pad = (depth: number) => '\n' + ' '.repeat(depth * indent)
  let depth = 0
  for (let i = 0; i < text.length; i++) {
    const c = text[i]
    if (c === '"') {
      // Copy the whole string, escapes included.
      let j = i + 1
      while (j < text.length && text[j] !== '"') j += text[j] === '\\' ? 2 : 1
      out.push(text.slice(i, j + 1))
      i = j
    } else if (c === '{' || c === '[') {
      // Keep empty objects and arrays on one line.
      let j = i + 1
      while (j < text.length && /\s/.test(text[j])) j++
      if (text[j] === (c === '{' ? '}' : ']')) {
        out.push(c === '{' ? '{}' : '[]')
        i = j
      } else {
        depth++
        out.push(c + pad(depth))
      }
    } else if (c === '}' || c === ']') {
      depth--
      out.push(pad(depth) + c)
    } else if (c === ',') {
      out.push(',' + pad(depth))
    } else if (c === ':') {
      out.push(': ')
    } else if (!/\s/.test(c)) {
      out.push(c)
    }
  }
  return out.join('')
}
