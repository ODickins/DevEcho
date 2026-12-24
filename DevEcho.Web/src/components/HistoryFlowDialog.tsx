import { useState } from 'react'
import { keepPreviousData, useQuery } from '@tanstack/react-query'
import { Code, Dialog, Flex, SegmentedControl, Spinner, Switch, Text } from '@radix-ui/themes'
import { api, type HistoryFlow, type HistoryFlowChoices } from '../api'
import { CreateFlowForm, FlowNote } from './CreateFlowDialog'
import { ErrorCallout } from './Page'

/** Turns a recorded request into a flow that answers it. The server builds the flow, and leaves secrets out of it. */
export function HistoryFlowDialog({ id, matched, open, onOpenChange }: {
  id: string
  /** A flow answered the request, so its answer can be the starting point. */
  matched: boolean
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  return (
    <Dialog.Root open={open} onOpenChange={onOpenChange}>
      <Dialog.Content maxWidth="560px">
        <Dialog.Title>Create a flow from this request?</Dialog.Title>
        <Dialog.Description size="2" color="gray" mb="4">
          We'll add a flow that answers this request, then open it so you can change it.
        </Dialog.Description>
        <Form id={id} matched={matched} />
      </Dialog.Content>
    </Dialog.Root>
  )
}

/** Mounted each time the dialog opens, so every open starts fresh. */
function Form({ id, matched }: { id: string; matched: boolean }) {
  const [choices, setChoices] = useState<HistoryFlowChoices>({ anyId: false, copyAnswer: matched })
  const draft = useQuery({
    queryKey: ['history-flow', id, choices],
    queryFn: () => api.historyFlow(id, choices),
    placeholderData: keepPreviousData,
    staleTime: 0,
    gcTime: 0,
    retry: false,
  })
  // What was typed wins over our suggestion, until the id switch asks for another one.
  const [typedPath, setTypedPath] = useState<string | null>(null)
  const [keepExample, setKeepExample] = useState(true)

  if (draft.isPending) return <Flex justify="center" p="5"><Spinner size="3" /></Flex>
  if (draft.isError) return <ErrorCallout>{draft.error.message}</ErrorCallout>

  const data = draft.data
  const example = data.flow.exampleRequest
  // Without the example, only the path still has something taken out of it.
  const hidden = keepExample ? data.hiddenInRequest : data.hiddenInRequest.filter((name) => name === 'path')
  return (
    <CreateFlowForm
      flow={keepExample ? data.flow : { ...data.flow, exampleRequest: null }}
      path={typedPath ?? data.flow.pathTemplate}
      onPathChange={setTypedPath}
      busy={draft.isPlaceholderData}
      matchOptions={data.hasIds && (
        <Text as="label" size="2">
          <Flex gap="2" align="center">
            <Switch checked={choices.anyId} onCheckedChange={(anyId) => { setTypedPath(null); setChoices({ ...choices, anyId }) }} />
            Match any id, not only this one
          </Flex>
        </Text>
      )}
      answer={
        <Flex direction="column" gap="2" align="start">
          {data.canCopyAnswer && (
            <SegmentedControl.Root size="1" value={choices.copyAnswer ? 'copy' : 'starter'}
              onValueChange={(value) => setChoices({ ...choices, copyAnswer: value === 'copy' })}>
              <SegmentedControl.Item value="copy">The same answer</SegmentedControl.Item>
              <SegmentedControl.Item value="starter">A simple 200</SegmentedControl.Item>
            </SegmentedControl.Root>
          )}
          <Text size="2">{describeAnswer(data)}</Text>
        </Flex>
      }
    >
      <Text as="label" size="2" mt="4" style={{ display: 'block' }}>
        <Flex gap="2" align="center">
          <Switch checked={keepExample} onCheckedChange={setKeepExample} />
          Keep the request as the flow's example, to use in Test
        </Flex>
      </Text>
      {keepExample && data.exampleNote && <FlowNote>{data.exampleNote}</FlowNote>}
      {hidden.length > 0 && (
        <FlowNote>
          We left these values out, as they are or could be secrets: <Names names={hidden} />
          {keepExample && example?.body && '. Everything else is kept as it was sent, so check it before you share the flow.'}
        </FlowNote>
      )}
      {keepExample && hidden.length === 0 && (example?.body || (example?.query?.length ?? 0) > 0) && (
        <FlowNote>The example keeps the values that were sent. Check them before you share the flow.</FlowNote>
      )}
      {data.secretsInAnswer.length > 0 && (
        <FlowNote color="amber">
          The answer is copied as it was sent, and these look like secrets: <Names names={data.secretsInAnswer} />. Change them before you share the flow.
        </FlowNote>
      )}
      {data.overlap && typedPath === null && (
        <FlowNote color={data.overlap.newFlowFirst ? 'amber' : 'gray'}>
          {data.overlap.newFlowFirst
            ? <>“{data.overlap.name}” matches this request too. The new flow goes first, so “{data.overlap.name}” stops answering it.</>
            : <>“{data.overlap.name}” matches this path too, and still goes first. The new flow answers what it leaves. Raise the new flow's priority to put it first.</>}
        </FlowNote>
      )}
    </CreateFlowForm>
  )
}

function Names({ names }: { names: string[] }) {
  return names.map((name, i) => <span key={name}>{i > 0 && ', '}<Code variant="ghost" style={{ wordBreak: 'break-word' }}>{name}</Code></span>)
}

function describeAnswer(data: HistoryFlow): string {
  const steps = data.flow.branches[0].processors
  const setup = steps[0].settings as { statusCode: number; headers: { name: string; value: string }[] }
  const body = steps.find((s) => s.type === 'scriban-body')
  const contentType = (body?.settings?.contentType as string | undefined) || setup.headers.find((h) => h.name === 'Content-Type')?.value
  const parts = [String(setup.statusCode), ...(contentType ? [contentType] : [])]
  if (!body) return `${parts.join(', ')}, no body`
  return `${parts.join(', ')}, and ${body.settings?.contentType ? 'a small body to change' : 'the same body'}`
}
