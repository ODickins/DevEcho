import { useRef, useState } from 'react'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Badge, Box, Button, Callout, Code, Dialog, Flex, IconButton, RadioCards, ScrollArea, Text } from '@radix-ui/themes'
import { CheckCircledIcon, Cross2Icon, DownloadIcon, ExclamationTriangleIcon, TrashIcon, UploadIcon } from '@radix-ui/react-icons'
import { api, type Flow, type FlowImportResult, type ImportConflict } from '../api'
import { methodColor } from '../format'

/** Hands text to the browser as a file download. */
export function saveFile(text: string, fileName: string) {
  const url = URL.createObjectURL(new Blob([text], { type: 'application/json' }))
  const link = document.createElement('a')
  link.href = url
  link.download = fileName
  document.body.appendChild(link)
  link.click()
  link.remove()
  setTimeout(() => URL.revokeObjectURL(url), 1000)
}

/** The bar over the table while selecting: count, select all, export, delete, and always a way out. */
export function SelectionBar({ count, matching, allMatchingSelected, onSelectAll, onClear, onExport, exporting, onDelete, onDone }: {
  count: number
  matching: number
  allMatchingSelected: boolean
  onSelectAll: () => void
  onClear: () => void
  onExport: () => void
  exporting: boolean
  onDelete: () => void
  onDone: () => void
}) {
  return (
    <Box className="selection-bar" role="toolbar" aria-label="Selected flows">
      <Flex gap="3" align="center" justify="between" wrap="wrap">
        <Flex gap="3" align="center" wrap="wrap">
          <Text size="2" weight="medium">{count === 0 ? 'Tap flows to select them' : `${count} selected`}</Text>
          {!allMatchingSelected && matching > 0 && (
            <Button variant="ghost" size="2" onClick={onSelectAll}>Select all {matching}</Button>
          )}
          {count > 0 && <Button variant="ghost" size="2" color="gray" onClick={onClear}>Deselect all</Button>}
        </Flex>
        <Flex gap="2" align="center" wrap="wrap">
          <Button variant="soft" disabled={count === 0} loading={exporting} onClick={onExport}>
            <DownloadIcon /> Export selected
          </Button>
          <Button variant="soft" color="red" disabled={count === 0} onClick={onDelete}>
            <TrashIcon /> Delete selected
          </Button>
          <IconButton variant="ghost" color="gray" aria-label="Leave select mode" onClick={onDone}><Cross2Icon /></IconButton>
        </Flex>
      </Flex>
    </Box>
  )
}

/** After an export: where the file went, and which environment variables its secrets need. */
export function ExportedCallout({ count, fileName, envNames, onClose }: { count: number; fileName: string; envNames: string[]; onClose: () => void }) {
  return (
    <Callout.Root color={envNames.length ? 'amber' : 'green'} variant="surface">
      <Callout.Icon>{envNames.length ? <ExclamationTriangleIcon /> : <CheckCircledIcon />}</Callout.Icon>
      <Flex direction="column" gap="2" style={{ gridColumn: '2' }}>
        <Flex justify="between" align="start" gap="3">
          <Callout.Text>
            Exported {count} flow{count === 1 ? '' : 's'} to <Code>{fileName}</Code>. Load it with Import, or point{' '}
            <Code>DevEcho__SeedFile</Code> at it to add the flows when the server starts.
          </Callout.Text>
          <IconButton size="1" variant="ghost" color="gray" aria-label="Close" onClick={onClose}><Cross2Icon /></IconButton>
        </Flex>
        {envNames.length > 0 && (
          <Callout.Text>
            Passwords and secrets aren't in the file. Set these environment variables wherever it's used:{' '}
            {envNames.map((name, i) => <span key={name}>{i > 0 && ', '}<Code>{name}</Code></span>)}
          </Callout.Text>
        )}
      </Flex>
    </Callout.Root>
  )
}

export function DeleteFlowsDialog({ open, onOpenChange, flows, pending, error, onConfirm }: {
  open: boolean
  onOpenChange: (open: boolean) => void
  flows: Flow[]
  pending: boolean
  error?: string
  onConfirm: () => void
}) {
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Content maxWidth="480px">
        <Dialog.Title>Delete {flows.length} flow{flows.length === 1 ? '' : 's'}?</Dialog.Title>
        <Dialog.Description size="2" mb="3">
          Their branches and stores are deleted too. History stays. This can't be undone, so export them first if you might want them back.
        </Dialog.Description>
        <ScrollArea type="auto" scrollbars="vertical" style={{ maxHeight: 240 }}>
          <Flex direction="column" gap="2" pr="3">
            {flows.map((f) => (
              <Flex key={f.id} gap="2" align="center" style={{ minWidth: 0 }}>
                <Badge size="1" variant="soft" color={methodColor(f.method)} style={{ fontFamily: 'var(--code-font-family)' }}>{f.method}</Badge>
                <Text size="2" weight="medium" truncate>{f.name}</Text>
                <Code size="1" variant="ghost" color="gray" truncate>{f.pathTemplate}</Code>
              </Flex>
            ))}
          </Flex>
        </ScrollArea>
        {error && <Callout.Root color="red" size="1" mt="3"><Callout.Text>{error}</Callout.Text></Callout.Root>}
        <Flex gap="3" mt="4" justify="end">
          <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Button color="red" loading={pending} onClick={onConfirm}><TrashIcon /> Delete {flows.length}</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

const CONFLICTS: { value: ImportConflict; title: string; text: string }[] = [
  { value: 'skip', title: 'Keep mine', text: 'Flows whose method and path already exist are left alone.' },
  { value: 'replace', title: 'Replace', text: 'The file’s version overwrites the existing flow.' },
  { value: 'keep', title: 'Add both', text: 'Adds a second flow; the higher priority answers first.' },
]

/** Import a file made by Export (or a seed file). */
export function ImportFlowsDialog() {
  const queryClient = useQueryClient()
  const input = useRef<HTMLInputElement>(null)
  const [open, setOpen] = useState(false)
  const [file, setFile] = useState<{ name: string; flows: unknown[] } | null>(null)
  const [readError, setReadError] = useState<string | null>(null)
  const [conflict, setConflict] = useState<ImportConflict>('skip')

  const run = useMutation({
    mutationFn: () => api.importFlows(file!.flows, conflict),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: ['flows'] }),
  })

  const reset = () => { setFile(null); setReadError(null); run.reset(); if (input.current) input.current.value = '' }

  const pick = async (picked: File | undefined) => {
    reset()
    if (!picked) return
    try {
      const parsed: unknown = JSON.parse(await picked.text())
      const flows = Array.isArray(parsed) ? parsed : [parsed]
      setFile({ name: picked.name, flows })
    } catch {
      setReadError(`${picked.name} isn't JSON. Pick a file made by Export.`)
    }
  }

  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); if (!o) reset() }}>
      <Dialog.Trigger>
        <Button size="3" variant="soft" color="gray"><UploadIcon /> Import</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="560px">
        <Dialog.Title>Import flows</Dialog.Title>
        <Dialog.Description size="2" mb="4">
          Pick a file made by Export. It's the same format as the seed file, so this is also a quick way to try one out.
        </Dialog.Description>

        <input ref={input} type="file" accept=".json,application/json" hidden onChange={(e) => pick(e.target.files?.[0])} />
        <Flex gap="3" align="center" mb="4" wrap="wrap">
          <Button variant="surface" onClick={() => input.current?.click()}><UploadIcon /> Choose file</Button>
          {file && <Text size="2" color="gray">{file.name}: {file.flows.length} flow{file.flows.length === 1 ? '' : 's'}</Text>}
        </Flex>
        {readError && <Callout.Root color="red" size="1" mb="4"><Callout.Text>{readError}</Callout.Text></Callout.Root>}

        <Text as="div" size="2" weight="medium" mb="2">When a flow with the same method and path exists</Text>
        <RadioCards.Root value={conflict} onValueChange={(v) => setConflict(v as ImportConflict)} columns={{ initial: '1', sm: '3' }} gap="2">
          {CONFLICTS.map((c) => (
            <RadioCards.Item key={c.value} value={c.value} style={{ alignItems: 'start' }}>
              <Flex direction="column" gap="1">
                <Text size="2" weight="medium">{c.title}</Text>
                <Text size="1" color="gray">{c.text}</Text>
              </Flex>
            </RadioCards.Item>
          ))}
        </RadioCards.Root>

        {run.isError && <Callout.Root color="red" size="1" mt="4"><Callout.Text>{run.error.message}</Callout.Text></Callout.Root>}
        {run.data && <ImportSummary result={run.data} />}

        <Flex gap="3" mt="4" justify="end">
          <Dialog.Close><Button variant="soft" color="gray">{run.data ? 'Close' : 'Cancel'}</Button></Dialog.Close>
          {!run.data && <Button disabled={!file} loading={run.isPending} onClick={() => run.mutate()}>Import</Button>}
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

function ImportSummary({ result }: { result: FlowImportResult }) {
  const lines: [string, string[]][] = [['Added', result.created], ['Replaced', result.replaced], ['Already there, left alone', result.skipped]]
  return (
    <Box mt="4">
      <ScrollArea type="auto" scrollbars="vertical" style={{ maxHeight: 260 }}>
        <Flex direction="column" gap="3" pr="3">
          {lines.filter(([, names]) => names.length > 0).map(([label, names]) => (
            <Box key={label}>
              <Text as="div" size="2" weight="medium">{label} ({names.length})</Text>
              {names.map((n) => <Text key={n} as="div" size="1" color="gray">{n}</Text>)}
            </Box>
          ))}
          {result.problems.length > 0 && (
            <Callout.Root color="red" size="1">
              <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
              <Flex direction="column" gap="1" style={{ gridColumn: '2' }}>
                <Callout.Text weight="medium">Not imported ({result.problems.length})</Callout.Text>
                {result.problems.map((p) => (
                  <Callout.Text key={p.index} size="1">
                    {p.name || `Flow ${p.index + 1}`}: {Object.values(p.errors).flat().join(' ')}
                  </Callout.Text>
                ))}
              </Flex>
            </Callout.Root>
          )}
          {lines.every(([, n]) => n.length === 0) && result.problems.length === 0 && <Text size="2" color="gray">The file had nothing to import.</Text>}
        </Flex>
      </ScrollArea>
    </Box>
  )
}
