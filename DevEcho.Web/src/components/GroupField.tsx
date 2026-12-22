import { useState } from 'react'
import { useQuery } from '@tanstack/react-query'
import { IconButton, Select, TextField } from '@radix-ui/themes'
import { Cross2Icon } from '@radix-ui/react-icons'
import { api } from '../api'

/** The server's limit on a group's name. */
export const MAX_GROUP_NAME = 100

const NONE = 'none'
const NEW = 'new'
// Names go behind a prefix, so a group called "none" or "new" stays a group.
const PREFIX = 'group:'

/**
 * Pick a group by name, or type a new one. Groups are made when the flows are saved.
 * '' is "No group"; null is nothing chosen yet, such as a new group without a name.
 */
export function GroupField({ id, value, onChange, onBlur }: {
  id?: string
  value: string | null
  onChange: (name: string | null) => void
  onBlur?: () => void
}) {
  const groups = useQuery({ queryKey: ['flows', 'groups'], queryFn: api.flowGroups })
  const [typing, setTyping] = useState(false)
  // What was picked before "New group…", to go back to.
  const [before, setBefore] = useState<string | null>(null)
  const names = (groups.data ?? []).map((g) => g.name)
  const current = names.find((n) => n.toLowerCase() === (value ?? '').trim().toLowerCase()) ?? value

  if (typing) {
    return (
      <TextField.Root id={id} value={value ?? ''} placeholder="Group name" maxLength={MAX_GROUP_NAME} autoFocus aria-label="New group name"
        onChange={(e) => onChange(e.target.value.trim() ? e.target.value : null)} onBlur={onBlur}>
        <TextField.Slot side="right">
          <IconButton size="1" variant="ghost" color="gray" type="button" aria-label="Go back to picking a group"
            onClick={() => { setTyping(false); onChange(before) }}>
            <Cross2Icon />
          </IconButton>
        </TextField.Slot>
      </TextField.Root>
    )
  }

  return (
    <Select.Root value={current === null ? '' : current ? PREFIX + current : NONE}
      onValueChange={(v) => {
        if (v === NEW) {
          setBefore(value)
          setTyping(true)
        }
        onChange(v === NEW ? null : v === NONE ? '' : v.slice(PREFIX.length))
      }}>
      <Select.Trigger id={id} placeholder="Pick a group" aria-label="Group" style={{ width: '100%' }} />
      <Select.Content position="popper"
        // Closing hands focus back to the trigger, which has just been swapped for the text box.
        onCloseAutoFocus={(e) => e.preventDefault()}>
        <Select.Item value={NONE}>No group</Select.Item>
        {current && !names.includes(current) && <Select.Item value={PREFIX + current}>{current} (new)</Select.Item>}
        {names.map((n) => <Select.Item key={n} value={PREFIX + n}>{n}</Select.Item>)}
        <Select.Separator />
        <Select.Item value={NEW}>New group…</Select.Item>
      </Select.Content>
    </Select.Root>
  )
}
