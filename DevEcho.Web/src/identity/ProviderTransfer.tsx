import { Box, Button, Callout, Code, Flex, IconButton, Text } from '@radix-ui/themes'
import { CheckCircledIcon, Cross2Icon, DownloadIcon, ExclamationTriangleIcon } from '@radix-ui/react-icons'
import type { ProviderExport } from './identityApi'

/** The bar over the table while selecting: count, select all, export, and a way out. */
export function ProviderSelectionBar({ count, total, onSelectAll, onClear, onExport, exporting, onDone }: {
  count: number
  total: number
  onSelectAll: () => void
  onClear: () => void
  onExport: () => void
  exporting: boolean
  onDone: () => void
}) {
  return (
    <Box className="selection-bar" role="toolbar" aria-label="Selected providers">
      <Flex gap="3" align="center" justify="between" wrap="wrap">
        <Flex gap="3" align="center" wrap="wrap">
          <Text size="2" weight="medium">{count === 0 ? 'Tap providers to select them' : `${count} selected`}</Text>
          {count < total && <Button variant="ghost" size="2" onClick={onSelectAll}>Select all {total}</Button>}
          {count > 0 && <Button variant="ghost" size="2" color="gray" onClick={onClear}>Deselect all</Button>}
        </Flex>
        <Flex gap="2" align="center" wrap="wrap">
          <Button variant="soft" disabled={count === 0} loading={exporting} onClick={onExport}>
            <DownloadIcon /> Export selected
          </Button>
          <IconButton variant="ghost" color="gray" aria-label="Leave select mode" onClick={onDone}><Cross2Icon /></IconButton>
        </Flex>
      </Flex>
    </Box>
  )
}

/** After an export: where the file went, and whose client secrets are in it. */
export function ProvidersExportedCallout({ file, onClose }: { file: ProviderExport; onClose: () => void }) {
  const { count, fileName, secretApps } = file
  return (
    <Callout.Root color={secretApps.length ? 'amber' : 'green'} variant="surface">
      <Callout.Icon>{secretApps.length ? <ExclamationTriangleIcon /> : <CheckCircledIcon />}</Callout.Icon>
      <Flex direction="column" gap="2" style={{ gridColumn: '2' }}>
        <Flex justify="between" align="start" gap="3">
          <Callout.Text>
            Exported {count} provider{count === 1 ? '' : 's'} to <Code>{fileName}</Code>. Load it with Import, or point{' '}
            <Code>DevEcho__IdentitySeedFile</Code> at it to add {count === 1 ? 'it' : 'them'} when the server starts.
            Signing keys stay here: a copy signs with its own.
          </Callout.Text>
          <IconButton size="1" variant="ghost" color="gray" aria-label="Close" onClick={onClose}><Cross2Icon /></IconButton>
        </Flex>
        {secretApps.length > 0 && (
          <Callout.Text>
            Client secrets are in the file as plain text, so check it before you share or commit it. Apps with one: {secretApps.join(', ')}.
          </Callout.Text>
        )}
      </Flex>
    </Callout.Root>
  )
}
