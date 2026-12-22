import { useMemo, useState } from 'react'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Box, Button, Callout, Code, Dialog, Flex, IconButton, Select, Text, TextField, Tooltip } from '@radix-ui/themes'
import { CopyIcon, ExclamationTriangleIcon } from '@radix-ui/react-icons'
import { api, ApiError } from '../api'
import { CodeEditor } from '../components/code/CodeEditor'
import { FieldError } from '../components/FieldError'
import { ErrorCallout, LoadingState } from '../components/Page'
import { formatTime, prettyJson } from '../format'
import { ALL_FLOWS, scopeLabel, storesApi, templatePath, timeLeft, type StoreEntryValue, type StoreSummary } from './storesApi'

/** Radix Select can't hold an empty value, so "never" and "keep" get names here. */
const KEEP = 'keep'
const NEVER = 'never'
const LIFETIMES: [string, string][] = [
  ['00:10:00', 'In 10 minutes'], ['01:00:00', 'In 1 hour'], ['1.00:00:00', 'In 1 day'], ['7.00:00:00', 'In 7 days'], [NEVER, 'Never'],
]

/** Why this text can't be an entry's value, or null when it can. */
function valueProblem(text: string): string | null {
  try {
    const value: unknown = JSON.parse(text)
    return typeof value === 'object' && value !== null && !Array.isArray(value)
      ? null : 'The value must be a JSON object, such as { "count": 1 }.'
  } catch {
    return "This isn't valid JSON yet."
  }
}

/** Adds an entry, to the store that is open or a new one. */
export function AddEntryDialog({ store, onClose, onSaved }: {
  store: StoreSummary | undefined
  onClose: () => void
  onSaved: (scope: string, storeName: string) => void
}) {
  const [name, setName] = useState(store?.storeName ?? '')
  const [scope, setScope] = useState(store?.scope ?? ALL_FLOWS)
  const [key, setKey] = useState('')
  const [json, setJson] = useState('{\n  \n}')
  const [lifetime, setLifetime] = useState(NEVER)
  const [tried, setTried] = useState(false)
  const flows = useQuery({ queryKey: ['flows'], queryFn: api.flows })

  const add = useMutation({
    mutationFn: () => storesApi.add({ scope, storeName: name, key, json, forgetAfter: lifetime === NEVER ? '' : lifetime }),
    onSuccess: () => onSaved(scope, name.trim()),
  })
  const server = add.error instanceof ApiError ? add.error.errors : {}
  const problems = {
    storeName: tried && !name.trim() ? ['Name the store.'] : server.storeName,
    key: tried && !key.trim() ? ['Enter a key.'] : server.key,
    data: tried && valueProblem(json) ? [valueProblem(json)!] : server.data,
  }
  const submit = () => {
    setTried(true)
    if (name.trim() && key.trim() && !valueProblem(json)) add.mutate()
  }

  return (
    <Dialog.Root open onOpenChange={(open) => !open && onClose()}>
      <Dialog.Content maxWidth="680px" size="4">
        <Dialog.Title>Add an entry</Dialog.Title>
        <Dialog.Description size="2" color="gray">The next request that reads the store sees it. A new store name makes a new store.</Dialog.Description>
        <Flex direction="column" gap="4" mt="5">
          <Flex gap="4" wrap="wrap">
            <Box flexGrow="1" flexBasis="220px">
              <Text as="label" size="2" weight="medium">
                <Text as="div" mb="1">Store name</Text>
                <TextField.Root value={name} placeholder="Name" maxLength={200} onChange={(e) => setName(e.target.value)} />
              </Text>
              <FieldError errors={problems.storeName} />
            </Box>
            <Box flexGrow="1" flexBasis="220px">
              <Text as="div" size="2" weight="medium" mb="1">Shared with</Text>
              <Select.Root value={scope} onValueChange={setScope}>
                <Select.Trigger aria-label="Shared with" style={{ width: '100%' }} />
                <Select.Content position="popper">
                  <Select.Item value={ALL_FLOWS}>All flows</Select.Item>
                  {!!flows.data?.length && (
                    <Select.Group>
                      <Select.Label>Only one flow</Select.Label>
                      {flows.data.map((f) => <Select.Item key={f.id} value={f.id}>{f.name}</Select.Item>)}
                    </Select.Group>
                  )}
                </Select.Content>
              </Select.Root>
              <FieldError errors={server.scope} />
            </Box>
          </Flex>
          <Box>
            <Text as="label" size="2" weight="medium">
              <Text as="div" mb="1">Key</Text>
              <TextField.Root value={key} placeholder="key" maxLength={1000} onChange={(e) => setKey(e.target.value)} />
            </Text>
            <FieldError errors={problems.key} />
          </Box>
          <ValueEditor json={json} onChange={setJson} errors={problems.data} />
          <Lifetime value={lifetime} onChange={setLifetime} />
          {add.error && !Object.keys(server).length && <ErrorCallout>{add.error.message}</ErrorCallout>}
        </Flex>
        <Flex gap="3" mt="5" justify="end">
          <Button variant="soft" color="gray" onClick={onClose}>Cancel</Button>
          <Button onClick={submit} loading={add.isPending}>Add entry</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

/** Shows one entry's whole value and lets you change it. */
export function EditEntryDialog({ store, entryKey, onClose, onSaved }: {
  store: StoreSummary
  entryKey: string
  onClose: () => void
  onSaved: () => void
}) {
  // Read once: a refetch would replace what is being typed. The save checks that nothing changed meanwhile.
  const entry = useQuery({
    queryKey: ['store-entry', store.scope, store.storeName, entryKey],
    queryFn: () => storesApi.entry(store.scope, store.storeName, entryKey),
    staleTime: Infinity, gcTime: 0, retry: false,
  })
  const path = templatePath(store.storeName, entryKey)

  return (
    <Dialog.Root open onOpenChange={(open) => !open && onClose()}>
      <Dialog.Content maxWidth="760px" size="4">
        <Dialog.Title style={{ overflowWrap: 'anywhere' }}>{entryKey || '(empty key)'}</Dialog.Title>
        <Dialog.Description size="2" color="gray" style={{ overflowWrap: 'anywhere' }}>
          In {store.storeName || '(no name)'}, shared with {scopeLabel(store)}.
        </Dialog.Description>
        <Flex align="center" gap="2" mt="3">
          <Text size="2" color="gray" style={{ whiteSpace: 'nowrap' }}>Read it with</Text>
          <Code size="2" truncate>{path}</Code>
          <Tooltip content="Copy">
            <IconButton size="1" variant="soft" color="gray" aria-label="Copy template path" onClick={() => navigator.clipboard.writeText(path)}>
              <CopyIcon />
            </IconButton>
          </Tooltip>
        </Flex>
        {entry.isPending ? <LoadingState label="Loading entry…" />
          : entry.data && !entry.isError ? (
            <EditForm key={entry.data.updatedAt} store={store} opened={entry.data} onClose={onClose} onSaved={onSaved} onReload={() => entry.refetch()} />
          ) : (
            <Box mt="5">
              <ErrorCallout>{entry.error?.message}</ErrorCallout>
              <Flex mt="5" justify="end"><Button variant="soft" color="gray" onClick={onClose}>Close</Button></Flex>
            </Box>
          )}
      </Dialog.Content>
    </Dialog.Root>
  )
}

function EditForm({ store, opened, onClose, onSaved, onReload }: {
  store: StoreSummary
  opened: StoreEntryValue
  onClose: () => void
  onSaved: () => void
  onReload: () => void
}) {
  const original = useMemo(() => prettyJson(opened.json) ?? opened.json, [opened.json])
  const [json, setJson] = useState(original)
  const [lifetime, setLifetime] = useState(KEEP)
  const problem = valueProblem(json)

  const save = useMutation({
    mutationFn: (overwrite: boolean) => storesApi.save({
      scope: store.scope, storeName: store.storeName, key: opened.key, json,
      forgetAfter: lifetime === KEEP ? null : lifetime === NEVER ? '' : lifetime,
      ifUpdatedAt: overwrite ? undefined : opened.updatedAt,
    }),
    onSuccess: onSaved,
  })
  const conflict = save.error instanceof ApiError && save.error.status === 409
  const server = save.error instanceof ApiError ? save.error.errors : {}

  return (
    <>
      <Flex direction="column" gap="4" mt="4">
        <ValueEditor json={json} onChange={setJson} errors={problem ? [problem] : server.data} />
        <Lifetime value={lifetime} onChange={setLifetime}
          keep={opened.expiresAt ? `Keep as it is (${timeLeft(opened.expiresAt)})` : 'Keep as it is (never)'} />
        <Text size="1" color="gray">Last changed {formatTime(opened.updatedAt)}</Text>
        {conflict ? (
          <Callout.Root color="amber">
            <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
            <Callout.Text>{save.error?.message} Load what is there now, or save yours over it.</Callout.Text>
            <Flex gap="3" wrap="wrap">
              <Button size="2" variant="soft" color="gray" onClick={onReload}>Load current value</Button>
              <Button size="2" variant="soft" color="amber" disabled={!!problem} loading={save.isPending} onClick={() => save.mutate(true)}>Save mine anyway</Button>
            </Flex>
          </Callout.Root>
        ) : save.error && !server.data && <ErrorCallout>{save.error.message}</ErrorCallout>}
      </Flex>
      <Flex gap="3" mt="5" justify="end">
        <Button variant="soft" color="gray" onClick={onClose}>Cancel</Button>
        <Button disabled={!!problem || conflict || (json === original && lifetime === KEEP)} loading={save.isPending && !conflict}
          onClick={() => save.mutate(false)}>Save</Button>
      </Flex>
    </>
  )
}

function ValueEditor({ json, onChange, errors }: { json: string; onChange: (json: string) => void; errors?: string[] }) {
  return (
    <Box>
      <Text as="div" size="2" weight="medium" mb="1">Value</Text>
      <CodeEditor value={json} language="json" minHeight={160} maxHeight={360} label="Value" onChange={onChange} />
      <FieldError errors={errors} />
    </Box>
  )
}

function Lifetime({ value, onChange, keep }: { value: string; onChange: (value: string) => void; keep?: string }) {
  return (
    <Box>
      <Text as="div" size="2" weight="medium" mb="1">Forget it</Text>
      <Select.Root value={value} onValueChange={onChange}>
        <Select.Trigger aria-label="Forget it" style={{ minWidth: 220 }} />
        <Select.Content position="popper">
          {keep && <Select.Item value={KEEP}>{keep}</Select.Item>}
          {LIFETIMES.map(([span, label]) => <Select.Item key={span} value={span}>{label}</Select.Item>)}
        </Select.Content>
      </Select.Root>
    </Box>
  )
}
