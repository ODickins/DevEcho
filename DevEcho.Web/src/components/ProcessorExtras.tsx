import { useState } from 'react'
import { Link as RouterLink } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Dialog, Box, Button, Callout, Code, Flex, IconButton, Link, ScrollArea, Table, Text, Tooltip } from '@radix-ui/themes'
import { CopyIcon, DownloadIcon, ExternalLinkIcon, EnvelopeClosedIcon, ReloadIcon, TrashIcon } from '@radix-ui/react-icons'
import { api, expectationVerifyUrl, LINK, uploadContentUrl, type ProcessorStep } from '../api'
import { formatSize } from '../body'
import { formatTime } from '../format'
import { FixtureFiles } from './FixtureFiles'
import { IdentityCheckHelper } from './IdentityCheckHelper'

/** Buttons that only some processors have: Send test email, a store's current values, kept uploads and recorded calls. */
export function ProcessorExtras({ step, onSetting }: { step: ProcessorStep; onSetting?: (key: string, value: unknown) => void }) {
  if (step.type === 'send-email') return <TestEmail step={step} />
  if (step.type === 'store') return <StoreValues name={String(step.settings?.storeName ?? 'default')} />
  if (step.type === 'record-replay') return <StoreValues name={String(step.settings?.storeName ?? 'recordings').trim() || 'recordings'} />
  if (step.type === 'identity-check') return <IdentityCheckHelper settings={step.settings ?? {}} onSetting={onSetting} />
  if (step.type === 'static-file') return <FixtureFiles onUse={(path) => onSetting?.('path', path)} />
  if (step.type === 'oauth-server') return <OAuthEndpoints basePath={String(step.settings?.issuerPath ?? '/oauth')} />
  if (step.type === 'capture-upload') return <KeptUploads bucket={String(step.settings?.bucket ?? '').trim()} />
  if (step.type === 'expectations') return <RecordedCalls name={String(step.settings?.name ?? '').trim()} />
  if (step.type === LINK) return <OpenLink url={String(step.settings?.url ?? '').trim()} label={String(step.settings?.label ?? '').trim()} />
  return null
}

/** Opens a Link step's address in a new tab. Only plain http(s) addresses are offered, never javascript: and the like. */
function OpenLink({ url, label }: { url: string; label: string }) {
  let safe: string | null = null
  try {
    const parsed = new URL(url)
    if (parsed.protocol === 'http:' || parsed.protocol === 'https:') safe = parsed.href
  } catch {
    // Not a full address yet; the field shows why.
  }
  if (!safe) return <Text size="2" color="gray">Enter a full http:// or https:// address to open it from here.</Text>
  return (
    <Box>
      <Button asChild variant="soft">
        <a href={safe} target="_blank" rel="noopener noreferrer"><ExternalLinkIcon /> {label || 'Open link'}</a>
      </Button>
      <Text as="div" size="1" color="gray" mt="1" truncate>{safe}</Text>
    </Box>
  )
}

function TestEmail({ step }: { step: ProcessorStep }) {
  const send = useMutation({ mutationFn: () => api.testEmail(step.settings ?? {}) })
  return (
    <Box>
      <Button variant="soft" color="gray" loading={send.isPending} onClick={() => send.mutate()}>
        <EnvelopeClosedIcon /> Send test email
      </Button>
      {send.data && (
        <Callout.Root mt="2" size="1" color={send.data.sent ? 'green' : 'red'}>
          <Callout.Text>
            {send.data.sent
              ? step.settings?.deliverTo === 'inbox'
                ? <>Delivered to {send.data.to.join(', ')}. <RouterLink to="/inbox">Open the Inbox</RouterLink></>
                : `Sent to ${send.data.to.join(', ')}.`
              : `Not sent: ${send.data.error ?? 'unknown error'}`}
          </Callout.Text>
        </Callout.Root>
      )}
      {send.error && (
        <Callout.Root mt="2" size="1" color="red"><Callout.Text>{send.error.message}</Callout.Text></Callout.Root>
      )}
    </Box>
  )
}

function StoreValues({ name }: { name: string }) {
  const [open, setOpen] = useState(false)
  const client = useQueryClient()
  const entries = useQuery({ queryKey: ['store', name], queryFn: () => api.storeEntries(name), enabled: open })
  const reset = useMutation({
    mutationFn: () => api.resetStore(name),
    onSuccess: () => client.invalidateQueries({ queryKey: ['store', name] }),
  })

  return (
    <Box>
      <Flex gap="2" align="center" wrap="wrap">
        <Button variant="soft" color="gray" onClick={() => setOpen(!open)}>
          {open ? 'Hide current values' : 'Current values'}
        </Button>
        {open && (
          <Button variant="ghost" color="gray" onClick={() => entries.refetch()} aria-label="Refresh">
            <ReloadIcon /> Refresh
          </Button>
        )}
        <Button variant="soft" color="gray" asChild>
          <RouterLink to={`/stores?name=${encodeURIComponent(name.trim())}`} target="_blank"><ExternalLinkIcon /> Open in Stores</RouterLink>
        </Button>
        <Dialog.Root>
          <Dialog.Trigger>
            <Button variant="soft" color="red"><TrashIcon /> Reset store</Button>
          </Dialog.Trigger>
          <Dialog.Content maxWidth="420px">
            <Dialog.Title>Reset store "{name}"?</Dialog.Title>
            <Dialog.Description size="2">
              Every key in this store is forgotten, for all flows that share it. This can't be undone.
            </Dialog.Description>
            <Flex gap="3" mt="4" justify="end">
              <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
              <Dialog.Close>
                <Button color="red" onClick={() => reset.mutate()}>Reset store</Button>
              </Dialog.Close>
            </Flex>
          </Dialog.Content>
        </Dialog.Root>
      </Flex>
      {reset.data && <Text as="p" size="1" color="gray" mt="1">Forgot {reset.data.deleted} key(s).</Text>}
      {reset.error && <Text as="p" size="1" color="red" mt="1">{reset.error.message}</Text>}
      {open && (
        <Box mt="2">
          {entries.data && entries.data.length === 0 && (
            <Text size="2" color="gray">The store is empty. Values appear here once a request runs this step.</Text>
          )}
          {entries.data && entries.data.length > 0 && (
            <ScrollArea scrollbars="vertical" style={{ maxHeight: 280 }}>
              <Table.Root size="1" variant="surface">
                <Table.Header>
                  <Table.Row>
                    <Table.ColumnHeaderCell>Key</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Values</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Shared with</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Forgotten</Table.ColumnHeaderCell>
                  </Table.Row>
                </Table.Header>
                <Table.Body>
                  {entries.data.map((e) => (
                    <Table.Row key={`${e.scope}/${e.key}`}>
                      <Table.Cell><Code variant="ghost">{e.key}</Code></Table.Cell>
                      <Table.Cell><Code variant="ghost" style={{ wordBreak: 'break-all' }}>{JSON.stringify(e.data)}</Code></Table.Cell>
                      <Table.Cell>{e.scope === '*' ? 'All flows' : 'This flow'}</Table.Cell>
                      <Table.Cell>{e.expiresAt ? formatTime(e.expiresAt) : 'Never'}</Table.Cell>
                    </Table.Row>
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

/** Where the OAuth server step's endpoints are, so they can be pasted into an app's settings. */
function OAuthEndpoints({ basePath }: { basePath: string }) {
  const base = '/' + basePath.trim().replace(/^\/+|\/+$/g, '')
  const rows: [string, string][] = [
    ['Discovery (authority)', `${base}/.well-known/openid-configuration`],
    ['Authorize', `${base}/authorize`],
    ['Token', `${base}/token`],
    ['JWKS', `${base}/jwks`],
    ['Public key (PEM, for Auth check)', `${base}/public-key.pem`],
    ['User info', `${base}/userinfo`],
    ['Introspect', `${base}/introspect`],
    ['Revoke', `${base}/revoke`],
    ['Sign out', `${base}/logout`],
  ]
  return (
    <Box>
      <Text as="div" size="2" weight="medium" mb="2">Endpoints</Text>
      <Text as="p" size="1" color="gray" mb="2">Set this flow's path to <Code variant="ghost">{base}/{'{**endpoint}'}</Code> and method to ANY. Apps use the issuer {base} as their authority.</Text>
      <Table.Root size="1" variant="surface">
        <Table.Body>
          {rows.map(([label, path]) => (
            <Table.Row key={path}>
              <Table.Cell>{label}</Table.Cell>
              <Table.Cell><Code variant="ghost">{path}</Code></Table.Cell>
            </Table.Row>
          ))}
        </Table.Body>
      </Table.Root>
    </Box>
  )
}

/** A confirm dialog for a red "clear" button. */
function ConfirmClear({ label, title, description, onConfirm }: { label: string; title: string; description: string; onConfirm: () => void }) {
  return (
    <Dialog.Root>
      <Dialog.Trigger>
        <Button variant="soft" color="red"><TrashIcon /> {label}</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="420px">
        <Dialog.Title>{title}</Dialog.Title>
        <Dialog.Description size="2">{description}</Dialog.Description>
        <Flex gap="3" mt="4" justify="end">
          <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Dialog.Close><Button color="red" onClick={onConfirm}>{label}</Button></Dialog.Close>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}

function KeptUploads({ bucket }: { bucket: string }) {
  const [open, setOpen] = useState(false)
  const client = useQueryClient()
  const uploads = useQuery({ queryKey: ['uploads', bucket], queryFn: () => api.uploads(bucket), enabled: open && !!bucket })
  const clear = useMutation({
    mutationFn: () => api.clearUploads(bucket),
    onSuccess: () => client.invalidateQueries({ queryKey: ['uploads', bucket] }),
  })
  if (!bucket) return null

  return (
    <Box>
      <Flex gap="2" align="center" wrap="wrap">
        <Button variant="soft" color="gray" onClick={() => setOpen(!open)}>{open ? 'Hide kept files' : 'Kept files'}</Button>
        {open && <Button variant="ghost" color="gray" onClick={() => uploads.refetch()}><ReloadIcon /> Refresh</Button>}
        <ConfirmClear label="Delete kept files" title={`Delete files kept in "${bucket}"?`}
          description="Every file kept under this name is deleted, for all flows that share it. This can't be undone."
          onConfirm={() => clear.mutate()} />
      </Flex>
      {clear.data && <Text as="p" size="1" color="gray" mt="1">Deleted {clear.data.deleted} file(s).</Text>}
      {open && (
        <Box mt="2">
          {uploads.error && <Callout.Root size="1" color="red"><Callout.Text>{uploads.error.message}</Callout.Text></Callout.Root>}
          {uploads.data?.length === 0 && <Text size="2" color="gray">Nothing kept yet. Files appear here once a request with an upload runs this step.</Text>}
          {uploads.data && uploads.data.length > 0 && (
            <ScrollArea scrollbars="vertical" style={{ maxHeight: 280 }}>
              <Table.Root size="1" variant="surface">
                <Table.Header>
                  <Table.Row>
                    <Table.ColumnHeaderCell>File</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Size</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Kept</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell />
                  </Table.Row>
                </Table.Header>
                <Table.Body>
                  {uploads.data.map((u) => (
                    <Table.Row key={u.id}>
                      <Table.Cell>
                        <Link href={uploadContentUrl(u.id, true)} target="_blank" rel="noreferrer">{u.fileName}</Link>
                        <Text as="div" size="1" color="gray">{u.contentType}{u.fieldName ? ` · field ${u.fieldName}` : ''}</Text>
                      </Table.Cell>
                      <Table.Cell>{formatSize(u.size)}</Table.Cell>
                      <Table.Cell>{formatTime(u.capturedAt)}</Table.Cell>
                      <Table.Cell>
                        <Tooltip content="Download">
                          <IconButton asChild size="1" variant="ghost" color="gray">
                            <a href={uploadContentUrl(u.id)} aria-label={`Download ${u.fileName}`}><DownloadIcon /></a>
                          </IconButton>
                        </Tooltip>
                      </Table.Cell>
                    </Table.Row>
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

function RecordedCalls({ name }: { name: string }) {
  const [open, setOpen] = useState(false)
  const [copied, setCopied] = useState(false)
  const client = useQueryClient()
  const calls = useQuery({ queryKey: ['expectation', name], queryFn: () => api.expectation(name), enabled: open && !!name })
  const reset = useMutation({
    mutationFn: () => api.resetExpectation(name),
    onSuccess: () => client.invalidateQueries({ queryKey: ['expectation', name] }),
  })
  if (!name) return null
  const verifyUrl = expectationVerifyUrl(name)

  return (
    <Box>
      <Flex gap="2" align="center" wrap="wrap">
        <Button variant="soft" color="gray" onClick={() => setOpen(!open)}>{open ? 'Hide recorded calls' : 'Recorded calls'}</Button>
        {open && <Button variant="ghost" color="gray" onClick={() => calls.refetch()}><ReloadIcon /> Refresh</Button>}
        <ConfirmClear label="Reset count" title={`Reset "${name}"?`}
          description="The count goes back to zero and the recorded calls are forgotten, for every step that records under this name."
          onConfirm={() => reset.mutate()} />
      </Flex>
      <Flex gap="2" align="center" mt="2" style={{ minWidth: 0 }}>
        <Text size="1" color="gray" style={{ flexShrink: 0 }}>Check from a test:</Text>
        <Code size="1" variant="ghost" truncate>GET {verifyUrl}?times=1</Code>
        <Tooltip content={copied ? 'Copied' : 'Copy URL'}>
          <IconButton size="1" variant="ghost" color="gray" aria-label="Copy verify URL"
            onClick={() => { void navigator.clipboard?.writeText(`${verifyUrl}?times=1`); setCopied(true) }}>
            <CopyIcon />
          </IconButton>
        </Tooltip>
      </Flex>
      {open && (
        <Box mt="2">
          {calls.error && <Callout.Root size="1" color="red"><Callout.Text>{calls.error.message}</Callout.Text></Callout.Root>}
          {calls.data && (
            <Text as="p" size="2" mb="2">
              Called <Text weight="bold">{calls.data.count}</Text> time{calls.data.count === 1 ? '' : 's'} since the server started or the last reset.
            </Text>
          )}
          {calls.data && calls.data.calls.length > 0 && (
            <ScrollArea scrollbars="vertical" style={{ maxHeight: 280 }}>
              <Table.Root size="1" variant="surface">
                <Table.Header>
                  <Table.Row>
                    <Table.ColumnHeaderCell>When</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Request</Table.ColumnHeaderCell>
                    <Table.ColumnHeaderCell>Value</Table.ColumnHeaderCell>
                  </Table.Row>
                </Table.Header>
                <Table.Body>
                  {calls.data.calls.map((c) => (
                    <Table.Row key={c.requestId + c.at}>
                      <Table.Cell>{formatTime(c.at)}</Table.Cell>
                      <Table.Cell><Code variant="ghost">{c.method} {c.path}{c.query ?? ''}</Code></Table.Cell>
                      <Table.Cell>{c.value ?? <Text color="gray">none</Text>}</Table.Cell>
                    </Table.Row>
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
