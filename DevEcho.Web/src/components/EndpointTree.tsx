import { Badge, Box, Checkbox, Code, Flex, Text } from '@radix-ui/themes'
import { ChevronRightIcon } from '@radix-ui/react-icons'
import * as Collapsible from '@radix-ui/react-collapsible'
import type { OpenApiEndpoint } from '../api'
import { endpointsIn, type EndpointGroup } from '../endpointTree'
import { methodColor } from '../format'

/** How a set of endpoints shows in a checkbox: all, none or some of them picked. */
export function checkedState(endpoints: OpenApiEndpoint[], selected: Set<string>): boolean | 'indeterminate' {
  const count = endpoints.filter((e) => selected.has(e.id)).length
  return count === 0 ? false : count === endpoints.length ? true : 'indeterminate'
}

/** A spec's endpoints in folders. Ticking a folder ticks everything in it. */
export function EndpointTree({ groups, selected, onSelect, isOpen, onOpenChange, taken }: {
  groups: EndpointGroup[]
  selected: Set<string>
  onSelect: (endpoints: OpenApiEndpoint[], on: boolean) => void
  isOpen: (key: string) => boolean
  onOpenChange: (key: string, open: boolean) => void
  /** True when a flow already answers this endpoint's method and path. */
  taken: (endpoint: OpenApiEndpoint) => boolean
}) {
  return groups.map((group) => {
    const all = endpointsIn(group)
    const checked = checkedState(all, selected)
    return (
      <Collapsible.Root key={group.key} open={isOpen(group.key)} onOpenChange={(open) => onOpenChange(group.key, open)}>
        <Flex align="center" gap="3" className="endpoint-row">
          <Checkbox checked={checked} aria-label={`Select everything in ${group.label}`} onCheckedChange={() => onSelect(all, checked !== true)} />
          <Collapsible.Trigger className="endpoint-group">
            <ChevronRightIcon className="endpoint-chevron" />
            <Text size="2" weight="medium" truncate>{group.label}</Text>
            <Text size="1" color="gray">{all.length}</Text>
          </Collapsible.Trigger>
        </Flex>
        <Collapsible.Content>
          <Box className="endpoint-children">
            {group.endpoints.map((endpoint) => (
              <Text key={endpoint.id} as="label" size="2" className="endpoint-row endpoint-leaf">
                <Checkbox checked={selected.has(endpoint.id)} onCheckedChange={(on) => onSelect([endpoint], on === true)} />
                <Badge size="1" variant="soft" color={methodColor(endpoint.method)} className="endpoint-method">{endpoint.method}</Badge>
                <span className="endpoint-text">
                  <Code size="2" variant="ghost" color="gray" highContrast>{endpoint.path}</Code>
                  <Text size="1" color="gray">{endpoint.name}</Text>
                  {endpoint.deprecated && <Badge size="1" color="gray">Deprecated</Badge>}
                  {taken(endpoint) && <Badge size="1" color="amber">Already a flow</Badge>}
                </span>
              </Text>
            ))}
            <EndpointTree groups={group.groups} selected={selected} onSelect={onSelect} isOpen={isOpen} onOpenChange={onOpenChange} taken={taken} />
          </Box>
        </Collapsible.Content>
      </Collapsible.Root>
    )
  })
}
