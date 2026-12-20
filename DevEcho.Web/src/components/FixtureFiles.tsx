import { useRef, useState } from 'react'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Box, Button, Callout, Code, Dialog, Flex, IconButton, ScrollArea, Table, Text, TextField, Tooltip } from '@radix-ui/themes'
import { ReloadIcon, TrashIcon, UploadIcon } from '@radix-ui/react-icons'
import { api, ApiError, type FixtureFile } from '../api'
import { formatSize } from '../body'
import { formatTime } from '../format'

/**
 * The Static file step's fixtures folder: upload a file into it (when it isn't there yet), see what's there,
 * use a file as the step's path, and delete files so the folder doesn't fill up forever.
 */
export function FixtureFiles({ onUse }: { onUse: (path: string) => void }) {
  const [open, setOpen] = useState(false)
  const [folder, setFolder] = useState('')
  const [exists, setExists] = useState<File | null>(null)
  const input = useRef<HTMLInputElement>(null)
  const client = useQueryClient()
  const fixtures = useQuery({ queryKey: ['fixtures'], queryFn: api.fixtures, enabled: open })
  const refresh = () => client.invalidateQueries({ queryKey: ['fixtures'] })

  const upload = useMutation({
    mutationFn: ({ file, overwrite }: { file: File; overwrite: boolean }) => api.uploadFixture(file, folder.trim(), overwrite),
    onSuccess: (saved) => { setExists(null); setOpen(true); refresh(); onUse(saved.path) },
    onError: (error, { file }) => { if (error instanceof ApiError && error.status === 409) setExists(file) },
  })
  const remove = useMutation({ mutationFn: (path: string) => api.deleteFixture(path), onSuccess: refresh })

  const choose = (file: File | undefined) => {
    if (input.current) input.current.value = ''
    if (file) upload.mutate({ file, overwrite: false })
  }

  return (
    <Box>
      <Flex gap="2" align="end" wrap="wrap">
        <Box flexGrow="1" minWidth="160px" maxWidth="320px">
          <Text as="label" size="1" color="gray">Folder (optional)
            <TextField.Root mt="1" value={folder} placeholder="folder" onChange={(e) => setFolder(e.target.value)} />
          </Text>
        </Box>
        <input ref={input} type="file" hidden onChange={(e) => choose(e.target.files?.[0])} />
        <Button variant="soft" loading={upload.isPending} onClick={() => input.current?.click()}>
          <UploadIcon /> Upload to fixtures
        </Button>
        <Button variant="soft" color="gray" onClick={() => setOpen(!open)}>{open ? 'Hide files' : 'Files in the folder'}</Button>
        {open && (
          <Tooltip content="Refresh">
            <IconButton variant="ghost" color="gray" aria-label="Refresh" onClick={() => fixtures.refetch()}><ReloadIcon /></IconButton>
          </Tooltip>
        )}
      </Flex>
      <Text as="p" size="1" color="gray" mt="1">Uploading puts the file in the fixtures folder and sets this step's File to it.</Text>

      {upload.error && !(upload.error instanceof ApiError && upload.error.status === 409) && (
        <Callout.Root mt="2" size="1" color="red"><Callout.Text>{upload.error.message}</Callout.Text></Callout.Root>
      )}
      {remove.error && <Callout.Root mt="2" size="1" color="red"><Callout.Text>{remove.error.message}</Callout.Text></Callout.Root>}

      <Dialog.Root open={!!exists} onOpenChange={(o) => { if (!o) setExists(null) }}>
        <Dialog.Content maxWidth="440px">
          <Dialog.Title>Replace the file?</Dialog.Title>
          <Dialog.Description size="2">{upload.error?.message}</Dialog.Description>
          <Flex gap="3" mt="4" justify="end">
            <Dialog.Close><Button variant="soft" color="gray">Keep the old one</Button></Dialog.Close>
            <Button color="red" loading={upload.isPending} onClick={() => exists && upload.mutate({ file: exists, overwrite: true })}>Replace it</Button>
          </Flex>
        </Dialog.Content>
      </Dialog.Root>

      {open && (
        <Box mt="3">
          {fixtures.isLoading && <Text size="2" color="gray">Loading…</Text>}
          {fixtures.data && fixtures.data.files.length === 0 && (
            <Text size="2" color="gray">The fixtures folder (<Code variant="ghost">{fixtures.data.root}</Code>) is empty.</Text>
          )}
          {fixtures.data && fixtures.data.files.length > 0 && (
            <ScrollArea type="auto" scrollbars="vertical" style={{ maxHeight: 320 }}>
              <Table.Root size="1" variant="surface">
                <Table.Header>
                  <Table.Row>
                    <Table.ColumnHeaderCell>File</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Size</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Changed</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell />
                  </Table.Row>
                </Table.Header>
                <Table.Body>
                  {fixtures.data.files.map((f) => (
                    <FixtureRow key={f.path} file={f} onUse={() => onUse(f.path)} onDelete={() => remove.mutate(f.path)} />
                  ))}
                </Table.Body>
              </Table.Root>
            </ScrollArea>
          )}
        </Box>
      )}
    </Box>
  )
}

function FixtureRow({ file, onUse, onDelete }: { file: FixtureFile; onUse: () => void; onDelete: () => void }) {
  return (
    <Table.Row align="center">
      <Table.Cell><Code variant="ghost" style={{ wordBreak: 'break-all' }}>{file.path}</Code></Table.Cell>
      <Table.Cell>{formatSize(file.size)}</Table.Cell>
      <Table.Cell>{formatTime(file.modifiedAt)}</Table.Cell>
      <Table.Cell>
        <Flex gap="2" justify="end">
          <Button size="1" variant="soft" onClick={onUse}>Use</Button>
          <Dialog.Root>
            <Dialog.Trigger>
              <IconButton size="1" variant="soft" color="red" aria-label={`Delete ${file.path}`}><TrashIcon /></IconButton>
            </Dialog.Trigger>
            <Dialog.Content maxWidth="420px">
              <Dialog.Title>Delete {file.path}?</Dialog.Title>
              <Dialog.Description size="2">The file is removed from the fixtures folder. Steps that serve it will answer 404.</Dialog.Description>
              <Flex gap="3" mt="4" justify="end">
                <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
                <Dialog.Close><Button color="red" onClick={onDelete}>Delete</Button></Dialog.Close>
              </Flex>
            </Dialog.Content>
          </Dialog.Root>
        </Flex>
      </Table.Cell>
    </Table.Row>
  )
}
