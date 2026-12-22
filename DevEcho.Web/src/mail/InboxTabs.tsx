import { Link, useLocation } from 'react-router'
import { Flex, TabNav } from '@radix-ui/themes'
import { UnreadBadge } from './InboxNavBadge'
import { useUnread } from './useUnread'

/** Email (what apps send to our SMTP listener) and Messages (what flows post), each with its unread count. */
export function InboxTabs() {
  const { pathname } = useLocation()
  const unread = useUnread()
  const messages = /^\/inbox\/messages(\/|$)/.test(pathname)
  return (
    <TabNav.Root className="inbox-tabs" aria-label="Inbox views">
      <TabNav.Link asChild active={!messages}>
        <Link to="/inbox"><Flex as="span" gap="2" align="center">Email <UnreadBadge count={unread.mail} soft /></Flex></Link>
      </TabNav.Link>
      <TabNav.Link asChild active={messages}>
        <Link to="/inbox/messages"><Flex as="span" gap="2" align="center">Messages <UnreadBadge count={unread.messages} soft /></Flex></Link>
      </TabNav.Link>
    </TabNav.Root>
  )
}
