// The user manual: Markdown files in /docs/guides at the repository root, bundled into the UI at build time.
// Each file starts with front matter:
//   ---
//   title: Your first flow
//   group: Getting started
//   ---
// Files are ordered by name (01-..., 02-...) inside their group.

const files = import.meta.glob('../../../docs/guides/*.md', { query: '?raw', import: 'default', eager: true }) as Record<string, string>

export const GUIDE_GROUPS = ['Getting started', 'Flows', 'Processors', 'Usage examples', 'Troubleshooting'] as const

export interface Guide {
  slug: string
  title: string
  group: string
  body: string
}

function parse(path: string, raw: string): Guide {
  const fileName = path.split('/').pop()!.replace(/\.md$/, '')
  const slug = fileName.replace(/^\d+-/, '')
  const meta: Record<string, string> = {}
  let body = raw.replace(/\r\n/g, '\n')
  const match = /^---\n([\s\S]*?)\n---\n?/.exec(body)
  if (match) {
    for (const line of match[1].split('\n')) {
      const i = line.indexOf(':')
      if (i > 0) meta[line.slice(0, i).trim()] = line.slice(i + 1).trim()
    }
    body = body.slice(match[0].length)
  }
  return { slug, title: meta.title ?? slug, group: meta.group ?? 'Getting started', body }
}

const groupIndex = (group: string) => {
  const i = (GUIDE_GROUPS as readonly string[]).indexOf(group)
  return i < 0 ? GUIDE_GROUPS.length : i
}

/** Every guide, in reading order: by group, then by file name. */
export const guides: Guide[] = Object.entries(files)
  .sort(([a], [b]) => a.localeCompare(b))
  .map(([path, raw]) => parse(path, raw))
  .sort((a, b) => groupIndex(a.group) - groupIndex(b.group))
