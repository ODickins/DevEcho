import { useEffect, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { useInfiniteQuery, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { useLiveHead } from '../liveList'
import {
  Avatar, Badge, Box, Button, Callout, Code, DataList, Dialog, Flex, Heading, IconButton, Popover, Select, Spinner,
  Switch, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  CheckIcon, CopyIcon, DownloadIcon, EnvelopeClosedIcon, EnvelopeOpenIcon, ExclamationTriangleIcon, FileIcon, LockClosedIcon,
  MagnifyingGlassIcon, PaperPlaneIcon, ReloadIcon, TrashIcon,
} from '@radix-ui/react-icons'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { ConfirmDialog } from '../components/ConfirmDialog'
import { ErrorCallout } from '../components/Page'
import {
  addressOf, displayName, initials, mailApi, mailUrls, shortTime, type MailFilter, type MailInfo, type MailSummary, type SearchField,
} from './mailApi'
import { MessageView } from './MessageView'
import { InboxTabs } from './InboxTabs'
import './inbox.css'

const FIELDS: { value: SearchField; label: string; placeholder: string }[] = [
  { value: 'all', label: 'Everything', placeholder: 'Search term' },
  { value: 'recipient', label: 'Recipient', placeholder: 'Search term' },
  { value: 'sender', label: 'Sender', placeholder: 'Search term' },
  { value: 'subject', label: 'Subject', placeholder: 'Search term' },
  { value: 'body', label: 'Content', placeholder: 'Search term' },
]

/** The SMTP inbox: every email sent to our listener (or by a Send email step), searchable, newest first. */
export function InboxPage() {
  const { id } = useParams()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  const search = params.get('q') ?? ''
  const field = (FIELDS.some((f) => f.value === params.get('in')) ? params.get('in') : 'all') as SearchField
  const [text, setText] = useState(search)
  const [live, setLive] = useState(true)

  // The search lives in the URL, so a message link and Newer/Older keep it. Typing updates it after a short pause.
  useEffect(() => setText(search), [search])
  useEffect(() => {
    if (text === search) return
    const timer = window.setTimeout(() => setParams(toParams(text, field), { replace: true }), 250)
    return () => window.clearTimeout(timer)
  }, [text, search, field, setParams])

  const filter: MailFilter = { search, field }
  const keep = params.toString() ? `?${params.toString()}` : ''

  const info = useQuery({ queryKey: ['mail-info'], queryFn: mailApi.info, refetchInterval: 15000 })
  const mail = useInfiniteQuery({
    queryKey: ['mail', filter],
    queryFn: ({ pageParam }) => mailApi.list(filter, pageParam),
    initialPageParam: undefined as string | undefined,
    getNextPageParam: (last) => last.nextBeforeId ?? undefined,
  })
  // Live: poll the first page only and merge it in, however far down the list has been scrolled.
  useLiveHead(['mail', filter], () => mailApi.list(filter), live ? 2000 : false)

  // The list and the unread badge; never the open message itself (opening it calls this).
  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: ['mail'] })
    queryClient.invalidateQueries({ queryKey: ['mail-unread'] })
  }
  const markAllRead = useMutation({ mutationFn: mailApi.markAllRead, onSuccess: refresh })
  const clear = useMutation({
    mutationFn: mailApi.clear,
    onSuccess: () => {
      refresh()
      navigate(`/inbox${keep}`)
    },
  })
  const markUnread = useMutation({ mutationFn: mailApi.markUnread, onSuccess: refresh })
  const [deleting, setDeleting] = useState<MailSummary | null>(null)
  const remove = useMutation({
    mutationFn: mailApi.remove,
    onSuccess: (_, removed) => {
      setDeleting(null)
      refresh()
      if (removed === id) navigate(`/inbox${keep}`, { replace: true })
    },
  })
  const rowMenu = (row: MailSummary): MenuEntry[] => [
    { label: 'Mark unread', icon: <EnvelopeClosedIcon />, disabled: !row.isRead, onSelect: () => markUnread.mutate(row.id) },
    { label: 'Download .eml', icon: <DownloadIcon />, download: mailUrls.eml(row.id) },
    { label: 'Copy sender', icon: <CopyIcon />, disabled: !row.from, onSelect: () => copyText(addressOf(row.from)) },
    'separator',
    { label: 'Delete', icon: <TrashIcon />, color: 'red', onSelect: () => { remove.reset(); setDeleting(row) } },
  ]
  const sample = useMutation({
    mutationFn: mailApi.sample,
    onSuccess: (result) => {
      refresh()
      navigate(`/inbox/${result.id}`)
    },
  })

  const rows = mail.data?.pages.flatMap((p) => p.items) ?? []
  const first = mail.data?.pages[0]
  const filtered = !!search.trim()
  const empty = !!first && first.total === 0 && !filtered
  const fieldInfo = FIELDS.find((f) => f.value === field)!

  return (
    <div className="inbox-page">
      <Flex justify="between" align="center" gap="4" wrap="wrap">
        <Flex direction="column" gap="1" style={{ minWidth: 0, flex: '1 1 320px' }}>
          <Flex align="center" gap="3">
            <Heading as="h1" size="6" weight="bold" style={{ letterSpacing: '-0.01em' }}>Inbox</Heading>
            <ListenerBadge info={info.data} />
          </Flex>
          <Text size="2" color="gray">
            Mail your app sends to our SMTP listener lands here. We take any sender and any recipient, and nothing is passed on.
          </Text>
        </Flex>
        <Flex gap="3" align="center">
          <ConnectionPopover info={info.data} />
          <Button variant="soft" onClick={() => sample.mutate()} loading={sample.isPending}>
            <PaperPlaneIcon /> Send a sample
          </Button>
        </Flex>
      </Flex>

      {info.data?.error && <ErrorCallout>{info.data.error}</ErrorCallout>}
      {mail.isError && <ErrorCallout>{mail.error.message}</ErrorCallout>}
      {(clear.error ?? sample.error ?? markUnread.error) && <ErrorCallout>{(clear.error ?? sample.error ?? markUnread.error)!.message}</ErrorCallout>}

      {deleting && (
        <ConfirmDialog title="Delete this message?" action="Delete" error={remove.error} busy={remove.isPending}
          onClose={() => setDeleting(null)} onConfirm={() => remove.mutate(deleting.id)}>
          “{deleting.subject || '(no subject)'}” is removed from the inbox for good.
        </ConfirmDialog>
      )}

      <InboxTabs />

      <div className="inbox-client">
        <div className="inbox-toolbar">
          <Flex gap="2" style={{ flex: '1 1 420px', minWidth: 0, maxWidth: 620 }}>
            <Select.Root value={field} onValueChange={(v) => setParams(toParams(text, v as SearchField), { replace: true })}>
              <Select.Trigger aria-label="Search in" style={{ minWidth: 128 }} />
              <Select.Content position="popper">
                {FIELDS.map((f) => <Select.Item key={f.value} value={f.value}>{f.label}</Select.Item>)}
              </Select.Content>
            </Select.Root>
            <Box flexGrow="1" minWidth="0">
              <TextField.Root placeholder={fieldInfo.placeholder} value={text} aria-label="Search the inbox"
                onChange={(e) => setText(e.target.value)}>
                <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
                {mail.isFetching && filtered && <TextField.Slot><Spinner size="1" /></TextField.Slot>}
              </TextField.Root>
            </Box>
          </Flex>
          <Flex gap="3" align="center" ml="auto" wrap="wrap" justify="end" className="inbox-tools">
            {first && (
              <Text size="2" color="gray" className="inbox-count" style={{ whiteSpace: 'nowrap' }}>
                {filtered ? `${first.total} found` : `${first.total} message${first.total === 1 ? '' : 's'}`}
                {first.unread > 0 && <> · <Text color="indigo" weight="medium">{first.unread} unread</Text></>}
              </Text>
            )}
            <Text as="label" size="2">
              <Flex gap="2" align="center"><Switch size="1" checked={live} onCheckedChange={setLive} /> Live</Flex>
            </Text>
            <Tooltip content="Refresh now">
              <IconButton variant="ghost" color="gray" aria-label="Refresh" onClick={() => mail.refetch()}
                loading={mail.isRefetching && !live}>
                <ReloadIcon />
              </IconButton>
            </Tooltip>
            <Tooltip content="Mark all read">
              <IconButton variant="ghost" color="gray" aria-label="Mark all read" disabled={!first || first.unread === 0}
                loading={markAllRead.isPending} onClick={() => markAllRead.mutate()}>
                <CheckIcon />
              </IconButton>
            </Tooltip>
            <Dialog.Root>
              <Tooltip content="Clear the inbox">
                <Dialog.Trigger>
                  <IconButton variant="ghost" color="red" aria-label="Clear the inbox" disabled={empty || !first}>
                    <TrashIcon />
                  </IconButton>
                </Dialog.Trigger>
              </Tooltip>
              <Dialog.Content maxWidth="440px">
                <Dialog.Title>Clear the inbox?</Dialog.Title>
                <Dialog.Description size="2">This deletes every message in the inbox, not only the ones this search shows. It can't be undone.</Dialog.Description>
                <Flex gap="3" mt="5" justify="end">
                  <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
                  <Dialog.Close><Button color="red" onClick={() => clear.mutate()}>Clear inbox</Button></Dialog.Close>
                </Flex>
              </Dialog.Content>
            </Dialog.Root>
          </Flex>
        </div>

        <div className="inbox-panes" data-has-selection={id ? '' : undefined}>
          <div className="inbox-list-pane" role="list" aria-label="Messages">
            {mail.isPending ? (
              <Flex justify="center" p="6"><Spinner size="3" /></Flex>
            ) : rows.length === 0 ? (
              <ListPlaceholder filtered={filtered} field={field} onClear={() => setParams({})} />
            ) : (
              <>
                {rows.map((row) => (
                  <RightClickMenu key={row.id} to={`/inbox/${row.id}${keep}`} entries={() => rowMenu(row)}>
                    <Link to={`/inbox/${row.id}${keep}`} className="inbox-row" role="listitem"
                      data-selected={row.id === id ? '' : undefined} aria-current={row.id === id ? 'true' : undefined}>
                      <Avatar size="2" radius="full" variant="soft" color={row.isRead ? 'gray' : undefined}
                        fallback={initials(row.from)} />
                      <div className="inbox-row-body">
                        <Flex justify="between" align="center" gap="3">
                          <Text size="2" weight={row.isRead ? 'medium' : 'bold'} truncate>{displayName(row.from)}</Text>
                          <Flex align="center" gap="2" flexShrink="0">
                            {row.attachmentCount > 0 && <FileIcon color="var(--gray-10)" aria-label={`${row.attachmentCount} attachments`} />}
                            <Text size="1" color={row.isRead ? 'gray' : 'indigo'} weight={row.isRead ? 'regular' : 'medium'}
                              style={{ whiteSpace: 'nowrap' }}>{shortTime(row.receivedAt)}</Text>
                          </Flex>
                        </Flex>
                        <Flex align="center" gap="2" mt="1">
                          {!row.isRead && <span className="inbox-unread-dot" aria-label="Unread" />}
                          <Text size="2" weight={row.isRead ? 'regular' : 'medium'} truncate>{row.subject || '(no subject)'}</Text>
                        </Flex>
                        <Text as="div" size="1" color="gray" mt="1" truncate>
                          {row.preview ?? `To ${row.to || row.recipients}`}
                        </Text>
                      </div>
                    </Link>
                  </RightClickMenu>
                ))}
                {mail.hasNextPage && (
                  <Flex justify="center" p="3">
                    <Button variant="soft" color="gray" onClick={() => mail.fetchNextPage()} loading={mail.isFetchingNextPage}>
                      Load older mail
                    </Button>
                  </Flex>
                )}
              </>
            )}
          </div>

          <div className="inbox-reader-pane">
            {id ? (
              <MessageView key={id} id={id} filter={filter} keep={keep} onChanged={refresh} />
            ) : empty ? (
              <EmptyReader info={info.data} onSample={() => sample.mutate()} sending={sample.isPending} />
            ) : (
              <div className="inbox-placeholder">
                <Flex direction="column" align="center" gap="3">
                  <div className="inbox-placeholder-icon"><EnvelopeOpenIcon /></div>
                  <Text size="4" weight="medium">Select a message</Text>
                  <Text size="2" color="gray" style={{ maxWidth: 360 }}>
                    Pick one from the list to see its HTML, text, headers, raw source and attachments.
                  </Text>
                </Flex>
              </div>
            )}
          </div>
        </div>
      </div>
    </div>
  )
}

function toParams(text: string, field: SearchField): Record<string, string> {
  const params: Record<string, string> = {}
  if (text.trim()) params.q = text
  if (field !== 'all') params.in = field
  return params
}

function ListPlaceholder({ filtered, field, onClear }: { filtered: boolean; field: SearchField; onClear: () => void }) {
  return (
    <Flex direction="column" align="center" justify="center" gap="2" p="6" style={{ textAlign: 'center', minHeight: 240, height: '100%' }}>
      {filtered ? <MagnifyingGlassIcon width="22" height="22" color="var(--gray-9)" /> : <EnvelopeClosedIcon width="22" height="22" color="var(--gray-9)" />}
      <Text size="2" weight="medium">{filtered ? 'Nothing matches this search' : 'No mail yet'}</Text>
      <Text size="1" color="gray" style={{ maxWidth: 240 }}>
        {filtered
          ? `Try another word${field === 'all' ? '' : ', or search everything'}.`
          : 'New messages appear here as soon as they arrive.'}
      </Text>
      {filtered && <Button size="1" variant="soft" color="gray" mt="2" onClick={onClear}>Clear search</Button>}
    </Flex>
  )
}

function ListenerBadge({ info }: { info: MailInfo | undefined }) {
  if (!info) return null
  if (!info.enabled) return <Badge color="gray" variant="soft" radius="full">SMTP off</Badge>
  if (info.error) return <Badge color="red" variant="soft" radius="full">Not listening</Badge>
  return info.listening
    ? <Badge color="green" variant="soft" radius="full">Listening on {info.port}</Badge>
    : <Badge color="amber" variant="soft" radius="full">Starting</Badge>
}

/** The settings an app needs, laid out as a list. Shared by the popover and the empty reader. */
function ConnectionSettings({ info }: { info: MailInfo }) {
  const cert = info.certificate
  const fromCa = !!cert?.ca
  return (
    <DataList.Root size="2">
      <DataList.Item>
        <DataList.Label minWidth="96px">Host</DataList.Label>
        <DataList.Value>
          {info.publicHost
            ? <Code variant="ghost">{info.publicHost}</Code>
            : <Text size="2"><Code variant="ghost">localhost</Code>, or <Code variant="ghost">devecho</Code> from another container in the same Compose project</Text>}
        </DataList.Value>
      </DataList.Item>
      <DataList.Item>
        <DataList.Label minWidth="96px">Port</DataList.Label>
        <DataList.Value>
          <Text size="2">
            <Code variant="ghost">{info.publicPort}</Code>
            {info.publicPort !== info.port && <Text color="gray"> (we listen on {info.port} inside the container)</Text>}
          </Text>
        </DataList.Value>
      </DataList.Item>
      <DataList.Item>
        <DataList.Label minWidth="96px">Security</DataList.Label>
        <DataList.Value>
          <Text size="2">{info.startTls ? 'None, or STARTTLS if your client asks for it' : 'None'}</Text>
        </DataList.Value>
      </DataList.Item>
      <DataList.Item>
        <DataList.Label minWidth="96px">Sign-in</DataList.Label>
        <DataList.Value><Text size="2">Not needed. Any username and password work.</Text></DataList.Value>
      </DataList.Item>
      {cert && (
        <DataList.Item>
          <DataList.Label minWidth="96px">Certificate</DataList.Label>
          <DataList.Value>
            <Flex direction="column" gap="2" align="start">
              <Text size="2">
                {fromCa
                  ? <>Issued by our development CA for {cert.names.join(', ')}. Expires {new Date(cert.notAfter).toLocaleDateString()}.</>
                  : <>Your own certificate ({cert.subject.replace(/^CN=/, '').split(',')[0]}), expires {new Date(cert.notAfter).toLocaleDateString()}.</>}
              </Text>
              {fromCa && (
                <>
                  <Text size="1" color="gray">Trust the CA once on your machine and every certificate we issue is accepted.</Text>
                  <Flex gap="2" wrap="wrap">
                    <Button size="1" variant="soft" asChild>
                      <a href={mailUrls.ca()} download="devecho-ca.crt"><DownloadIcon /> Download CA certificate</a>
                    </Button>
                    <Button size="1" variant="ghost" color="gray" asChild>
                      <Link to="/guides/inbox">How to trust it</Link>
                    </Button>
                  </Flex>
                </>
              )}
            </Flex>
          </DataList.Value>
        </DataList.Item>
      )}
    </DataList.Root>
  )
}

function ConnectionPopover({ info }: { info: MailInfo | undefined }) {
  if (!info) return null
  return (
    <Popover.Root>
      <Popover.Trigger>
        <Button variant="soft" color="gray">
          {info.startTls ? <LockClosedIcon /> : <EnvelopeClosedIcon />} Connection settings
        </Button>
      </Popover.Trigger>
      <Popover.Content width="460px" maxWidth="calc(100vw - 32px)">
        <Text as="p" size="2" weight="medium" mb="3">Point your app's SMTP settings at us</Text>
        <ConnectionSettings info={info} />
        {info.tlsError && (
          <Callout.Root color="amber" size="1" mt="3">
            <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
            <Callout.Text>{info.tlsError}</Callout.Text>
          </Callout.Root>
        )}
      </Popover.Content>
    </Popover.Root>
  )
}

/** Drawn in the reader while the inbox is empty: how to send us mail, and a sample to try the page with. */
function EmptyReader({ info, onSample, sending }: { info: MailInfo | undefined; onSample: () => void; sending: boolean }) {
  return (
    <div className="inbox-placeholder">
      <Flex direction="column" align="center" gap="4" style={{ width: '100%', maxWidth: 480 }}>
        <div className="inbox-placeholder-icon"><EnvelopeClosedIcon /></div>
        <Flex direction="column" align="center" gap="1">
          <Text size="5" weight="bold">Your inbox is empty</Text>
          <Text size="2" color="gray" style={{ maxWidth: 400 }}>
            Send mail from your app, or add a Send email step to a flow. It shows up here as soon as it arrives.
          </Text>
        </Flex>
        {info && info.enabled && (
          <div className="inbox-settings"><ConnectionSettings info={info} /></div>
        )}
        {info && !info.enabled && (
          <Callout.Root color="gray" size="1">
            <Callout.Text>
              Our SMTP listener is off, so only Send email steps can deliver here. Turn it on with <Code>DevEcho__Smtp__Enabled=true</Code>.
            </Callout.Text>
          </Callout.Root>
        )}
        <Button variant="soft" onClick={onSample} loading={sending}><PaperPlaneIcon /> Send a sample message</Button>
      </Flex>
    </div>
  )
}
