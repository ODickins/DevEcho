import { useQuery } from '@tanstack/react-query'
import { mailApi } from './mailApi'
import { messagesApi } from './messagesApi'

/** Unread counts for both halves of the Inbox, shared by the top bar and the tabs. */
export function useUnread() {
  const mail = useQuery({ queryKey: ['mail-unread'], queryFn: mailApi.unread, refetchInterval: 5000 })
  const messages = useQuery({ queryKey: ['messages-unread'], queryFn: messagesApi.unread, refetchInterval: 5000 })
  return { mail: mail.data?.unread ?? 0, messages: messages.data?.unread ?? 0 }
}
