import { useState } from 'react'
import { IconButton, TextField, Tooltip } from '@radix-ui/themes'
import { MixIcon } from '@radix-ui/react-icons'
import { useHelperScope } from './HelperScope'
import { TemplateHelperDialog } from './TemplateHelperDialog'

/**
 * A text box whose value is a Scriban template or expression. The icon at its end opens the template helper, with a
 * live preview. Works anywhere: inside a flow the helper runs the steps before, elsewhere it has helpers and fake data.
 */
export function ScribanField({ value, onChange, label, field, placeholder, block, expression, contentType, size = '2' }: {
  value: string
  onChange: (value: string) => void
  /** Names the box for screen readers and titles the helper. */
  label: string
  /** The setting's key, e.g. "url" or "rules.reply". */
  field?: string
  placeholder?: string
  /** The value may run over several lines (a body in a table row). */
  block?: boolean
  expression?: boolean
  contentType?: string
  size?: '2' | '3'
}) {
  const scope = useHelperScope()
  const [open, setOpen] = useState(false)
  // A text box drops line breaks as soon as someone types in it, so a value with several lines is edited in the helper.
  const lines = /[\r\n]/.test(value)
  return (
    <>
      <TextField.Root size={size} value={lines ? value.replace(/\s*[\r\n]+\s*/g, ' ') : value} readOnly={lines}
        placeholder={placeholder} aria-label={label} spellCheck={false} style={{ fontFamily: 'var(--code-font-family)' }}
        title={lines ? 'This has several lines. Click to edit it.' : undefined}
        onClick={lines ? () => setOpen(true) : undefined}
        onChange={(e) => onChange(e.target.value)}>
        <TextField.Slot side="right">
          <Tooltip content="Open in the template helper">
            <IconButton type="button" size="1" variant="ghost" color="gray" aria-label={`Open ${label} in the template helper`}
              onClick={(e) => { e.stopPropagation(); setOpen(true) }}>
              <MixIcon />
            </IconButton>
          </Tooltip>
        </TextField.Slot>
      </TextField.Root>
      {open && (
        <TemplateHelperDialog open={open} onOpenChange={setOpen} scope={scope} label={label} field={field} template={value}
          singleLine={!block && !lines} expression={expression} contentType={contentType ?? (block ? undefined : 'text/plain')} onApply={onChange} />
      )}
    </>
  )
}
