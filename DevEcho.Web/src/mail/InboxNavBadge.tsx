import { useQuery } from '@tanstack/react-query'
import { Badge } from '@radix-ui/themes'
import { mailApi } from './mailApi'
import './inbox.css'

/** Unread count beside "Inbox" in the top bar. Polls quietly; hidden when nothing is unread. */
export function InboxNavBadge() {
  const unread = useQuery({ queryKey: ['mail-unread'], queryFn: mailApi.unread, refetchInterval: 5000 })
  const count = unread.data?.unread ?? 0
  if (count === 0) return null
  return (
    <Badge size="1" variant="solid" radius="full" aria-label={`${count} unread`}>
      {count > 99 ? '99+' : count}
    </Badge>
  )
}
