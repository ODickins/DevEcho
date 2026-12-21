import { useState } from 'react'
import { Button } from '@radix-ui/themes'
import { MixIcon } from '@radix-ui/react-icons'
import type { ProcessorField } from '../../api'
import { useHelperScope } from './HelperScope'
import { TemplateHelperDialog } from './TemplateHelperDialog'

/** The processors whose template gets the helper: the ones that write the response body from a template. */
const HELPED = new Set(['scriban-body'])

/** "Template helper" beside a body template, when the form sits in a flow editor. */
export function TemplateHelperButton({ field, value, onChange }: { field: ProcessorField; value: unknown; onChange: (value: unknown) => void }) {
  const scope = useHelperScope()
  const [open, setOpen] = useState(false)
  const step = scope?.branch.processors[scope.index]
  if (!scope || !step || !HELPED.has(step.type) || field.key !== 'template') return null
  const contentType = typeof step.settings?.contentType === 'string' ? step.settings.contentType : undefined
  return (
    <>
      <Button size="1" variant="soft" onClick={() => setOpen(true)}><MixIcon /> Template helper</Button>
      {open && (
        <TemplateHelperDialog open={open} onOpenChange={setOpen} flow={scope.flow} flowId={scope.flowId}
          branch={scope.branch} index={scope.index} template={typeof value === 'string' ? value : ''}
          contentType={contentType} onApply={onChange} />
      )}
    </>
  )
}
