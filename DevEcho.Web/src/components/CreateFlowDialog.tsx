import { type ReactNode } from 'react'
import { useNavigate } from 'react-router'
import { useMutation, useQueryClient } from '@tanstack/react-query'
import { Box, Button, Callout, Code, DataList, Dialog, Flex, Text, TextField } from '@radix-ui/themes'
import { InfoCircledIcon, PlusIcon } from '@radix-ui/react-icons'
import { ApiError, api, type FlowInput } from '../api'
import { ErrorCallout } from './Page'

/**
 * The inside of a "Create a flow from this" dialog, shared by History and Traffic: the path (which can be changed, as
 * "/" or the admin path can't be mocked), what the flow answers with, and Create, which opens the new flow.
 */
export function CreateFlowForm({ flow, path, onPathChange, answer, matchOptions, busy, children }: {
  flow: FlowInput
  path: string
  onPathChange: (path: string) => void
  /** What the flow answers with. */
  answer: ReactNode
  /** Extra controls under the path. */
  matchOptions?: ReactNode
  /** The flow is being worked out again: hold Create until it's there. */
  busy?: boolean
  /** More rows and notes, above the buttons. */
  children?: ReactNode
}) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const create = useMutation({
    mutationFn: () => api.createFlow({ ...flow, pathTemplate: path.trim() }),
    onSuccess: (created) => {
      queryClient.invalidateQueries({ queryKey: ['flows'] })
      navigate(`/flows/${created.id}`)
    },
  })
  const fieldErrors = create.error instanceof ApiError ? create.error.errors : {}
  const pathError = fieldErrors.pathTemplate?.join(' ')
  const otherErrors = Object.entries(fieldErrors).filter(([key]) => key !== 'pathTemplate').flatMap(([, messages]) => messages)
  const otherError = create.error && (Object.keys(fieldErrors).length > 0
    ? (otherErrors.length > 0 ? otherErrors.join(' ') : null)
    : create.error.message)

  return (
    <>
      <DataList.Root size="2">
        <DataList.Item>
          <DataList.Label minWidth="110px">Matches</DataList.Label>
          <DataList.Value>
            <Flex direction="column" gap="2" width="100%">
              <TextField.Root
                value={path}
                onChange={(e) => { onPathChange(e.target.value); if (create.error) create.reset() }}
                color={pathError ? 'red' : undefined}
                aria-label="Path"
                aria-invalid={!!pathError}
              >
                <TextField.Slot><Code variant="ghost">{flow.method}</Code></TextField.Slot>
              </TextField.Root>
              {pathError && <Text size="1" color="red">{pathError}</Text>}
              {matchOptions}
            </Flex>
          </DataList.Value>
        </DataList.Item>
        <DataList.Item>
          <DataList.Label minWidth="110px">Answers with</DataList.Label>
          <DataList.Value>{answer}</DataList.Value>
        </DataList.Item>
      </DataList.Root>
      {children}
      {otherError && <Box mt="4"><ErrorCallout>{otherError}</ErrorCallout></Box>}
      <Flex gap="3" mt="5" justify="end">
        <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
        <Button color="green" loading={create.isPending} disabled={busy || !path.trim()} onClick={() => create.mutate()}><PlusIcon /> Create flow</Button>
      </Flex>
    </>
  )
}

export function FlowNote({ children, color = 'gray' }: { children: ReactNode; color?: 'gray' | 'amber' }) {
  return (
    <Callout.Root color={color} size="1" mt="4">
      <Callout.Icon><InfoCircledIcon /></Callout.Icon>
      <Callout.Text>{children}</Callout.Text>
    </Callout.Root>
  )
}
