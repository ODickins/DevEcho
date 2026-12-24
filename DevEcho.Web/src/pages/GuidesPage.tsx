import { useEffect, useMemo, useRef, useState } from 'react'
import { Link as RouterLink, Navigate, useNavigate, useParams } from 'react-router'
import Markdown, { type Components } from 'react-markdown'
import remarkGfm from 'remark-gfm'
import {
  Blockquote, Box, Button, Card, Code, Em, Flex, Heading, Link, Select, Separator, Strong, Table, Text, TextField,
} from '@radix-ui/themes'
import { ArrowLeftIcon, ArrowRightIcon, MagnifyingGlassIcon, ReaderIcon } from '@radix-ui/react-icons'
import { EmptyState, PageBody, PageHeader } from '../components/Page'
import { guides, GUIDE_GROUPS } from '../guides/guides'

// Markdown elements drawn with Radix Themes components.
const components: Components = {
  h1: ({ children }) => <Heading as="h1" size="7" mb="4" style={{ letterSpacing: '-0.02em' }}>{children}</Heading>,
  h2: ({ children }) => <Heading as="h2" size="5" mt="5" mb="2">{children}</Heading>,
  h3: ({ children }) => <Heading as="h3" size="3" mt="4" mb="2">{children}</Heading>,
  p: ({ children }) => <Text as="p" size="3" mb="3" style={{ lineHeight: 1.65 }}>{children}</Text>,
  a: ({ href, children }) => href?.startsWith('/guides/') || href?.startsWith('guides/')
    ? <Link asChild><RouterLink to={href.startsWith('/') ? href : `/${href}`}>{children}</RouterLink></Link>
    : <Link href={href} target="_blank" rel="noreferrer">{children}</Link>,
  strong: ({ children }) => <Strong>{children}</Strong>,
  em: ({ children }) => <Em>{children}</Em>,
  blockquote: ({ children }) => <Blockquote mb="3">{children}</Blockquote>,
  hr: () => <Separator size="4" my="4" />,
  ul: ({ children }) => <Box asChild mb="3" pl="5"><ul style={{ lineHeight: 1.65 }}>{children}</ul></Box>,
  // A code block between two steps splits the list, so the second part says which number it starts at.
  ol: ({ start, children }) => <Box asChild mb="3" pl="5"><ol start={start} style={{ lineHeight: 1.65 }}>{children}</ol></Box>,
  li: ({ children }) => <li><Text size="3">{children}</Text></li>,
  pre: ({ children }) => (
    <Box mb="4" px="4" py="3" style={{ background: 'var(--gray-2)', border: '1px solid var(--gray-a4)', borderRadius: 'var(--radius-3)', overflowX: 'auto' }}>
      {children}
    </Box>
  ),
  code: ({ className, children }) => className || String(children).includes('\n')
    ? <Code variant="ghost" size="2" style={{ whiteSpace: 'pre', display: 'block' }}>{children}</Code>
    : <Code>{children}</Code>,
  table: ({ children }) => <Table.Root variant="surface" size="1" mb="3">{children}</Table.Root>,
  thead: ({ children }) => <Table.Header>{children}</Table.Header>,
  tbody: ({ children }) => <Table.Body>{children}</Table.Body>,
  tr: ({ children }) => <Table.Row>{children}</Table.Row>,
  th: ({ children }) => <Table.ColumnHeaderCell>{children}</Table.ColumnHeaderCell>,
  td: ({ children }) => <Table.Cell>{children}</Table.Cell>,
}

/**
 * Highlights every match of the search in the open guide with the CSS Custom Highlight API,
 * so the Markdown DOM is never touched. Returns the match count; `current` is scrolled into view.
 */
function useSearchHighlights(container: React.RefObject<HTMLElement | null>, term: string, current: number, deps: unknown[]) {
  const [count, setCount] = useState(0)
  useEffect(() => {
    const highlights = (globalThis as { CSS?: { highlights?: Map<string, unknown> } }).CSS?.highlights
    const HighlightCtor = (globalThis as { Highlight?: new (...r: Range[]) => unknown }).Highlight
    const root = container.current
    highlights?.delete('guide-search')
    highlights?.delete('guide-search-current')
    if (!root || !term || !highlights || !HighlightCtor) {
      setCount(0)
      return
    }
    const ranges: Range[] = []
    const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT)
    for (let node = walker.nextNode(); node; node = walker.nextNode()) {
      const text = node.textContent?.toLowerCase() ?? ''
      for (let at = text.indexOf(term); at >= 0; at = text.indexOf(term, at + term.length)) {
        const range = document.createRange()
        range.setStart(node, at)
        range.setEnd(node, at + term.length)
        ranges.push(range)
      }
    }
    setCount(ranges.length)
    if (ranges.length === 0) return
    const active = ranges[((current % ranges.length) + ranges.length) % ranges.length]
    highlights.set('guide-search', new HighlightCtor(...ranges))
    highlights.set('guide-search-current', new HighlightCtor(active))
    active.startContainer.parentElement?.scrollIntoView({ block: 'center', behavior: 'smooth' })
    return () => {
      highlights.delete('guide-search')
      highlights.delete('guide-search-current')
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [term, current, ...deps])
  return count
}

export function GuidesPage() {
  const { slug } = useParams()
  const navigate = useNavigate()
  const [search, setSearch] = useState('')
  const term = search.trim().toLowerCase()
  const bodyRef = useRef<HTMLDivElement>(null)
  const [matchIndex, setMatchIndex] = useState(0)
  useEffect(() => setMatchIndex(0), [term, slug])
  const matchCount = useSearchHighlights(bodyRef, term, matchIndex, [slug])

  const visible = useMemo(() => guides.filter((g) =>
    !term || g.title.toLowerCase().includes(term) || g.body.toLowerCase().includes(term)), [term])

  if (guides.length === 0) {
    return (
      <PageBody>
        <PageHeader title="Guides" />
        <Card size="3">
          <EmptyState icon={<ReaderIcon />} title="No guides in this build">
            Guides are built from docs/guides when the web UI is published.
          </EmptyState>
        </Card>
      </PageBody>
    )
  }
  const index = guides.findIndex((g) => g.slug === slug)
  if (index < 0) return <Navigate to={`/guides/${guides[0].slug}`} replace />
  const guide = guides[index]
  const prev = guides[index - 1]
  const next = guides[index + 1]
  const groups = [...GUIDE_GROUPS, ...new Set(guides.map((g) => g.group).filter((g) => !(GUIDE_GROUPS as readonly string[]).includes(g)))]

  const search_box = (
    <Box>
      <TextField.Root placeholder="Search guides" value={search} aria-label="Search guides" onChange={(e) => setSearch(e.target.value)}
        onKeyDown={(e) => { if (e.key === 'Enter') setMatchIndex((i) => i + (e.shiftKey ? -1 : 1)) }}>
        <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
      </TextField.Root>
      {term && (
        <Text as="div" size="1" color="gray" mt="2">
          {matchCount === 0 ? 'No matches on this page.'
            : `${(((matchIndex % matchCount) + matchCount) % matchCount) + 1} of ${matchCount} on this page. Enter for the next one.`}
        </Text>
      )}
    </Box>
  )

  return (
    <PageBody>
      <div className="guides-layout">
        <aside className="guides-side" aria-label="Guides">
          <Text as="div" size="4" weight="bold" mb="3" style={{ letterSpacing: '-0.01em' }}>Guides</Text>
          {search_box}
          <Flex direction="column" gap="4" mt="4">
            {groups.map((group) => {
              const items = visible.filter((g) => g.group === group)
              if (items.length === 0) return null
              return (
                <Box key={group}>
                  <Text as="div" size="1" weight="medium" color="gray" mb="1" ml="2">{group}</Text>
                  <Flex direction="column" gap="1">
                    {items.map((g) => (
                      <Button key={g.slug} asChild variant={g.slug === guide.slug ? 'soft' : 'ghost'}
                        color={g.slug === guide.slug ? undefined : 'gray'} highContrast={g.slug !== guide.slug}
                        className="guide-nav-link" style={{ margin: 0 }}>
                        <RouterLink to={`/guides/${g.slug}`}>{g.title}</RouterLink>
                      </Button>
                    ))}
                  </Flex>
                </Box>
              )
            })}
            {visible.length === 0 && <Text size="2" color="gray" ml="2">No guide mentions “{search}”.</Text>}
          </Flex>
        </aside>

        {/* Phones and narrow tablets: a guide picker and search above the article instead of the side list. */}
        <Flex className="guides-top" direction="column" gap="3">
          <Select.Root value={guide.slug} onValueChange={(v) => navigate(`/guides/${v}`)}>
            <Select.Trigger aria-label="Choose a guide" style={{ width: '100%' }} />
            <Select.Content position="popper">
              {groups.map((group) => {
                const items = guides.filter((g) => g.group === group)
                if (items.length === 0) return null
                return (
                  <Select.Group key={group}>
                    <Select.Label>{group}</Select.Label>
                    {items.map((g) => <Select.Item key={g.slug} value={g.slug}>{g.title}</Select.Item>)}
                  </Select.Group>
                )
              })}
            </Select.Content>
          </Select.Root>
          {search_box}
        </Flex>

        <article className="guide-body" ref={bodyRef}>
          <Text as="div" size="2" color="gray" mb="3">Guides › {guide.group}</Text>
          <Markdown remarkPlugins={[remarkGfm]} components={components}>{guide.body}</Markdown>
          <Separator size="4" my="5" />
          <Flex justify="between" gap="3" mb="6" wrap="wrap">
            {prev ? (
              <Card asChild size="2" style={{ flex: '1 1 220px' }}>
                <RouterLink to={`/guides/${prev.slug}`}>
                  <Text as="div" size="1" color="gray"><ArrowLeftIcon /> Previous</Text>
                  <Text as="div" weight="medium">{prev.title}</Text>
                </RouterLink>
              </Card>
            ) : <Box style={{ flex: '1 1 220px' }} />}
            {next ? (
              <Card asChild size="2" style={{ flex: '1 1 220px', textAlign: 'right' }}>
                <RouterLink to={`/guides/${next.slug}`}>
                  <Text as="div" size="1" color="gray">Next <ArrowRightIcon /></Text>
                  <Text as="div" weight="medium">{next.title}</Text>
                </RouterLink>
              </Card>
            ) : <Box style={{ flex: '1 1 220px' }} />}
          </Flex>
        </article>
      </div>
    </PageBody>
  )
}
