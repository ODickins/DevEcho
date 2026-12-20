import { useEffect, useRef, useState } from 'react'
import { Text } from '@radix-ui/themes'
import { Pencil1Icon } from '@radix-ui/react-icons'

export const STEP_NAME_MAX = 80

interface Props {
  /** The step's own name, or null when it has none. */
  name: string | null | undefined
  /** Shown when the step has no name: the processor type. */
  fallback: string
  invalid?: boolean
  onChange: (name: string | null) => void
}

/**
 * The step's title. Click it (or focus it and press Enter) to rename the step in place.
 * Enter or clicking away keeps the text, Escape puts back what was there, and an empty name
 * goes back to the processor type.
 */
export function StepTitle({ name, fallback, invalid, onChange }: Props) {
  const [editing, setEditing] = useState(false)
  const [draft, setDraft] = useState('')
  const input = useRef<HTMLInputElement>(null)
  const shown = name?.trim() || fallback

  useEffect(() => {
    if (editing) input.current?.select()
  }, [editing])

  function start() {
    setDraft(name?.trim() ?? '')
    setEditing(true)
  }

  function finish(save: boolean) {
    if (save) {
      const value = draft.trim()
      onChange(value === '' ? null : value)
    }
    setEditing(false)
  }

  if (editing) {
    return (
      <input
        ref={input}
        className="step-title-input"
        value={draft}
        maxLength={STEP_NAME_MAX}
        placeholder={fallback}
        aria-label="Step name"
        style={{ width: `calc(${Math.max(draft.length, fallback.length, 8) + 2}ch + 2 * var(--space-1))` }}
        onChange={(e) => setDraft(e.target.value)}
        onBlur={() => finish(true)}
        onKeyDown={(e) => {
          if (e.key === 'Enter') { e.preventDefault(); finish(true) }
          if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); finish(false) }
        }}
      />
    )
  }

  return (
    <Text
      as="span"
      size="2"
      weight="medium"
      color={invalid ? 'red' : undefined}
      className="step-title"
      role="button"
      tabIndex={0}
      title="Click to rename this step"
      aria-label={`Step name: ${shown}. Click to rename.`}
      onClick={start}
      onKeyDown={(e) => {
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); start() }
      }}
    >
      <span className="step-title-text">{shown}</span>
      <Pencil1Icon className="step-title-icon" aria-hidden />
    </Text>
  )
}
