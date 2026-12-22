import { useState } from 'react'
import { Button } from '@radix-ui/themes'
import { MixIcon } from '@radix-ui/react-icons'
import { useHelperScope } from './HelperScope'
import { TemplateHelperDialog } from './TemplateHelperDialog'

/** "Template helper" beside a multi-line template. One-line settings have ScribanField's icon instead. */
export function TemplateHelperButton({ label, field, value, contentType, onChange }: {
  label: string
  field?: string
  value: string
  contentType?: string
  onChange: (value: string) => void
}) {
  const scope = useHelperScope()
  const [open, setOpen] = useState(false)
  return (
    <>
      <Button size="1" variant="soft" onClick={() => setOpen(true)}><MixIcon /> Template helper</Button>
      {open && (
        <TemplateHelperDialog open={open} onOpenChange={setOpen} scope={scope} label={label} field={field}
          template={value} contentType={contentType} onApply={onChange} />
      )}
    </>
  )
}
