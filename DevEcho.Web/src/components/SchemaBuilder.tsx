import { useState } from 'react'
import { useParams } from 'react-router'
import { Button, Callout, Dialog, Flex, Switch, Text } from '@radix-ui/themes'
import { MagicWandIcon } from '@radix-ui/react-icons'
import { api, historyBodyUrl } from '../api'
import { CodeEditor } from './code/CodeEditor'
import { prettyJson } from '../format'

type Schema = Record<string, unknown>

const FORMATS: [string, RegExp][] = [
  ['date-time', /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d+)?)?(Z|[+-]\d{2}:?\d{2})?$/],
  ['date', /^\d{4}-\d{2}-\d{2}$/],
  ['uuid', /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i],
  ['email', /^[^@\s]+@[^@\s]+\.[^@\s]+$/],
  ['uri', /^https?:\/\/\S+$/],
]

/** Works out a JSON schema from one sample value: types, nested objects, array items and (optionally) required fields. */
export function inferSchema(value: unknown, requireAll: boolean): Schema {
  if (value === null) return {}
  if (Array.isArray(value)) {
    const items = value.map((v) => inferSchema(v, requireAll))
    return items.length === 0 ? { type: 'array' } : { type: 'array', items: items.reduce(mergeSchemas) }
  }
  switch (typeof value) {
    case 'string': {
      const format = FORMATS.find(([, re]) => re.test(value))?.[0]
      return format ? { type: 'string', format } : { type: 'string' }
    }
    case 'number':
      return { type: Number.isInteger(value) ? 'integer' : 'number' }
    case 'boolean':
      return { type: 'boolean' }
    case 'object': {
      const entries = Object.entries(value as Record<string, unknown>)
      const schema: Schema = {
        type: 'object',
        properties: Object.fromEntries(entries.map(([k, v]) => [k, inferSchema(v, requireAll)])),
      }
      // A null in the sample says the field can be missing, so it isn't required.
      const required = requireAll ? entries.filter(([, v]) => v !== null).map(([k]) => k) : []
      if (required.length > 0) schema.required = required
      return schema
    }
    default:
      return {}
  }
}

/** Combines the schemas of array items: shared fields stay required, differing types become a list of types. */
function mergeSchemas(a: Schema, b: Schema): Schema {
  if (JSON.stringify(a) === JSON.stringify(b)) return a
  if (a.type === 'object' && b.type === 'object') {
    const pa = (a.properties ?? {}) as Record<string, Schema>
    const pb = (b.properties ?? {}) as Record<string, Schema>
    const keys = [...new Set([...Object.keys(pa), ...Object.keys(pb)])]
    const properties = Object.fromEntries(keys.map((k) => [k, pa[k] && pb[k] ? mergeSchemas(pa[k], pb[k]) : pa[k] ?? pb[k]]))
    const ra = (a.required ?? []) as string[]
    const rb = new Set((b.required ?? []) as string[])
    const required = ra.filter((k) => rb.has(k))
    return required.length > 0 ? { type: 'object', properties, required } : { type: 'object', properties }
  }
  if (a.type === 'array' && b.type === 'array') {
    if (!a.items) return b
    if (!b.items) return a
    return { type: 'array', items: mergeSchemas(a.items as Schema, b.items as Schema) }
  }
  if ((a.type === 'integer' && b.type === 'number') || (a.type === 'number' && b.type === 'integer')) return { type: 'number' }
  if (a.type === 'string' && b.type === 'string') return { type: 'string' }
  const types = [...new Set([a.type, b.type].flat().filter(Boolean))]
  return types.length > 0 ? { type: types } : {}
}

/** "Build from a sample" button: paste a JSON payload (or take the last request's body) and get a schema to edit. */
export function SchemaBuilder({ onBuild }: { onBuild: (schema: string) => void }) {
  const { flowId } = useParams()
  const [open, setOpen] = useState(false)
  const [sample, setSample] = useState('')
  const [requireAll, setRequireAll] = useState(true)
  const [error, setError] = useState<string | null>(null)
  const [loading, setLoading] = useState(false)

  const useLastRequest = async () => {
    setError(null)
    setLoading(true)
    try {
      const page = await api.history({ flowId: flowId && flowId !== 'new' ? flowId : undefined, take: 20 })
      const withBody = page.items.find((h) => h.kind === 'request' && h.method !== 'GET')
      if (!withBody) {
        setError(flowId && flowId !== 'new' ? "This flow hasn't received a request with a body yet." : 'No request with a body in History yet.')
        return
      }
      const res = await fetch(historyBodyUrl(withBody.id, 'request'))
      const text = await res.text()
      const pretty = prettyJson(text)
      if (pretty !== null) {
        setSample(pretty)
      } else {
        setError(`The last request (${withBody.method} ${withBody.path}) didn't have a JSON body.`)
      }
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e))
    } finally {
      setLoading(false)
    }
  }

  const build = () => {
    try {
      const schema = { $schema: 'https://json-schema.org/draft/2020-12/schema', ...inferSchema(JSON.parse(sample), requireAll) }
      onBuild(JSON.stringify(schema, null, 2))
      setOpen(false)
    } catch (e) {
      setError(`That isn't valid JSON yet: ${e instanceof Error ? e.message : String(e)}`)
    }
  }

  return (
    <Dialog.Root open={open} onOpenChange={(o) => { setOpen(o); setError(null) }}>
      <Dialog.Trigger>
        <Button size="1" variant="soft"><MagicWandIcon /> Build from a sample</Button>
      </Dialog.Trigger>
      <Dialog.Content maxWidth="760px">
        <Dialog.Title>Build a schema from a sample</Dialog.Title>
        <Dialog.Description size="2" color="gray" mb="4">
          Paste a JSON body your API should accept. We work out the types, nested objects and array items, and you can edit the schema afterwards.
        </Dialog.Description>
        <Flex direction="column" gap="3">
          <CodeEditor value={sample} language="json" minHeight={260} maxHeight={420} label="Sample JSON" onChange={setSample} />
          <Flex justify="between" align="center" gap="3" wrap="wrap">
            <Text as="label" size="2">
              <Flex gap="2" align="center">
                <Switch checked={requireAll} onCheckedChange={setRequireAll} />
                Every field in the sample is required
              </Flex>
            </Text>
            <Button variant="soft" color="gray" loading={loading} onClick={useLastRequest}>Use last request</Button>
          </Flex>
          {error && <Callout.Root color="red" size="1"><Callout.Text>{error}</Callout.Text></Callout.Root>}
        </Flex>
        <Flex gap="3" justify="end" mt="5">
          <Dialog.Close><Button variant="soft" color="gray">Cancel</Button></Dialog.Close>
          <Button disabled={sample.trim() === ''} onClick={build}>Replace schema</Button>
        </Flex>
      </Dialog.Content>
    </Dialog.Root>
  )
}
