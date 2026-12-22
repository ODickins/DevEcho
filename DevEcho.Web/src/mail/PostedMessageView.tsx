import { useMemo, useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Badge, Box, Button, Code, Dialog, Flex, Heading, IconButton, Separator, Spinner, Table, Tabs, Text, Tooltip } from '@radix-ui/themes'
import {
  ArrowLeftIcon, ChevronDownIcon, ChevronUpIcon, CounterClockwiseClockIcon, EnvelopeClosedIcon, ExclamationTriangleIcon,
  Share1Icon, TrashIcon,
} from '@radix-ui/react-icons'
import { detectKind } from '../body'
import { BodyViewer } from '../components/BodyViewer'
import { ErrorCallout } from '../components/Page'
import { formatSize } from './mailApi'
import { brokerLabel, channelColor, isQueue, messageTitle, messagesApi, type MessageFilter, type PostedMessage } from './messagesApi'

/** The reader for a posted message: who it's from and to, the request and flow behind it, then the message and its details. */
export function PostedMessageView({ id, filter, keep, onChanged }: {
  id: string
  filter: MessageFilter
  /** The list's query string, kept on links so the search and channel survive. */
  keep: string
  onChanged: () => void
}) {
  const navigate = useNavigate()
  const message = useQuery({
    queryKey: ['message', id, filter],
    queryFn: async () => {
      const result = await messagesApi.message(id, filter)
      onChanged() // opening marks it read
      return result
    },
    retry: false,
  })

  const unread = useMutation({ mutationFn: () => messagesApi.markUnread(id), onSuccess: onChanged })
  const remove = useMutation({
    mutationFn: () => messagesApi.remove(id),
    onSuccess: () => {
      onChanged()
      const next = message.data?.olderId ?? message.data?.newerId
      navigate(next ? `/inbox/messages/${next}${keep}` : `/inbox/messages${keep}`, { replace: true })
    },
  })

  if (message.isPending) {
    return <div className="inbox-placeholder"><Spinner size="3" /></div>
  }
  if (message.isError) {
    return (
      <div className="inbox-placeholder">
        <Flex direction="column" align="center" gap="3">
          <div className="inbox-placeholder-icon"><ExclamationTriangleIcon /></div>
          <Text size="4" weight="medium">We couldn't open this message</Text>
          <Text size="2" color="gray">{message.error.message}</Text>
          <Button variant="soft" asChild><Link to={`/inbox/messages${keep}`}>Back to messages</Link></Button>
        </Flex>
      </div>
    )
  }

  const m = message.data
  const error = remove.error ?? unread.error
  return (
    <>
      <div className="inbox-reader-head">
        <Flex justify="between" align="center" gap="3" mb="4">
          <Box>
            <Button variant="ghost" color="gray" asChild className="inbox-back">
              <Link to={`/inbox/messages${keep}`}><ArrowLeftIcon /> All messages</Link>
            </Button>
          </Box>
          <Flex gap="1" align="center">
            <Tooltip content="Newer">
              <IconButton variant="ghost" color="gray" disabled={!m.newerId} aria-label="Newer"
                onClick={() => navigate(`/inbox/messages/${m.newerId}${keep}`)}><ChevronUpIcon /></IconButton>
            </Tooltip>
            <Tooltip content="Older">
              <IconButton variant="ghost" color="gray" disabled={!m.olderId} aria-label="Older"
                onClick={() => navigate(`/inbox/messages/${m.olderId}${keep}`)}><ChevronDownIcon /></IconButton>
            </Tooltip>
            <Separator orientation="vertical" mx="2" />
            <Tooltip content="Mark unread">
              <IconButton variant="ghost" color="gray" aria-label="Mark unread" loading={unread.isPending}
                onClick={() => unread.mutate()}><EnvelopeClosedIcon /></IconButton>
            </Tooltip>
            <Dialog.Root>
              <Tooltip content="Delete">
                <Dialog.Trigger>
                  <IconButton variant="ghost" color="red" aria-label="Delete"><TrashIcon /></IconButton>
                </Dialog.Trigger>
              </Tooltip>
              <Dialog.Content maxWidth="420px">
                <Dialog.Title>Delete this message?</Dialog.Title>
                <Dialog.Description size="2">It's removed from the inbox for good.</Dialog.Description>
                <Flex gap="3" mt="5" justify="end">
                  <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
                  <Dialog.Close><Button color="red" onClick={() => remove.mutate()}>Delete</Button></Dialog.Close>
                </Flex>
              </Dialog.Content>
            </Dialog.Root>
          </Flex>
        </Flex>

        {error && <Box mb="3"><ErrorCallout>{error.message}</ErrorCallout></Box>}

        <Heading as="h2" size="6" mb="3" style={{ wordBreak: 'break-word', letterSpacing: '-0.01em' }}>{messageTitle(m)}</Heading>

        <Flex justify="between" align="baseline" gap="3" wrap="wrap">
          <Text size="2" style={{ minWidth: 0, wordBreak: 'break-word' }}>
            {m.from ? <>From <Text weight="bold">{m.from}</Text></> : m.flowName ? <Text weight="bold">{m.flowName}</Text> : null}
          </Text>
          <Text size="1" color="gray" style={{ whiteSpace: 'nowrap' }}>
            {new Date(m.receivedAt).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })}
          </Text>
        </Flex>
        {m.to && !isQueue(m) && <Text as="div" size="1" color="gray" mt="1" style={{ wordBreak: 'break-word' }}>To {m.to}</Text>}
        <Flex gap="2" mt="2" wrap="wrap">
          <Badge color={channelColor(m)} variant="soft" className="inbox-channel">{m.channel}</Badge>
          <Badge variant="soft">{sourceLabel(m)}</Badge>
          <Badge color="gray" variant="soft">{formatSize(m.size)}</Badge>
        </Flex>

        {(m.historyId || m.flowId) && (
          <Flex gap="3" mt="4" wrap="wrap">
            {m.historyId && (
              <Button variant="surface" color="gray" asChild>
                <Link to={`/history/${m.historyId}`}><CounterClockwiseClockIcon /> View the request</Link>
              </Button>
            )}
            {m.flowId && (
              <Button variant="surface" color="gray" asChild style={{ maxWidth: '100%' }}>
                <Link to={`/flows/${m.flowId}`}><Share1Icon /> <Text truncate>{m.flowName ?? 'Open the flow'}</Text></Link>
              </Button>
            )}
          </Flex>
        )}
      </div>

      <MessageTabs message={m} />
    </>
  )
}

function sourceLabel(m: PostedMessage): string {
  if (m.source === 'sample') return 'Sample'
  return isQueue(m) ? `From a Publish message step, ${brokerLabel(m.broker)}` : 'From a Post to inbox step'
}

function MessageTabs({ message }: { message: PostedMessage }) {
  const [tab, setTab] = useState('message')
  const bytes = useMemo(() => new TextEncoder().encode(message.body), [message.body])
  const kind = useMemo(() => detectKind(null, bytes), [bytes])

  return (
    <div className="inbox-reader-tabs">
      <Tabs.Root value={tab} onValueChange={setTab} mt="4">
        <Tabs.List size="2">
          <Tabs.Trigger value="message">Message</Tabs.Trigger>
          <Tabs.Trigger value="details">Details ({message.details.length})</Tabs.Trigger>
        </Tabs.List>
      </Tabs.Root>

      <div className="inbox-tab-body" hidden={tab !== 'message'}>
        {kind === 'json' || kind === 'xml'
          ? <BodyViewer bytes={bytes} size={message.size} contentType={kind === 'json' ? 'application/json' : 'application/xml'}
              fileName={`message.${kind}`} maxHeight="none" />
          : kind === 'empty'
            ? <Text as="p" size="2" color="gray">This message has no body.</Text>
            : <pre className="inbox-pre inbox-message-text">{message.body}</pre>}
      </div>
      <div className="inbox-tab-body" hidden={tab !== 'details'}>
        {message.details.length === 0 ? (
          <Text as="p" size="2" color="gray">This message has no details. A Post to inbox step can add some.</Text>
        ) : (
          <div className="inbox-scroll-box">
            <Table.Root size="1">
              <Table.Header style={{ position: 'sticky', top: 0, background: 'var(--color-panel-solid)', zIndex: 1 }}>
                <Table.Row>
                  <Table.ColumnHeaderCell width="30%">Name</Table.ColumnHeaderCell>
                  <Table.ColumnHeaderCell>Value</Table.ColumnHeaderCell>
                </Table.Row>
              </Table.Header>
              <Table.Body>
                {message.details.map((d, i) => (
                  <Table.Row key={i}>
                    <Table.Cell><Text size="1" color="gray">{d.name}</Text></Table.Cell>
                    <Table.Cell><Code variant="ghost" size="1" style={{ wordBreak: 'break-all' }}>{d.value}</Code></Table.Cell>
                  </Table.Row>
                ))}
              </Table.Body>
            </Table.Root>
          </div>
        )}
      </div>
    </div>
  )
}
