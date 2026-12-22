import { useEffect, useMemo, useState } from 'react'
import { Badge, Box, Button, Callout, Code, Flex, Heading, ScrollArea, Spinner, Text } from '@radix-ui/themes'
import { CrossCircledIcon, ExclamationTriangleIcon, ReloadIcon } from '@radix-ui/react-icons'
import { api, type TestRequest } from '../api'
import { methodColor, prettyJson } from '../format'
import { CodeEditor } from './code/CodeEditor'
import { isJsonType, languageForContentType } from './code/languages'
import { HeaderTable } from './HeaderTable'
import { toRequest, type Draft } from './TestDialog'

/** The request an example makes, with its templates filled in, a moment after each change. */
export function ExamplePreview({ draft }: { draft: Draft }) {
  const [rendered, setRendered] = useState<TestRequest | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [run, setRun] = useState(0)
  const request = useMemo(() => toRequest(draft), [draft])

  useEffect(() => {
    const controller = new AbortController()
    const timer = setTimeout(() => {
      setBusy(true)
      api.renderExample(request, controller.signal)
        .then((result) => { setRendered(result); setError(null) })
        .catch((e) => { if (!controller.signal.aborted) setError(e instanceof Error ? e.message : String(e)) })
        .finally(() => { if (!controller.signal.aborted) setBusy(false) })
    }, 350)
    return () => { clearTimeout(timer); controller.abort() }
  }, [request, run])

  const query = (rendered?.query ?? []).map((q) => `${encodeURIComponent(q.name)}=${encodeURIComponent(q.value ?? '')}`).join('&')
  const path = rendered?.path ?? ''
  const url = path + (query ? (path.includes('?') ? '&' : '?') + query : '')
  const contentType = rendered?.headers?.find((h) => h.name.toLowerCase() === 'content-type')?.value
  const body = rendered?.body ?? ''
  const json = isJsonType(contentType)
  const badJson = json && body.trim() !== '' && prettyJson(body) === null

  return (
    <Flex direction="column" className="example-pane">
      <Flex justify="between" align="center" gap="3" px="4" style={{ height: 41, flexShrink: 0, borderBottom: '1px solid var(--gray-a5)' }}>
        <Flex align="center" gap="2">
          <Heading as="h3" size="2">What it sends</Heading>
          {busy && <Spinner size="1" />}
        </Flex>
        <Button size="1" variant="soft" color="gray" onClick={() => setRun((n) => n + 1)}><ReloadIcon /> New values</Button>
      </Flex>
      <ScrollArea type="auto" scrollbars="vertical" className="fit-width" style={{ flexGrow: 1 }}>
        <Flex direction="column" gap="4" p="4">
          {error && (
            <Callout.Root size="1" color="red">
              <Callout.Icon><CrossCircledIcon /></Callout.Icon>
              <Callout.Text>{error}{rendered && ' Below is the last request that worked.'}</Callout.Text>
            </Callout.Root>
          )}
          {rendered && (
            <>
              <Flex gap="2" align="start">
                <Badge color={methodColor(draft.method)} variant="soft">{draft.method}</Badge>
                <Code variant="ghost" size="2" style={{ wordBreak: 'break-all' }}>{url}</Code>
              </Flex>
              {rendered.headers.length > 0 && (
                <Box>
                  <Text as="div" size="2" weight="medium" mb="2">Headers</Text>
                  <HeaderTable headers={Object.fromEntries(rendered.headers.map((h) => [h.name, h.value]))} />
                </Box>
              )}
              <Box>
                <Text as="div" size="2" weight="medium" mb="2">Body</Text>
                {body ? (
                  <CodeEditor value={body} language={languageForContentType(contentType)} readOnly minHeight={60} maxHeight={520} label="Rendered body" />
                ) : <Text size="2" color="gray">No body is sent.</Text>}
                {badJson && (
                  <Text as="p" size="1" color="amber" mt="2">
                    <ExclamationTriangleIcon style={{ verticalAlign: 'middle' }} /> This isn't valid JSON. Text values need quotes around them, or to_json.
                  </Text>
                )}
              </Box>
            </>
          )}
        </Flex>
      </ScrollArea>
    </Flex>
  )
}
