import type { ReactNode } from 'react'
import { Box, Button, Dialog, Flex } from '@radix-ui/themes'
import { ErrorCallout } from './Page'

/** Asks before something is deleted. Stays open until that went through, so a failure shows where it was asked for. */
export function ConfirmDialog({ title, action, error, busy, onClose, onConfirm, children }: {
  title: string
  action: string
  error?: Error | null
  busy?: boolean
  onClose: () => void
  onConfirm: () => void
  children: ReactNode
}) {
  return (
    <Dialog.Root open onOpenChange={(open) => !open && onClose()}>
      <Dialog.Content maxWidth="440px">
        <Dialog.Title style={{ overflowWrap: 'anywhere' }}>{title}</Dialog.Title>
        <Dialog.Description size="2" style={{ overflowWrap: 'anywhere' }}>{children}</Dialog.Description>
        {error && <Box mt="4"><ErrorCallout>{error.message}</ErrorCallout></Box>}
        <Flex gap="3" mt="5" justify="end">
          <Button variant="soft" color="gray" onClick={onClose}>Cancel</Button>
          <Button color="red" loading={busy} onClick={onConfirm}>{action}</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}
