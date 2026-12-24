import { useEffect, useState } from 'react'
import { Link, useNavigate, useParams, useSearchParams } from 'react-router'
import { keepPreviousData, useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import {
  Avatar, Badge, Box, Button, Dialog, Flex, Heading, IconButton, Select, Spinner, Switch, Text, TextField, Tooltip,
} from '@radix-ui/themes'
import {
  ChatBubbleIcon, CheckIcon, CopyIcon, EnvelopeClosedIcon, LayersIcon, MagnifyingGlassIcon, MixerHorizontalIcon, PaperPlaneIcon, ReaderIcon, ReloadIcon, TrashIcon,
} from '@radix-ui/react-icons'
import { copyText, RightClickMenu, type MenuEntry } from '../components/ActionMenu'
import { ConfirmDialog } from '../components/ConfirmDialog'
import { ErrorCallout } from '../components/Page'
import { Pager } from '../components/Pager'
import { PANE_PAGE_SIZE, usePageAddress, usePaging } from '../paging'
import { InboxTabs } from './InboxTabs'
import { PostedMessageView } from './PostedMessageView'
import { shortTime } from './mailApi'
import { brokerLabel, channelColor, isQueue, messagesApi, rowTitle, type MessageFilter, type PostedMessageSummary } from './messagesApi'
import './inbox.css'

/** Radix Select can't hold an empty value; no channel is ever only spaces. */
const ALL = ' '

/** The Inbox's Messages tab: what flows posted, newest first, filtered by channel and searched. */
export function MessagesPage() {
  const { id } = useParams()
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  const search = params.get('q') ?? ''
  const channel = params.get('channel') ?? ''
  const [text, setText] = useState(search)
  const [live, setLive] = useState(true)

  // As on the Email tab, the search and channel live in the URL, so message links and Newer/Older keep them.
  useEffect(() => setText(search), [search])
  useEffect(() => {
    if (text === search) return
    const timer = window.setTimeout(() => setParams(toParams(text, channel), { replace: true }), 250)
    return () => window.clearTimeout(timer)
  }, [text, search, channel, setParams])

  const filter: MessageFilter = { search, channel }
  const keep = params.toString() ? `?${params.toString()}` : ''

  // Live polls the page on screen, and only that page is ever loaded.
  const { wantedPage, upTo } = usePageAddress()
  const messages = useQuery({
    queryKey: ['messages', filter, wantedPage, upTo],
    queryFn: () => messagesApi.list(filter, wantedPage, upTo),
    placeholderData: keepPreviousData,
    refetchInterval: live ? 2000 : false,
  })
  const paging = usePaging(messages, PANE_PAGE_SIZE)
  const channels = useQuery({ queryKey: ['message-channels'], queryFn: messagesApi.channels, refetchInterval: live ? 5000 : false })

  // The list, the channels and the unread badges; never the open message itself (opening it calls this).
  const refresh = () => {
    queryClient.invalidateQueries({ queryKey: ['messages'] })
    queryClient.invalidateQueries({ queryKey: ['message-channels'] })
    queryClient.invalidateQueries({ queryKey: ['messages-unread'] })
  }
  const markAllRead = useMutation({ mutationFn: messagesApi.markAllRead, onSuccess: refresh })
  const clear = useMutation({
    mutationFn: messagesApi.clear,
    onSuccess: () => {
      refresh()
      navigate('/inbox/messages')
    },
  })
  const markUnread = useMutation({ mutationFn: messagesApi.markUnread, onSuccess: refresh })
  const [deleting, setDeleting] = useState<PostedMessageSummary | null>(null)
  const remove = useMutation({
    mutationFn: messagesApi.remove,
    onSuccess: (_, removed) => {
      setDeleting(null)
      refresh()
      if (removed === id) navigate(`/inbox/messages${keep}`, { replace: true })
    },
  })
  const rowMenu = (row: PostedMessageSummary): MenuEntry[] => [
    { label: 'Mark unread', icon: <EnvelopeClosedIcon />, disabled: !row.isRead, onSelect: () => markUnread.mutate(row.id) },
    row.channel !== channel
      && { label: 'Only show this channel', icon: <MixerHorizontalIcon />, onSelect: () => setParams(toParams(text, row.channel), { replace: true }) },
    { label: 'Copy channel', icon: <CopyIcon />, onSelect: () => copyText(row.channel) },
    'separator',
    { label: 'Delete', icon: <TrashIcon />, color: 'red', onSelect: () => { remove.reset(); setDeleting(row) } },
  ]
  const sample = useMutation({
    mutationFn: messagesApi.sample,
    onSuccess: (result) => {
      refresh()
      navigate(`/inbox/messages/${result.id}`)
    },
  })

  const rows = messages.data?.items ?? []
  const first = messages.data
  const filtered = !!search.trim() || !!channel
  const empty = !!first && first.total === 0 && !filtered
  // The chosen channel stays in the list after its last message is deleted, so the filter never shows blank.
  const names = channels.data ?? []
  const options = channel && !names.some((c) => c.name === channel) ? [...names, { name: channel, count: 0, unread: 0 }] : names
  const error = messages.error ?? clear.error ?? sample.error ?? markAllRead.error ?? markUnread.error

  return (
    <div className="inbox-page">
      <Flex justify="between" align="center" gap="4" wrap="wrap">
        <Flex direction="column" gap="1" style={{ minWidth: 0, flex: '1 1 320px' }}>
          <Heading as="h1" size="6" weight="bold" style={{ letterSpacing: '-0.01em' }}>Inbox</Heading>
          <Text size="2" color="gray">
            Messages your flows post land here: fake SMS, queue messages and any other event. Nothing is passed on.
          </Text>
        </Flex>
        <Button variant="soft" onClick={() => sample.mutate()} loading={sample.isPending}>
          <PaperPlaneIcon /> Post a sample
        </Button>
      </Flex>

      {error && <ErrorCallout>{error.message}</ErrorCallout>}

      {deleting && (
        <ConfirmDialog title="Delete this message?" action="Delete" error={remove.error} busy={remove.isPending}
          onClose={() => setDeleting(null)} onConfirm={() => remove.mutate(deleting.id)}>
          “{rowTitle(deleting)}” is removed from the inbox for good.
        </ConfirmDialog>
      )}

      <InboxTabs />

      <div className="inbox-client">
        {empty && !id ? (
          <EmptyMessages onSample={() => sample.mutate()} posting={sample.isPending} />
        ) : (
          <>
            <div className="inbox-toolbar">
              <Flex gap="2" style={{ flex: '1 1 420px', minWidth: 0, maxWidth: 620 }}>
                <Select.Root value={channel || ALL} onValueChange={(v) => setParams(toParams(text, v === ALL ? '' : v), { replace: true })}>
                  <Select.Trigger aria-label="Channel" className="inbox-channel-select" />
                  <Select.Content position="popper">
                    <Select.Item value={ALL}>All channels</Select.Item>
                    {options.length > 0 && <Select.Separator />}
                    {options.map((c) => <Select.Item key={c.name} value={c.name}>{c.name} ({c.count})</Select.Item>)}
                  </Select.Content>
                </Select.Root>
                <Box flexGrow="1" minWidth="0">
                  <TextField.Root placeholder="Search term" value={text} aria-label="Search messages" onChange={(e) => setText(e.target.value)}>
                    <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
                    {messages.isFetching && search.trim() && <TextField.Slot><Spinner size="1" /></TextField.Slot>}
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
                  <IconButton variant="ghost" color="gray" aria-label="Refresh" onClick={refresh} loading={messages.isRefetching && !live}>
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
                  <Tooltip content="Clear messages">
                    <Dialog.Trigger>
                      <IconButton variant="ghost" color="red" aria-label="Clear messages" disabled={empty || !first}><TrashIcon /></IconButton>
                    </Dialog.Trigger>
                  </Tooltip>
                  <Dialog.Content maxWidth="440px">
                    <Dialog.Title>Clear all messages?</Dialog.Title>
                    <Dialog.Description size="2">
                      This deletes every message in every channel, not only the ones shown. Email stays. It can't be undone.
                    </Dialog.Description>
                    <Flex gap="3" mt="5" justify="end">
                      <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
                      <Dialog.Close><Button color="red" onClick={() => clear.mutate()}>Clear messages</Button></Dialog.Close>
                    </Flex>
                  </Dialog.Content>
                </Dialog.Root>
              </Flex>
            </div>

            <div className="inbox-panes" data-has-selection={id ? '' : undefined}>
              <div className="inbox-list-side">
                <div key={paging.page} className="inbox-list-pane" role="list" aria-label="Messages">
                  {messages.isPending ? (
                    <Flex justify="center" p="6"><Spinner size="3" /></Flex>
                  ) : rows.length === 0 ? (
                    <Flex direction="column" align="center" justify="center" gap="2" p="6" style={{ textAlign: 'center', minHeight: 240, height: '100%' }}>
                      <MagnifyingGlassIcon width="22" height="22" color="var(--gray-9)" />
                      <Text size="2" weight="medium">{filtered ? 'Nothing matches' : 'No messages yet'}</Text>
                      {filtered && <Button size="1" variant="soft" color="gray" mt="2" onClick={() => setParams({})}>Show all messages</Button>}
                    </Flex>
                  ) : (
                    rows.map((row) => (
                      <RightClickMenu key={row.id} to={`/inbox/messages/${row.id}${keep}`} entries={() => rowMenu(row)}>
                        <Link to={`/inbox/messages/${row.id}${keep}`} className="inbox-row" role="listitem"
                          data-selected={row.id === id ? '' : undefined} aria-current={row.id === id ? 'true' : undefined}>
                          <Avatar size="2" radius="full" variant="soft" color={row.isRead ? 'gray' : undefined}
                            fallback={isQueue(row) ? <LayersIcon /> : <ChatBubbleIcon />} />
                          <div className="inbox-row-body">
                            <Flex justify="between" align="center" gap="3">
                              <Text size="2" weight={row.isRead ? 'medium' : 'bold'} truncate>{rowTitle(row)}</Text>
                              <Text size="1" color={row.isRead ? 'gray' : 'indigo'} weight={row.isRead ? 'regular' : 'medium'}
                                style={{ whiteSpace: 'nowrap' }}>{shortTime(row.receivedAt)}</Text>
                            </Flex>
                            <Flex align="center" gap="2" mt="1">
                              {!row.isRead && <span className="inbox-unread-dot" role="img" aria-label="Unread" />}
                              <Text size="2" truncate>{row.preview ?? '(empty)'}</Text>
                            </Flex>
                            <Flex align="center" gap="2" mt="2">
                              <Badge size="1" variant="soft" color={channelColor(row)} className="inbox-channel">{row.channel}</Badge>
                              <Text size="1" color="gray" truncate>
                                {isQueue(row) ? brokerLabel(row.broker) : row.from ? `From ${row.from}` : row.flowName}
                              </Text>
                            </Flex>
                          </div>
                        </Link>
                      </RightClickMenu>
                    ))
                  )}
                </div>
                {paging.pageCount > 1 && (
                  <div className="inbox-pager">
                    <Pager compact page={paging.page} pageCount={paging.pageCount} onPage={paging.goToPage} disabled={paging.disabled} label={paging.range} />
                  </div>
                )}
              </div>

              <div className="inbox-reader-pane">
                {id ? (
                  <PostedMessageView key={id} id={id} filter={filter} keep={keep} onChanged={refresh} />
                ) : (
                  <div className="inbox-placeholder">
                    <Flex direction="column" align="center" gap="3">
                      <div className="inbox-placeholder-icon"><ChatBubbleIcon /></div>
                      <Text size="4" weight="medium">Select a message</Text>
                      <Text size="2" color="gray" style={{ maxWidth: 360 }}>
                        Pick one from the list to read it, see its details and open the request that caused it.
                      </Text>
                    </Flex>
                  </div>
                )}
              </div>
            </div>
          </>
        )}
      </div>
    </div>
  )
}

function toParams(text: string, channel: string): Record<string, string> {
  const params: Record<string, string> = {}
  if (text.trim()) params.q = text
  if (channel) params.channel = channel
  return params
}

function EmptyMessages({ onSample, posting }: { onSample: () => void; posting: boolean }) {
  return (
    <div className="inbox-placeholder">
      <Flex direction="column" align="center" gap="4" style={{ maxWidth: 460 }}>
        <div className="inbox-placeholder-icon"><ChatBubbleIcon /></div>
        <Flex direction="column" align="center" gap="1">
          <Text size="5" weight="bold">No messages yet</Text>
          <Text size="2" color="gray">
            Add a Post to inbox step to a flow, or set Deliver to on a Publish message step to our Inbox. Messages show up here as soon as they arrive.
          </Text>
        </Flex>
        <Flex gap="3" wrap="wrap" justify="center">
          <Button variant="soft" onClick={onSample} loading={posting}><PaperPlaneIcon /> Post a sample</Button>
          <Button variant="soft" color="gray" asChild><Link to="/guides/inbox"><ReaderIcon /> Read the guide</Link></Button>
        </Flex>
      </Flex>
    </div>
  )
}
