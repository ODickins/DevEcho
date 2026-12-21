import type { ReactNode } from 'react'
import { Button, Dialog, Flex, IconButton, Tooltip } from '@radix-ui/themes'
import { EnterFullScreenIcon } from '@radix-ui/react-icons'

/** An expand button that opens its children in a large dialog, like the body viewers' one. */
export function ExpandButton({ title, label, children }: { title: string; label: string; children: ReactNode }) {
  return (
    <Dialog.Root>
      <Tooltip content="Open in a dialog">
        <Dialog.Trigger>
          <IconButton size="1" variant="soft" color="gray" aria-label={label}><EnterFullScreenIcon /></IconButton>
        </Dialog.Trigger>
      </Tooltip>
      <Dialog.Content maxWidth="1400px" size="4" aria-describedby={undefined} style={{ height: '90vh', display: 'flex', flexDirection: 'column' }}>
        <Flex justify="between" align="center" mb="3">
          <Dialog.Title mb="0">{title}</Dialog.Title>
          <Dialog.Close><Button variant="soft" color="gray">Close</Button></Dialog.Close>
        </Flex>
        <div style={{ flexGrow: 1, minHeight: 0 }}>{children}</div>
      </Dialog.Content>
    </Dialog.Root>
  )
}
