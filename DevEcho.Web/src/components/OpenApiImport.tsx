import { useEffect, useMemo, useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Box, Button, Callout, Checkbox, Dialog, Flex, ScrollArea, SegmentedControl, Switch, Text, TextField } from '@radix-ui/themes'
import { ExclamationTriangleIcon, MagnifyingGlassIcon, UploadIcon } from '@radix-ui/react-icons'
import { api, type ImportConflict, type OpenApiEndpoint, type OpenApiSpec } from '../api'
import { buildTree, type EndpointGroup, type TreeKind } from '../endpointTree'
import { checkedState, EndpointTree } from './EndpointTree'
import { GroupField, MAX_GROUP_NAME } from './GroupField'
import { ConflictPicker, ImportSummary } from './ImportParts'

export interface SpecFile {
  name: string
  text: string
}

/** While there are few enough endpoints to take in at once, folders start open and everything starts ticked. */
const OPEN_UP_TO = 40

/** Read an OpenAPI spec, pick endpoints from a tree, and get a flow with fake answers for each. */
export function OpenApiImport({ initial }: { initial: SpecFile | null }) {
  const input = useRef<HTMLInputElement>(null)
  const [url, setUrl] = useState('')
  const [source, setSource] = useState('')

  const read = useMutation({
    mutationFn: async (from: { name: string; text?: string; url?: string }) => {
      const spec = await api.readOpenApi({ text: from.text, url: from.url })
      return { spec, text: spec.text ?? from.text ?? '' }
    },
    onMutate: (from) => setSource(from.name),
  })

  const readFile = async (file: File | undefined) => {
    if (file) read.mutate({ name: file.name, text: await file.text() })
  }
  const readUrl = () => {
    if (url.trim()) read.mutate({ name: url.trim(), url: url.trim() })
  }

  // A spec handed over by the flows file tab is read straight away.
  const { mutate } = read
  useEffect(() => { if (initial) mutate(initial) }, [initial, mutate])

  return (
    <>
      <Dialog.Description size="2" mb="4">
        Pick an OpenAPI or Swagger spec, as JSON or YAML. We make a flow for each endpoint you choose, which answers with fake data in the shape the spec describes.
      </Dialog.Description>

      <input ref={input} type="file" accept=".json,.yaml,.yml,application/json,application/yaml" hidden
        onChange={(e) => { void readFile(e.target.files?.[0]); e.target.value = '' }} />
      <Flex gap="3" align="center" wrap="wrap">
        <Button variant="surface" onClick={() => input.current?.click()}><UploadIcon /> Choose file</Button>
        <Text size="2" color="gray">or</Text>
        <Box flexGrow="1" minWidth="200px">
          <TextField.Root placeholder="https://example.com/openapi.json" value={url} aria-label="Address of the spec" inputMode="url"
            onChange={(e) => setUrl(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') readUrl() }} />
        </Box>
        <Button variant="soft" disabled={!url.trim()} loading={read.isPending} onClick={readUrl}>Read</Button>
      </Flex>

      {read.isError && (
        <Callout.Root color="red" size="1" mt="4">
          <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
          <Callout.Text>{read.error.message}</Callout.Text>
        </Callout.Root>
      )}

      {read.data
        ? <EndpointPicker key={read.submittedAt} source={source} spec={read.data.spec} text={read.data.text} />
        : <Flex mt="4" justify="end"><Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close></Flex>}
    </>
  )
}

/** The same key the server uses to tell whether two flows share a route. */
const routeKey = (method: string, path: string) => `${method.toUpperCase()} ${path.replace(/\/+$/, '').toLowerCase()}`

const normalizePrefix = (prefix: string) => {
  const trimmed = prefix.trim().replace(/^\/+|\/+$/g, '')
  return trimmed ? `/${trimmed}` : ''
}

const keysOf = (groups: EndpointGroup[]): string[] => groups.flatMap((g) => [g.key, ...keysOf(g.groups)])

function EndpointPicker({ source, spec, text }: { source: string; spec: OpenApiSpec; text: string }) {
  const queryClient = useQueryClient()
  const { endpoints } = spec
  const [kind, setKind] = useState<TreeKind>(() => (endpoints.some((e) => e.tag) ? 'tag' : 'path'))
  const [search, setSearch] = useState('')
  const [selected, setSelected] = useState(() => new Set(endpoints.length > OPEN_UP_TO ? [] : endpoints.map((e) => e.id)))
  const [open, setOpen] = useState(() => new Set(
    endpoints.length > OPEN_UP_TO ? [] : [...keysOf(buildTree(endpoints, 'tag')), ...keysOf(buildTree(endpoints, 'path'))]))
  const [prefix, setPrefix] = useState(spec.basePath)
  const [group, setGroup] = useState<string | null>(() => spec.title.replace(/[\s\p{Cc}]+/gu, ' ').trim().slice(0, MAX_GROUP_NAME))
  const [useExamples, setUseExamples] = useState(false)
  const [checkAnswers, setCheckAnswers] = useState(false)
  const [conflict, setConflict] = useState<ImportConflict>('skip')

  const term = search.trim().toLowerCase()
  const matches = useMemo(
    () => (term ? endpoints.filter((e) => [e.id, e.path, e.name, e.tag ?? ''].some((v) => v.toLowerCase().includes(term))) : endpoints),
    [endpoints, term])
  const groups = useMemo(() => buildTree(matches, kind), [matches, kind])

  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })
  const routes = useMemo(() => new Set((flows.data ?? []).map((f) => routeKey(f.method, f.pathTemplate))), [flows.data])
  const taken = (e: OpenApiEndpoint) => routes.has(routeKey(e.method, normalizePrefix(prefix) + e.path))
  const picked = endpoints.filter((e) => selected.has(e.id))
  const clashes = picked.filter(taken).length

  const run = useMutation({
    mutationFn: () => api.importOpenApi({ text, endpoints: [...selected], pathPrefix: prefix, useExamples, checkAnswers, onConflict: conflict, group: group ?? '' }),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['flows'] }),
  })

  const select = (list: OpenApiEndpoint[], on: boolean) => setSelected((old) => {
    const next = new Set(old)
    for (const { id } of list) {
      if (on) next.add(id)
      else next.delete(id)
    }
    return next
  })
  const toggleOpen = (key: string, on: boolean) => setOpen((old) => {
    const next = new Set(old)
    if (on) next.add(key)
    else next.delete(key)
    return next
  })

  if (run.data) {
    return (
      <>
        <ImportSummary result={run.data} />
        <Flex mt="4" justify="end"><Dialog.Close><Button>Done</Button></Dialog.Close></Flex>
      </>
    )
  }

  const allChecked = checkedState(matches, selected)
  // While searching, everything that matches is in view.
  const isOpen = (key: string) => (term ? matches.length <= OPEN_UP_TO || open.has(key) : open.has(key))
  const count = picked.length

  return (
    <Flex direction="column" gap="4" mt="4">
      <Box>
        <Text as="div" size="3" weight="medium">{spec.title} <Text color="gray" weight="regular">{spec.version}</Text></Text>
        <Text as="div" size="1" color="gray" className="endpoint-source">{spec.format}, {endpoints.length} endpoint{endpoints.length === 1 ? '' : 's'}, from {source}</Text>
      </Box>

      {spec.warnings.length > 0 && (
        <Callout.Root color="amber" size="1">
          <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
          <Callout.Text>
            We read the spec, but it has {spec.warnings.length === 1 ? 'a problem' : `${spec.warnings.length} problems`}: {spec.warnings.slice(0, 2).join(' ')}
            {spec.warnings.length > 2 && ` And ${spec.warnings.length - 2} more.`}
          </Callout.Text>
        </Callout.Root>
      )}

      <Flex gap="3" align="center" wrap="wrap">
        <Box flexGrow="1" minWidth="200px">
          <TextField.Root placeholder="Search endpoints" value={search} aria-label="Search endpoints" onChange={(e) => setSearch(e.target.value)}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>
        </Box>
        <SegmentedControl.Root value={kind} onValueChange={(v) => setKind(v as TreeKind)} aria-label="Group endpoints">
          <SegmentedControl.Item value="tag">By tag</SegmentedControl.Item>
          <SegmentedControl.Item value="path">By path</SegmentedControl.Item>
        </SegmentedControl.Root>
      </Flex>

      <Box className="endpoint-tree">
        <Text as="label" size="2" weight="medium" className="endpoint-row endpoint-all">
          <Checkbox checked={allChecked} disabled={matches.length === 0} onCheckedChange={() => select(matches, allChecked !== true)} />
          {term ? `All ${matches.length} that match` : `All ${endpoints.length} endpoints`}
          <Text size="1" color="gray" ml="auto">{count} selected</Text>
        </Text>
        <ScrollArea type="auto" scrollbars="vertical" className="endpoint-scroll">
          <Box p="2" pr="4">
            {matches.length === 0
              ? <Text as="div" size="2" color="gray" m="2">Nothing matches “{search}”.</Text>
              : <EndpointTree groups={groups} selected={selected} onSelect={select} isOpen={isOpen} onOpenChange={toggleOpen} taken={taken} />}
          </Box>
        </ScrollArea>
      </Box>

      <Flex gap="4" direction={{ initial: 'column', sm: 'row' }}>
        <Box flexGrow="1" flexBasis="0">
          <Text as="label" size="2" weight="medium" htmlFor="openapi-prefix">Path prefix</Text>
          <TextField.Root id="openapi-prefix" mt="1" placeholder="/api" value={prefix} onChange={(e) => setPrefix(e.target.value)} />
          <Text as="div" size="1" color="gray" mt="1">Goes in front of every path. We start with the one in the spec's server address.</Text>
        </Box>
        <Box flexGrow="1" flexBasis="0" minWidth="0">
          <Text as="label" size="2" weight="medium" htmlFor="openapi-group">Group</Text>
          <Box mt="1"><GroupField id="openapi-group" value={group} onChange={setGroup} /></Box>
          <Text as="div" size="1" color="gray" mt="1">
            {clashes > 0 && conflict === 'replace'
              ? 'For new flows. The ones you replace stay in the group they’re in.'
              : 'Keeps these flows together, to switch on, off or export as one.'}
          </Text>
        </Box>
        <Box flexGrow="1" flexBasis="0">
          <Text as="label" size="2" weight="medium" htmlFor="openapi-examples">Use the spec's examples</Text>
          <Flex align="center" height="32px" mt="1">
            <Switch id="openapi-examples" checked={useExamples} onCheckedChange={setUseExamples} />
          </Flex>
          <Text as="div" size="1" color="gray" mt="1">
            {useExamples ? 'Answers are the same every time, where the spec has an example.' : 'Off: every answer has new fake data.'}
          </Text>
        </Box>
        <Box flexGrow="1" flexBasis="0">
          <Text as="label" size="2" weight="medium" htmlFor="openapi-check">Check answers against the spec</Text>
          <Flex align="center" height="32px" mt="1">
            <Switch id="openapi-check" checked={checkAnswers} onCheckedChange={setCheckAnswers} />
          </Flex>
          <Text as="div" size="1" color="gray" mt="1">
            {checkAnswers ? 'History flags any answer that stops matching the spec, for example after you edit a flow.' : 'Off: we don\'t notice when an edited flow stops matching the spec.'}
          </Text>
        </Box>
      </Flex>

      {clashes > 0 && <ConflictPicker value={conflict} onChange={setConflict} />}
      {run.isError && <Callout.Root color="red" size="1"><Callout.Text>{run.error.message}</Callout.Text></Callout.Root>}

      <Flex gap="3" align="center" justify="between" wrap="wrap">
        <Text size="1" color="gray">Every answer waits 80 ms, give or take 25%, so it feels real.</Text>
        <Flex gap="3" ml="auto">
          <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Button disabled={count === 0 || group === null} loading={run.isPending} onClick={() => run.mutate()}>
            Import {count === 0 ? '' : `${count} `}flow{count === 1 ? '' : 's'}
          </Button>
        </Flex>
      </Flex>
    </Flex>
  )
}
