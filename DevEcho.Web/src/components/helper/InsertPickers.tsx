import { useMemo, type ReactNode } from 'react'
import { useQuery } from '@tanstack/react-query'
import { Box, Code, Flex, Text } from '@radix-ui/themes'
import { api, type TemplateFunction } from '../../api'
import { groupedOptions } from '../GroupedPicker'
import { OptionPicker } from '../OptionPicker'
import { fakePath } from './helperModel'

/** Every fake value Bogus makes, in the Fake data step's two-step list. onPick gets the catalogue key, e.g. phone.phoneNumber. */
export function FakeValuePicker({ trigger, onPick }: { trigger: ReactNode; onPick: (kind: string) => void }) {
  const types = useQuery({ queryKey: ['processors'], queryFn: api.processors })
  const options = useMemo(() => {
    const kind = types.data?.find((t) => t.type === 'fake-data')?.fields.find((f) => f.key === 'values')?.columns?.find((c) => c.key === 'kind')
    return groupedOptions(kind).map((o) => ({ ...o, keywords: fakePath(o.value) }))
  }, [types.data])
  return (
    <OptionPicker options={options} trigger={trigger} searchPlaceholder={`Search ${options.length} fake values, e.g. phone`}
      onPick={(o) => onPick(o.value)} detailHeight={40}
      renderDetail={(o) => <Code size="2" variant="ghost">{fakePath(o.value)}</Code>} />
  )
}

/** Every function templates can call, with what it does and an example. */
export function FunctionPicker({ trigger, onPick }: { trigger: ReactNode; onPick: (fn: TemplateFunction) => void }) {
  const functions = useQuery({ queryKey: ['template-functions'], queryFn: api.templateFunctions, staleTime: Infinity })
  const byName = useMemo(() => new Map(functions.data?.map((f) => [f.name, f])), [functions.data])
  const options = useMemo(() => (functions.data ?? []).map((f) => ({ value: f.name, label: f.name, group: f.group, keywords: f.summary })), [functions.data])
  return (
    <OptionPicker mono options={options} trigger={trigger} searchPlaceholder={`Search ${options.length} functions, e.g. replace`}
      onPick={(o) => onPick(byName.get(o.value)!)} detailHeight={170}
      renderDetail={(o) => <FunctionDetail fn={byName.get(o.value)!} />} />
  )
}

function FunctionDetail({ fn }: { fn: TemplateFunction }) {
  const extra = fn.parameters.slice(fn.piped ? 1 : 0)
  return (
    <Flex direction="column" gap="2">
      <Text size="2">{fn.summary}</Text>
      {extra.length > 0 && (
        <Text size="1" color="gray">
          Takes {extra.map((p, i) => (
            <span key={p.name}>{i > 0 && ', '}<code>{p.name}</code>{!p.required && ' (optional)'}</span>
          ))}
        </Text>
      )}
      {fn.example && (
        <Box>
          <pre className="code-block picker-example">{fn.example}</pre>
          {fn.output && <Text as="p" size="1" color="gray" mt="1">Gives <code>{fn.output}</code></Text>}
        </Box>
      )}
    </Flex>
  )
}
