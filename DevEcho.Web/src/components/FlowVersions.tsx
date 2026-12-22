import { useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Badge, Box, Button, Callout, Dialog, DropdownMenu, Flex, IconButton, ScrollArea, Select, Text,
} from '@radix-ui/themes'
import { DotsHorizontalIcon, InfoCircledIcon, LayersIcon, ResetIcon, TrashIcon } from '@radix-ui/react-icons'
import { api, type Flow, type FlowChange, type FlowFieldChange, type FlowVersion } from '../api'
import { formatTime } from '../format'
import { DiffViewer } from './code/DiffViewer'
import { guessLanguage } from './code/CodeEditor'
import { templateLanguage } from './code/languages'
import { EmptyState, ErrorCallout, LoadingState } from './Page'

const NOW = 'now'
/** Each changed text gets its own editor, so a big change shows a part at a time. */
const CHANGES_SHOWN = 30

const REPLACED_BY: Record<FlowVersion['replacedBy'], string> = {
  edit: 'save', import: 'import', seed: 'seed file loaded', restore: 'restore',
}

const titleOf = (version: FlowVersion) => `Before the ${REPLACED_BY[version.replacedBy] ?? 'change'} at ${formatTime(version.replacedAt)}`

/** What the flow looked like before each change: see what changed since, and go back to it. */
export function FlowVersionsDialog({ flow, dirty, open, onOpenChange }: {
  flow: Flow
  /** The editor holds changes that aren't saved. */
  dirty: boolean
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Content maxWidth="1080px">
        <Dialog.Title>Earlier versions</Dialog.Title>
        <Versions flow={flow} dirty={dirty} />
        <Flex justify="end" mt="4">
          <Dialog.Close><Button variant="soft" color="gray">Close</Button></Dialog.Close>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

/** Mounted each time the dialog opens, so every open starts at the latest version. */
function Versions({ flow, dirty }: { flow: Flow; dirty: boolean }) {
  const queryClient = useQueryClient()
  const versions = useQuery({ queryKey: ['flow-versions', flow.id], queryFn: () => api.flowVersions(flow.id), staleTime: 0, refetchOnWindowFocus: false })
  const [picked, setPicked] = useState<string | null>(null)
  const [compareWith, setCompareWith] = useState(NOW)
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['flow-versions', flow.id] })

  const restore = useMutation({
    mutationFn: (id: string) => api.restoreFlowVersion(flow.id, id),
    // The editor starts again from the restored flow, which closes this dialog.
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['flows'] }),
    onError: refresh,
  })
  const remove = useMutation({
    mutationFn: async (id: string | null) => {
      if (id) await api.deleteFlowVersion(flow.id, id)
      else await api.deleteFlowVersions(flow.id)
    },
    onSettled: refresh,
  })

  const items = versions.data?.items ?? []
  const selected = items.find((v) => v.id === picked) ?? items[0]
  const other = items.find((v) => v.id === compareWith && v.id !== selected?.id)

  const limit = versions.data?.limit ?? 0
  const intro = (
    <Dialog.Description size="2" color="gray" mb="4">
      {versions.data && limit === 0
        ? 'Keeping versions is switched off (DevEcho__MaxFlowVersions is 0).'
        : `Each time this flow changes, we keep what it looked like before${limit ? `, up to the last ${limit} versions` : ''}.`}
    </Dialog.Description>
  )

  // An older list from an earlier open isn't shown: the version under the buttons mustn't change on its own.
  if (!versions.isFetchedAfterMount) return <>{intro}<LoadingState label="Loading versions…" /></>
  if (versions.isError) return <>{intro}<ErrorCallout>{versions.error.message}</ErrorCallout></>
  if (!selected) {
    return (
      <>
        {intro}
        <EmptyState compact icon={<LayersIcon />} title="No earlier versions yet">
          {limit === 0 ? 'Set it to a number above 0 to keep some.' : 'Change something in this flow and save it. What it looks like now will show up here.'}
        </EmptyState>
      </>
    )
  }

  return (
    <>
      {intro}
      <Box className="versions-grid">
        <ScrollArea type="auto" scrollbars="vertical" className="versions-list">
          <Flex direction="column" gap="1" pr="3" role="group" aria-label="Versions, newest first">
            {items.map((version) => (
              <button key={version.id} type="button" className="version-item" aria-pressed={version.id === selected.id}
                onClick={() => { setPicked(version.id); restore.reset() }}>
                <Text as="div" size="2" weight="medium">{titleOf(version)}</Text>
                <Text as="div" size="1" color="gray" mt="1" className="version-summary">Changed: {version.summary}</Text>
              </button>
            ))}
          </Flex>
        </ScrollArea>

        <Flex direction="column" gap="3" minWidth="0" minHeight="0">
          <Flex justify="between" align="center" gap="3" wrap="wrap">
            <Flex align="center" gap="2" wrap="wrap" minWidth="0">
              <Text size="2" color="gray">Compare it with</Text>
              <Select.Root value={other?.id ?? NOW} onValueChange={setCompareWith}>
                <Select.Trigger aria-label="Compare it with" />
                <Select.Content>
                  <Select.Item value={NOW}>The flow as it is now</Select.Item>
                  {items.filter((v) => v.id !== selected.id).map((v) => <Select.Item key={v.id} value={v.id}>{titleOf(v)}</Select.Item>)}
                </Select.Content>
              </Select.Root>
            </Flex>
            <Flex align="center" gap="4">
              <DropdownMenu.Root>
                <DropdownMenu.Trigger>
                  <IconButton variant="ghost" color="gray" aria-label="Delete versions" loading={remove.isPending}><DotsHorizontalIcon /></IconButton>
                </DropdownMenu.Trigger>
                <DropdownMenu.Content align="end">
                  <DropdownMenu.Item color="red" onSelect={() => remove.mutate(selected.id)}><TrashIcon /> Delete this version</DropdownMenu.Item>
                  <DropdownMenu.Sub>
                    <DropdownMenu.SubTrigger>Delete all versions</DropdownMenu.SubTrigger>
                    <DropdownMenu.SubContent>
                      <DropdownMenu.Item color="red" onSelect={() => remove.mutate(null)}>
                        <TrashIcon /> {items.length === 1 ? 'Delete it, for good' : `Delete all ${items.length}, for good`}
                      </DropdownMenu.Item>
                    </DropdownMenu.SubContent>
                  </DropdownMenu.Sub>
                </DropdownMenu.Content>
              </DropdownMenu.Root>
              <Button onClick={() => restore.mutate(selected.id)} loading={restore.isPending}><ResetIcon /> Restore this version</Button>
            </Flex>
          </Flex>

          {dirty && (
            <Callout.Root color="amber" size="1">
              <Callout.Icon><InfoCircledIcon /></Callout.Icon>
              <Callout.Text>You have changes you haven't saved. Restoring a version drops them. To keep them as a version, save first.</Callout.Text>
            </Callout.Root>
          )}
          {restore.isError && <ErrorCallout>We can't restore this version as it is: {restore.error.message}</ErrorCallout>}
          {remove.isError && <ErrorCallout>{remove.error.message}</ErrorCallout>}

          <ScrollArea type="auto" scrollbars="vertical" className="versions-changes">
            <Changes key={`${selected.id} ${other?.id}`} flow={flow} version={selected} other={other} />
          </ScrollArea>
          <Text as="p" size="1" color="gray">
            Restoring leaves the flow's group and its on/off switch as they are, and keeps the flow as it is now as a version, so you can undo it.
          </Text>
        </Flex>
      </Box>
    </>
  )
}

function Changes({ flow, version, other }: { flow: Flow; version: FlowVersion; other?: FlowVersion }) {
  const changes = useQuery({
    queryKey: ['flow-versions', flow.id, 'changes', version.id, other?.id ?? flow.updatedAt],
    queryFn: () => api.flowVersionChanges(flow.id, version.id, other?.id),
    staleTime: 0,
    retry: false,
  })
  const [shown, setShown] = useState(CHANGES_SHOWN)
  if (changes.isPending) return <LoadingState label="Comparing…" />
  if (changes.isError) return <ErrorCallout>{changes.error.message}</ErrorCallout>
  if (changes.data.length === 0) {
    return <EmptyState compact icon={<LayersIcon />} title="They're the same">Nothing differs between these two.</EmptyState>
  }
  const rest = changes.data.length - shown
  return (
    <Flex direction="column" gap="3" pr="3">
      <Text size="2" color="gray">
        From this version to {other ? <>the one before the {REPLACED_BY[other.replacedBy] ?? 'change'} at {formatTime(other.replacedAt)}</> : 'now'}:
      </Text>
      {changes.data.slice(0, shown).map((change, i) => <Change key={i} change={change} />)}
      {rest > 0 && <Button variant="soft" color="gray" onClick={() => setShown(shown + CHANGES_SHOWN)}>Show more ({rest} left)</Button>}
    </Flex>
  )
}

const KIND = { added: { label: 'Added', color: 'green' }, removed: { label: 'Removed', color: 'red' }, changed: { label: 'Changed', color: 'blue' } } as const

function Change({ change }: { change: FlowChange }) {
  const kind = KIND[change.kind]
  const title = change.branch === null ? 'Flow' : change.step === null ? change.branch : `${change.branch} › ${change.stepNumber}. ${change.step}`
  // Something added or removed lists what it had, without the settings that say nothing.
  const fields = change.kind === 'changed' ? change.fields
    : change.fields.filter((f) => (f.after || f.before) && !(f.label === 'Switch' && (f.after ?? f.before) === 'On') && !(f.label === 'Draft' && (f.after ?? f.before) === 'No')
      && f.label !== 'Name')
  return (
    <Box p="3" className="version-change">
      <Flex align="center" gap="2" wrap="wrap">
        <Badge color={kind.color} variant="soft">{kind.label}</Badge>
        <Text size="2" weight="medium" className="wrap-anywhere">{title}</Text>
      </Flex>
      {fields.map((field, i) => (
        <Box key={i} mt="3">
          <Text as="div" size="1" color="gray" mb="1">{field.label}</Text>
          {change.kind === 'changed' ? <Both field={field} /> : <Text as="div" size="2" className="version-value">{field.after ?? field.before}</Text>}
        </Box>
      ))}
    </Box>
  )
}

function Both({ field }: { field: FlowFieldChange }) {
  const { before, after } = field
  const note = field.hiddenChanged && <Text as="div" size="2" color="gray">A password here changed. We never show those.</Text>
  if (before === after) return note || null
  const long = (text: string | null) => !!text && (text.includes('\n') || text.length > 100)
  if (before && after && (long(before) || long(after))) {
    const language = field.format === 'json' ? 'json' : field.format === 'template' ? templateLanguage(undefined, after)
      : field.format === 'code' ? guessLanguage(after) : 'plaintext'
    return <>{note}<DiffViewer before={before} after={after} language={language} label={field.label} /></>
  }
  return (
    <>
      {note}
      <Side sign="−" what="Before" text={before} className="version-before" />
      <Side sign="+" what="After" text={after} className="version-after" />
    </>
  )
}

function Side({ sign, what, text, className }: { sign: string; what: string; text: string | null; className: string }) {
  return (
    <Flex gap="2" className={`version-side ${className}`}>
      <Text size="2" color="gray" aria-label={`${what}:`}>{sign}</Text>
      {text ? <Text as="div" size="2" className="version-value">{text}</Text>
        : <Text size="2" color="gray">{text === null ? 'Default' : 'Not set'}</Text>}
    </Flex>
  )
}
