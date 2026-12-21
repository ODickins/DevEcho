import { useMemo, useState } from 'react'
import { useNavigate } from 'react-router'
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query'
import { Badge, Box, Button, Callout, Code, Flex, Popover, ScrollArea, Spinner, Text, TextField } from '@radix-ui/themes'
import { ExclamationTriangleIcon, MagnifyingGlassIcon, ReaderIcon } from '@radix-ui/react-icons'
import { api, TemplateConflictError, type FlowTemplate } from '../api'
import { methodColor } from '../format'

/**
 * New from template: pick a category on the left, then a service on the right, or search across all of them.
 * Same two-step shape as the Add processor and Fake data pickers. Picking one creates the flow and opens it.
 */
export function TemplatePicker({ size = '3' }: { size?: '2' | '3' }) {
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const [open, setOpen] = useState(false)
  const [search, setSearch] = useState('')
  const [group, setGroup] = useState('')
  const [conflict, setConflict] = useState<{ template: FlowTemplate; message: string; flowId: string } | null>(null)

  const templates = useQuery({ queryKey: ['flow-templates'], queryFn: api.flowTemplates, enabled: open, staleTime: 60_000 })
  const list = useMemo(() => templates.data ?? [], [templates.data])
  const groups = useMemo(() => {
    const seen = new Map<string, string>()
    for (const t of list) if (!seen.has(t.category)) seen.set(t.category, t.categoryLabel)
    return [...seen].map(([category, label]) => ({ category, label })).sort((a, b) => a.label.localeCompare(b.label))
  }, [list])
  const currentGroup = groups.some((g) => g.category === group) ? group : groups[0]?.category ?? ''

  const term = search.trim().toLowerCase()
  const matches = term
    ? list.filter((t) => [t.name, t.id, t.categoryLabel, t.path, t.description ?? ''].some((v) => v.toLowerCase().includes(term)))
    : list.filter((t) => t.category === currentGroup)

  const create = useMutation({
    mutationFn: ({ template, keepBoth }: { template: FlowTemplate; keepBoth: boolean }) => api.createFromTemplate(template.id, keepBoth),
    onSuccess: async (flow) => {
      await queryClient.invalidateQueries({ queryKey: ['flows'] })
      close()
      navigate(`/flows/${flow.id}`)
    },
    onError: (error, { template }) => {
      if (error instanceof TemplateConflictError) setConflict({ template, message: error.message, flowId: error.flowId })
    },
  })

  const close = () => {
    setOpen(false)
    setSearch('')
    setConflict(null)
    create.reset()
  }
  const pick = (template: FlowTemplate) => {
    if (create.isPending) return
    setConflict(null)
    create.mutate({ template, keepBoth: false })
  }

  return (
    <Popover.Root open={open} onOpenChange={(o) => (o ? setOpen(true) : close())}>
      <Popover.Trigger>
        <Button size={size} variant="soft"><ReaderIcon /> New from template</Button>
      </Popover.Trigger>
      <Popover.Content width="720px" maxWidth="calc(100vw - 24px)" align="end" style={{ overflowX: 'hidden' }}>
        <Flex direction="column" gap="3">
          <Text size="1" color="gray">
            Ready-made mocks of common services. We wrote them from each service's public docs and haven't checked them against the real thing.
          </Text>
          <TextField.Root placeholder={list.length ? `Search ${list.length} templates` : 'Search templates'} value={search} autoFocus
            onChange={(e) => setSearch(e.target.value)}
            onKeyDown={(e) => { if (e.key === 'Enter' && matches.length > 0) pick(matches[0]) }}>
            <TextField.Slot><MagnifyingGlassIcon /></TextField.Slot>
          </TextField.Root>

          {conflict && (
            <Callout.Root color="amber" size="1">
              <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
              <Flex direction="column" gap="2">
                <Callout.Text>{conflict.message} The first flow in the list answers, so the copy wouldn't run until you change one of them.</Callout.Text>
                <Flex gap="2" wrap="wrap">
                  <Button size="1" variant="soft" onClick={() => { const id = conflict.flowId; close(); navigate(`/flows/${id}`) }}>
                    Open the existing flow
                  </Button>
                  <Button size="1" variant="soft" color="gray" loading={create.isPending}
                    onClick={() => create.mutate({ template: conflict.template, keepBoth: true })}>
                    Keep both
                  </Button>
                </Flex>
              </Flex>
            </Callout.Root>
          )}
          {create.isError && !(create.error instanceof TemplateConflictError) && (
            <Callout.Root color="red" size="1">
              <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
              <Callout.Text>{create.error.message}</Callout.Text>
            </Callout.Root>
          )}

          <Flex gap="3" className="processor-picker-body">
            {templates.isPending ? (
              <Flex align="center" justify="center" gap="2" width="100%"><Spinner /><Text size="2" color="gray">Loading templates…</Text></Flex>
            ) : templates.isError ? (
              <Text size="2" color="red" m="2">{templates.error.message}</Text>
            ) : list.length === 0 ? (
              <Text size="2" color="gray" m="2">We didn't find any templates. Check the templates folder setting (DevEcho__TemplatesPath).</Text>
            ) : (
              <>
                {!term && (
                  <Box className="processor-picker-groups">
                    <ScrollArea type="auto" scrollbars="vertical">
                      <Flex direction="column" gap="1" pr="2">
                        {groups.map((g) => (
                          <Button key={g.category} size="2" variant={g.category === currentGroup ? 'soft' : 'ghost'}
                            color={g.category === currentGroup ? undefined : 'gray'} highContrast={g.category !== currentGroup}
                            style={{ justifyContent: 'space-between', margin: 0 }} onClick={() => setGroup(g.category)}>
                            {g.label}
                            <Text size="1" color="gray">{list.filter((t) => t.category === g.category).length}</Text>
                          </Button>
                        ))}
                      </Flex>
                    </ScrollArea>
                  </Box>
                )}
                <Box flexGrow="1" minWidth="0">
                  <ScrollArea type="auto" scrollbars="vertical">
                    <Flex direction="column" gap="1" pr="3">
                      {matches.map((t) => (
                        <Button key={t.id} size="3" variant="ghost" color="gray" highContrast disabled={create.isPending}
                          className="processor-picker-item" onClick={() => pick(t)}>
                          <Flex direction="column" align="start" gap="1" minWidth="0" width="100%">
                            <Flex gap="2" align="center" minWidth="0" width="100%">
                              <Text size="2" weight="medium" truncate>{t.name}</Text>
                              {term && <Text size="1" color="gray">{t.categoryLabel}</Text>}
                              {create.isPending && create.variables?.template.id === t.id && <Spinner size="1" />}
                            </Flex>
                            <Flex gap="2" align="center" minWidth="0" width="100%">
                              <Badge size="1" variant="soft" color={methodColor(t.method)}>{t.method}</Badge>
                              <Code size="1" variant="ghost" color="gray" truncate>{t.path}</Code>
                            </Flex>
                          </Flex>
                        </Button>
                      ))}
                      {matches.length === 0 && <Text size="2" color="gray" m="2">Nothing matches “{search}”.</Text>}
                    </Flex>
                  </ScrollArea>
                </Box>
              </>
            )}
          </Flex>
        </Flex>
      </Popover.Content>
    </Popover.Root>
  )
}
