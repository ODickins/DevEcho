// Client for the messages flows post to the Inbox, at {AdminPath}/api/messages.
import { PANE_PAGE_SIZE } from '../paging'
import { callApi, query } from './mailApi'

export interface PostedMessageSummary {
  id: string
  receivedAt: string
  isRead: boolean
  channel: string
  title: string | null
  from: string | null
  to: string | null
  source: 'post-to-inbox' | 'publish-message' | 'sample'
  /** For a Publish message step: the broker it stands in for. */
  broker: string | null
  flowName: string | null
  size: number
  preview: string | null
}

export interface PostedMessagePage {
  items: PostedMessageSummary[]
  nextBeforeId: string | null
  total: number
  unread: number
  /** The page these are from; null unless a page number was asked for. */
  page: number | null
}

export interface PostedMessage {
  id: string
  receivedAt: string
  channel: string
  title: string | null
  from: string | null
  to: string | null
  source: PostedMessageSummary['source']
  broker: string | null
  /** The request's entry in History; null for tests and once History cleaned it up. */
  historyId: string | null
  /** Null once the flow is deleted. */
  flowId: string | null
  flowName: string | null
  size: number
  body: string
  details: { name: string; value: string }[]
  newerId: string | null
  olderId: string | null
}

export interface MessageChannel {
  name: string
  count: number
  unread: number
}

export interface MessageFilter {
  search: string
  /** Empty for every channel. */
  channel: string
}

const filterParams = (filter: MessageFilter) => ({ search: filter.search.trim(), channel: filter.channel })

export const messagesApi = {
  unread: () => callApi<{ unread: number }>('/messages/unread'),
  channels: () => callApi<MessageChannel[]>('/messages/channels'),
  list: (filter: MessageFilter, page: number, upToId?: string) =>
    callApi<PostedMessagePage>('/messages/' + query({ ...filterParams(filter), page, upToId, take: PANE_PAGE_SIZE })),
  message: (id: string, filter: MessageFilter) => callApi<PostedMessage>(`/messages/${id}${query(filterParams(filter))}`),
  markUnread: (id: string) => callApi<void>(`/messages/${id}/unread`, { method: 'POST' }),
  markAllRead: () => callApi<void>('/messages/read-all', { method: 'POST' }),
  remove: (id: string) => callApi<void>(`/messages/${id}`, { method: 'DELETE' }),
  sample: () => callApi<{ id: string }>('/messages/sample', { method: 'POST' }),
  clear: () => callApi<{ deleted: number }>('/messages/', { method: 'DELETE' }),
}

const BROKERS: Record<string, string> = { rabbitmq: 'RabbitMQ', kafka: 'Kafka', serviceBus: 'Azure Service Bus', sqs: 'Amazon SQS' }

export const brokerLabel = (broker: string | null) => (broker ? BROKERS[broker] ?? broker : 'a queue')

type Named = Pick<PostedMessage, 'title' | 'channel' | 'to' | 'source' | 'flowName'>

export const isQueue = (m: Pick<PostedMessage, 'source'>) => m.source === 'publish-message'

/** Purple for queues and topics, teal for everything else. */
export const channelColor = (m: Pick<PostedMessage, 'source'>) => (isQueue(m) ? 'purple' : 'teal')

/** The list's first line: the title, or who sent the queue message, or who it went to. */
export const rowTitle = (m: Named) => m.title ?? (isQueue(m) ? m.flowName : m.to) ?? m.channel

/** The reader's heading. */
export const messageTitle = (m: Named) =>
  m.title ?? (isQueue(m) ? `Message on ${m.channel}` : m.to ? `${m.channel} to ${m.to}` : m.channel)
