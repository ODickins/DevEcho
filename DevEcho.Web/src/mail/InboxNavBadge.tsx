import { Badge } from '@radix-ui/themes'
import { useUnread } from './useUnread'
import './inbox.css'

/** Unread mail and messages beside "Inbox" in the top bar. Polls quietly; hidden when nothing is unread. */
export function InboxNavBadge() {
  const { mail, messages } = useUnread()
  return <UnreadBadge count={mail + messages} />
}

export function UnreadBadge({ count, soft }: { count: number; soft?: boolean }) {
  if (count === 0) return null
  return (
    <Badge size="1" variant={soft ? 'soft' : 'solid'} radius="full" aria-label={`${count} unread`}>
      {count > 99 ? '99+' : count}
    </Badge>
  )
}
