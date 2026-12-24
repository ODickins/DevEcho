import { Badge, Box, Button, Callout, Code, Dialog, Flex, IconButton, ScrollArea, Text } from '@radix-ui/themes'
import { ArchiveIcon, CheckCircledIcon, Cross2Icon, DownloadIcon, ExclamationTriangleIcon, TrashIcon } from '@radix-ui/react-icons'
import type { Flow } from '../api'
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

/** The bar over the table while selecting: count, select all, move, export, delete, and always a way out. */
export function SelectionBar({ count, matching, allMatchingSelected, onSelectAll, onClear, onMove, onExport, exporting, onDelete, onDone }: {
  count: number
  matching: number
  allMatchingSelected: boolean
  onSelectAll: () => void
  onClear: () => void
  onMove: () => void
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
          <Button variant="soft" disabled={count === 0} onClick={onMove}>
            <ArchiveIcon /> Move to group
          </Button>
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
export function ExportedCallout({ count, called, fileName, envNames, onClose }: {
  count: number
  /** How many more came along because the picked ones call them. */
  called: number
  fileName: string
  envNames: string[]
  onClose: () => void
}) {
  return (
    <Callout.Root color={envNames.length ? 'amber' : 'green'} variant="surface">
      <Callout.Icon>{envNames.length ? <ExclamationTriangleIcon /> : <CheckCircledIcon />}</Callout.Icon>
      <Flex direction="column" gap="2" style={{ gridColumn: '2' }}>
        <Flex justify="between" align="start" gap="3">
          <Callout.Text>
            Exported {count} flow{count === 1 ? '' : 's'}{called > 0 && `, and ${called} more they call,`} to <Code>{fileName}</Code>. Load it with Import, or point{' '}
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
