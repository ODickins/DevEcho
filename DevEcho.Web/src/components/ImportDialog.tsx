import { useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Box, Button, Callout, Dialog, Flex, Tabs, Text } from '@radix-ui/themes'
import { UploadIcon } from '@radix-ui/react-icons'
import { api, sameGroupName, type ImportConflict } from '../api'
import { GroupField } from './GroupField'
import { ConflictPicker, ImportSummary } from './ImportParts'
import { OpenApiImport, type SpecFile } from './OpenApiImport'

/** Import flows: from a file made by Export (or a seed file), or made up from an OpenAPI spec. */
export function ImportFlowsDialog() {
  const [open, setOpen] = useState(false)
  const [tab, setTab] = useState('file')
  // A spec picked on the flows file tab: it moves over to the tab that can read it.
  const [spec, setSpec] = useState<SpecFile | null>(null)

  const change = (next: boolean) => {
    setOpen(next)
    if (!next) {
      setTab('file')
      setSpec(null)
    }
  }

  return (
    <Dialog.Root open={open} onOpenChange={change}>
      <Dialog.Trigger>
        <Button size="3" variant="soft" color="gray"><UploadIcon /> Import</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth={tab === 'openapi' ? '860px' : '560px'}>
        <Dialog.Title>Import flows</Dialog.Title>
        <Tabs.Root value={tab} onValueChange={(value) => { setTab(value); setSpec(null) }}>
          <Tabs.List>
            <Tabs.Trigger value="file">Flows file</Tabs.Trigger>
            <Tabs.Trigger value="openapi">OpenAPI spec</Tabs.Trigger>
          </Tabs.List>
          <Box pt="4">
            <Tabs.Content value="file">
              <FlowsFileImport onSpec={(file) => { setSpec(file); setTab('openapi') }} />
            </Tabs.Content>
            <Tabs.Content value="openapi">
              <OpenApiImport initial={spec} />
            </Tabs.Content>
          </Box>
        </Tabs.Root>
      </Dialog.Content>
    </Dialog.Root>
  )
}

function isSpec(value: unknown): boolean {
  return typeof value === 'object' && value !== null && ('openapi' in value || 'swagger' in value)
}

function FlowsFileImport({ onSpec }: { onSpec: (file: SpecFile) => void }) {
  const queryClient = useQueryClient()
  const input = useRef<HTMLInputElement>(null)
  const [file, setFile] = useState<{ name: string; flows: unknown[] } | null>(null)
  const [readError, setReadError] = useState<string | null>(null)
  const [conflict, setConflict] = useState<ImportConflict>('skip')
  // undefined goes by the file, '' is no group.
  const [group, setGroup] = useState<string | null | undefined>(undefined)
  const groups = useQuery({ queryKey: ['flows', 'groups'], queryFn: api.flowGroups })
  // Nothing can clash in a group that isn't there yet, so there's nothing to ask and all of the file goes in.
  const newGroup = group === null || (!!group && groups.isSuccess && !groups.data.some((g) => sameGroupName(g.name, group)))

  const run = useMutation({
    mutationFn: () => api.importFlows(file!.flows, newGroup ? 'keep' : conflict, group ?? undefined),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['flows'] }),
  })

  const pick = async (picked: File | undefined) => {
    setFile(null)
    setReadError(null)
    run.reset()
    if (!picked) return
    try {
      const text = await picked.text()
      const parsed: unknown = JSON.parse(text)
      if (isSpec(parsed)) onSpec({ name: picked.name, text })
      else setFile({ name: picked.name, flows: Array.isArray(parsed) ? parsed : [parsed] })
    } catch {
      setReadError(`${picked.name} isn't JSON. Pick a file made by Export.`)
    }
  }

  return (
    <>
      <Dialog.Description size="2" mb="4">
        Pick a file made by Export. It's the same format as the seed file, so this is also a quick way to try one out.
      </Dialog.Description>

      <input ref={input} type="file" accept=".json,application/json" hidden
        onChange={(e) => { void pick(e.target.files?.[0]); e.target.value = '' }} />
      <Flex gap="3" align="center" mb="4" wrap="wrap">
        <Button variant="surface" onClick={() => input.current?.click()}><UploadIcon /> Choose file</Button>
        {file && <Text size="2" color="gray">{file.name}: {file.flows.length} flow{file.flows.length === 1 ? '' : 's'}</Text>}
      </Flex>
      {readError && <Callout.Root color="red" size="1" mb="4"><Callout.Text>{readError}</Callout.Text></Callout.Root>}

      {/* Once it's done, the choices are history: the group is there now, so they would read wrong. */}
      {!run.data && (
        <>
          <Box mb="4">
            <Text as="label" size="2" weight="medium" htmlFor="import-group">Group</Text>
            <Box mt="1"><GroupField<undefined> id="import-group" value={group} onChange={setGroup} keepLabel="Keep the groups in the file" /></Box>
            <Text as="div" size="1" color="gray" mt="1">
              {group === undefined
                ? 'Or pick one to put every flow in it, for example to make a second copy.'
                : newGroup
                  ? 'Every flow in the file goes in this new group. The flows you have are left alone.'
                  : group === ''
                    ? 'Every flow in the file goes in no group. Flows in your groups are left alone.'
                    : 'Every flow in the file goes in this group. Flows outside it are left alone.'}
            </Text>
          </Box>

          {!newGroup && (
            <ConflictPicker value={conflict} onChange={setConflict}
              title={group === undefined ? undefined : `When a flow ${group ? 'in this group' : 'in no group'} has the same method and path`} />
          )}
        </>
      )}

      {run.isError && <Callout.Root color="red" size="1" mt="4"><Callout.Text>{run.error.message}</Callout.Text></Callout.Root>}
      {run.data && <ImportSummary result={run.data} />}

      <Flex gap="3" mt="4" justify="end">
        <Dialog.Close><Button variant="soft" color="gray">{run.data ? 'Close' : 'Cancel'}</Button></Dialog.Close>
        {!run.data && <Button disabled={!file || group === null} loading={run.isPending} onClick={() => run.mutate()}>Import</Button>}
      </Flex>
    </>
  )
}
