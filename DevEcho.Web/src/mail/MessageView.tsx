import { useState } from 'react'
import { Link, useNavigate } from 'react-router'
import { useMutation, useQuery } from '@tanstack/react-query'
import { Avatar, Badge, Box, Button, Code, Dialog, Flex, Heading, IconButton, Separator, Spinner, Table, Tabs, Text, Tooltip } from '@radix-ui/themes'
import {
  ArrowLeftIcon, ChevronDownIcon, ChevronUpIcon, DownloadIcon, EnvelopeClosedIcon, ExclamationTriangleIcon, FileIcon,
  LockClosedIcon, TrashIcon,
} from '@radix-ui/react-icons'
import { ErrorCallout } from '../components/Page'
import { addressOf, displayName, formatSize, initials, mailApi, mailUrls, type MailDetail, type MailFilter } from './mailApi'

/** The reader: who it's from and to, attachments, then HTML, text, headers and raw source in tabs. */
export function MessageView({ id, filter, keep, onChanged }: {
  id: string
  filter: MailFilter
  /** The list's query string, kept on links so the search survives. */
  keep: string
  onChanged: () => void
}) {
  const navigate = useNavigate()
  const message = useQuery({
    queryKey: ['mail-message', id, filter],
    queryFn: async () => {
      const result = await mailApi.message(id, filter)
      onChanged() // opening marks it read
      return result
    },
    retry: false,
  })

  const unread = useMutation({ mutationFn: () => mailApi.markUnread(id), onSuccess: onChanged })
  const remove = useMutation({
    mutationFn: () => mailApi.remove(id),
    onSuccess: () => {
      onChanged()
      const next = message.data?.olderId ?? message.data?.newerId
      navigate(next ? `/inbox/${next}${keep}` : `/inbox${keep}`, { replace: true })
    },
  })

  const back = (
    <Button variant="ghost" color="gray" asChild className="inbox-back">
      <Link to={`/inbox${keep}`}><ArrowLeftIcon /> All mail</Link>
    </Button>
  )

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
          <Button variant="soft" asChild><Link to={`/inbox${keep}`}>Back to the inbox</Link></Button>
        </Flex>
      </div>
    )
  }

  const m = message.data
  const bcc = bccOnly(m)
  return (
    <>
      <div className="inbox-reader-head">
        <Flex justify="between" align="center" gap="3" mb="4">
          <Box>{back}</Box>
          <Flex gap="1" align="center">
            <Tooltip content="Newer">
              <IconButton variant="ghost" color="gray" disabled={!m.newerId} aria-label="Newer"
                onClick={() => navigate(`/inbox/${m.newerId}${keep}`)}><ChevronUpIcon /></IconButton>
            </Tooltip>
            <Tooltip content="Older">
              <IconButton variant="ghost" color="gray" disabled={!m.olderId} aria-label="Older"
                onClick={() => navigate(`/inbox/${m.olderId}${keep}`)}><ChevronDownIcon /></IconButton>
            </Tooltip>
            <Separator orientation="vertical" mx="2" />
            <Tooltip content="Mark unread">
              <IconButton variant="ghost" color="gray" aria-label="Mark unread" loading={unread.isPending}
                onClick={() => unread.mutate()}><EnvelopeClosedIcon /></IconButton>
            </Tooltip>
            <Tooltip content="Download .eml">
              <IconButton variant="ghost" color="gray" asChild aria-label="Download .eml">
                <a href={mailUrls.eml(m.id)} download><DownloadIcon /></a>
              </IconButton>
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

        {remove.isError && <Box mb="3"><ErrorCallout>{remove.error.message}</ErrorCallout></Box>}

        <Heading as="h2" size="6" mb="4" style={{ wordBreak: 'break-word', letterSpacing: '-0.01em' }}>
          {m.subject || '(no subject)'}
        </Heading>

        <Flex gap="3" align="start">
          <Avatar size="3" radius="full" variant="soft" fallback={initials(m.from)} />
          <Box style={{ flex: 1, minWidth: 0 }}>
            <Flex justify="between" align="baseline" gap="3" wrap="wrap">
              <Text size="2" style={{ minWidth: 0, wordBreak: 'break-word' }}>
                <Text weight="bold">{displayName(m.from)}</Text>{' '}
                {addressOf(m.from) !== displayName(m.from) && <Text color="gray">&lt;{addressOf(m.from)}&gt;</Text>}
              </Text>
              <Text size="1" color="gray" style={{ whiteSpace: 'nowrap' }}>
                {new Date(m.receivedAt).toLocaleString(undefined, { dateStyle: 'medium', timeStyle: 'short' })}
              </Text>
            </Flex>
            <Text as="div" size="1" color="gray" mt="1" style={{ wordBreak: 'break-word' }}>To {m.to || m.recipients}</Text>
            {m.cc && <Text as="div" size="1" color="gray" style={{ wordBreak: 'break-word' }}>Cc {m.cc}</Text>}
            {bcc && <Text as="div" size="1" color="gray" style={{ wordBreak: 'break-word' }}>Bcc {bcc}</Text>}
            <Flex gap="2" mt="2" wrap="wrap">
              <Badge color="gray" variant="soft">{formatSize(m.size)}</Badge>
              {m.source === 'send-email' && <Badge variant="soft">From a Send email step</Badge>}
              {m.source === 'sample' && <Badge variant="soft">Sample</Badge>}
              {m.source && m.source !== 'send-email' && m.source !== 'sample' && sourceAddress(m) && <Badge color="gray" variant="soft">From {sourceAddress(m)}</Badge>}
              {isTls(m) && <Badge color="green" variant="soft"><LockClosedIcon /> STARTTLS</Badge>}
            </Flex>
          </Box>
        </Flex>

        {m.attachments.length > 0 && (
          <Flex gap="2" wrap="wrap" mt="4" aria-label="Attachments">
            {m.attachments.map((a) => (
              <Button key={a.index} variant="surface" color="gray" asChild style={{ maxWidth: '100%' }}>
                <a href={mailUrls.attachment(m.id, a.index)} download={a.fileName}>
                  <FileIcon />
                  <Text truncate style={{ maxWidth: 220 }}>{a.fileName}</Text>
                  <Text size="1" color="gray">{formatSize(a.size)}</Text>
                  {a.inline && <Badge size="1" color="gray">inline</Badge>}
                  <DownloadIcon />
                </a>
              </Button>
            ))}
          </Flex>
        )}
      </div>

      <MessageTabs key={m.id} message={m} />
    </>
  )
}

/** Envelope recipients that appear in neither To nor Cc: the Bcc list, which headers never show. */
function bccOnly(m: MailDetail): string | null {
  const shown = `${m.to ?? ''} ${m.cc ?? ''}`.toLowerCase()
  const hidden = m.recipients.split(',').map((r) => r.trim()).filter((r) => r && !shown.includes(r.toLowerCase()))
  return hidden.length ? hidden.join(', ') : null
}

const TLS_SUFFIX = 'via STARTTLS'

/** The listener notes "via STARTTLS" after the client's address when the client upgraded. */
function isTls(m: MailDetail): boolean {
  return !!m.source?.endsWith(TLS_SUFFIX)
}

function sourceAddress(m: MailDetail): string {
  return (m.source ?? '').replace(TLS_SUFFIX, '').trim()
}

function MessageTabs({ message }: { message: MailDetail }) {
  const [tab, setTab] = useState(message.hasHtml ? 'html' : 'text')
  // Remote pictures stay blocked until asked for: a tracking pixel would tell the sender the mail was read.
  const [remote, setRemote] = useState(false)
  const raw = useQuery({ queryKey: ['mail-raw', message.id], queryFn: () => mailApi.raw(message.id), enabled: tab === 'raw' })

  return (
    <div className="inbox-reader-tabs">
      <Tabs.Root value={tab} onValueChange={setTab} mt="4">
        <Tabs.List size="2">
          <Tabs.Trigger value="html" disabled={!message.hasHtml}>HTML</Tabs.Trigger>
          <Tabs.Trigger value="text">Text</Tabs.Trigger>
          <Tabs.Trigger value="headers">Headers ({message.headers.length})</Tabs.Trigger>
          <Tabs.Trigger value="raw">Raw</Tabs.Trigger>
        </Tabs.List>
      </Tabs.Root>

      <div className="inbox-tab-body" hidden={tab !== 'html'}>
        {message.hasHtml && tab === 'html' && (
          <>
            {!remote && (
              <Flex justify="end" mb="2">
                <Button size="1" variant="soft" color="gray" onClick={() => setRemote(true)}>Load remote images</Button>
              </Flex>
            )}
            {/* An empty sandbox: no scripts, forms, popups or navigation. The server adds a CSP sandbox too. */}
            <iframe key={String(remote)} title="HTML body" className="inbox-html-frame" sandbox="" referrerPolicy="no-referrer"
              src={mailUrls.html(message.id, remote)} />
          </>
        )}
      </div>
      <div className="inbox-tab-body" hidden={tab !== 'text'}>
        {message.textBody
          ? <pre className="inbox-pre">{message.textBody}</pre>
          : <Text as="p" size="2" color="gray">This message has no plain text part.{message.hasHtml && ' Its content is on the HTML tab.'}</Text>}
      </div>
      <div className="inbox-tab-body" hidden={tab !== 'headers'}>
        <div className="inbox-scroll-box">
          <Table.Root size="1">
            <Table.Header style={{ position: 'sticky', top: 0, background: 'var(--color-panel-solid)', zIndex: 1 }}>
              <Table.Row>
                <Table.ColumnHeaderCell width="30%">Name</Table.ColumnHeaderCell>
                <Table.ColumnHeaderCell>Value</Table.ColumnHeaderCell>
              </Table.Row>
            </Table.Header>
            <Table.Body>
              {message.headers.map((h, i) => (
                <Table.Row key={i}>
                  <Table.Cell><Text size="1" color="gray">{h.name}</Text></Table.Cell>
                  <Table.Cell><Code variant="ghost" size="1" style={{ wordBreak: 'break-all' }}>{h.value}</Code></Table.Cell>
                </Table.Row>
              ))}
            </Table.Body>
          </Table.Root>
        </div>
      </div>
      <div className="inbox-tab-body" hidden={tab !== 'raw'}>
        {raw.isPending ? <Flex justify="center" p="6"><Spinner size="3" /></Flex>
          : raw.isError ? <ErrorCallout>{raw.error.message}</ErrorCallout>
          : <pre className="inbox-pre">{raw.data}</pre>}
      </div>
    </div>
  )
}
