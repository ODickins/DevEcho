import { useRef, useState, type MouseEvent, type PointerEvent, type ReactElement, type ReactNode } from 'react'
import { Link, useHref, type To } from 'react-router'
import { ContextMenu, DropdownMenu, IconButton } from '@radix-ui/themes'
import { DotsHorizontalIcon, EnterIcon, OpenInNewWindowIcon } from '@radix-ui/react-icons'

export interface MenuAction {
  label: string
  icon?: ReactNode
  color?: 'red'
  disabled?: boolean
  onSelect?: () => void
  /** Opens a page of ours instead of running onSelect. */
  to?: To
  /** Passed to that page, as with a link's state. */
  state?: unknown
  /** Saves this address as a file instead of running onSelect. */
  download?: string
}

/** What a menu lists. Falsy entries are left out, so an action that doesn't apply can be written as `applies && {...}`. */
export type MenuEntry = MenuAction | { note: string } | 'separator' | false | null | undefined

/** Drops what doesn't apply, and separators left at an end or next to each other. */
function tidy(entries: MenuEntry[]) {
  const kept = entries.filter((e) => !!e)
  return kept.filter((e, i) => e !== 'separator' || (i > 0 && kept.slice(i + 1).some((next) => next !== 'separator') && kept[i - 1] !== 'separator'))
}

type MenuParts = Pick<typeof ContextMenu, 'Item' | 'Label' | 'Separator'>

function Entries({ parts: Menu, entries }: { parts: MenuParts; entries: MenuEntry[] }) {
  return tidy(entries).map((entry, i) => {
    if (entry === 'separator') return <Menu.Separator key={i} />
    if ('note' in entry) return <Menu.Label key={i}>{entry.note}</Menu.Label>
    const { label, icon, color, disabled, onSelect, to, state, download } = entry
    const content = <>{icon} {label}</>
    const link = to !== undefined ? <Link to={to} state={state}>{content}</Link> : download ? <a href={download} download>{content}</a> : null
    return (
      <Menu.Item key={label} color={color} disabled={disabled} onSelect={onSelect} asChild={!!link}>
        {link ?? content}
      </Menu.Item>
    )
  })
}

/** Rendered only while the menu is open, so a long list of rows doesn't build a menu for each. */
function LazyEntries({ entries }: { entries: () => MenuEntry[] }) {
  return <Entries parts={ContextMenu} entries={entries()} />
}

/** The ⋯ button and its menu. */
export function MoreMenu({ label, size, entries }: { label: string; size?: '2' | '3'; entries: MenuEntry[] }) {
  return (
    <DropdownMenu.Root>
      <DropdownMenu.Trigger>
        <IconButton variant="ghost" color="gray" size={size} aria-label={label}><DotsHorizontalIcon /></IconButton>
      </DropdownMenu.Trigger>
      <DropdownMenu.Content align="end"><Entries parts={DropdownMenu} entries={entries} /></DropdownMenu.Content>
    </DropdownMenu.Root>
  )
}

const TYPING = 'input, textarea, select, [contenteditable="true"], .monaco-editor'

/** Selected text under the pointer: the browser's menu is the one with Copy and Search. */
function onSelectedText(target: Element) {
  const selection = window.getSelection()
  return !!selection && !selection.isCollapsed && selection.containsNode(target, true)
}

/**
 * Right-click (or hold, on a touch screen, or press the menu key) on the child to get these actions. They must all be
 * reachable another way too. The browser's own menu stays on text boxes, selected text and links that go somewhere else,
 * and Shift + right-click always opens it.
 */
export function RightClickMenu({ entries, to, state, hideOpen, children }: {
  entries: () => MenuEntry[]
  /** The page the child opens. Adds "Open in new tab", and links to it get our menu instead of the browser's. */
  to?: To
  state?: unknown
  /** Leaves "Open" and "Open in new tab" out, for when clicking the child does something else. */
  hideOpen?: boolean
  /** One element that takes a ref and passes on the props it's given. */
  children: ReactElement
}) {
  const [open, setOpen] = useState(false)
  const href = useHref(to ?? '')
  // Set by the press or right-click that comes just before our menu would open.
  const keepBrowserMenu = useRef(false)
  // Read when the button goes down: on macOS the right-click itself then selects the word under it.
  const pressedSelection = useRef(false)

  const belongsToBrowser = (target: Element) => {
    if (target.closest(TYPING)) return true
    const link = target.closest('a[href]')
    return !!link && (to === undefined || link.getAttribute('href') !== href)
  }
  const onPress = (e: PointerEvent) => {
    const target = e.target as Element
    pressedSelection.current = (e.button === 2 || e.ctrlKey) && onSelectedText(target)
    keepBrowserMenu.current = pressedSelection.current || belongsToBrowser(target)
  }
  const onRightClick = (e: MouseEvent) => {
    const target = e.target as Element
    // Shift + F10 is the keyboard's way to ask for our menu, so Shift only counts with the mouse.
    keepBrowserMenu.current = (e.shiftKey && e.button === 2) || pressedSelection.current || belongsToBrowser(target)
    pressedSelection.current = false
    // Stops Radix from seeing the event, and so from replacing the browser's menu.
    if (keepBrowserMenu.current) e.stopPropagation()
  }

  return (
    <ContextMenu.Root open={open} onOpenChange={(next) => setOpen(next && !keepBrowserMenu.current)}>
      <ContextMenu.Trigger data-right-click="" data-menu-open={open || undefined}
        onPointerDownCapture={onPress} onContextMenuCapture={onRightClick}>
        {children}
      </ContextMenu.Trigger>
      <ContextMenu.Content>
        <LazyEntries entries={() => (to === undefined || hideOpen ? entries() : [
          { label: 'Open', icon: <EnterIcon />, to, state },
          { label: 'Open in new tab', icon: <OpenInNewWindowIcon />, onSelect: () => { window.open(href, '_blank', 'noopener') } },
          'separator',
          ...entries(),
        ])} />
      </ContextMenu.Content>
    </ContextMenu.Root>
  )
}

export const copyText = (text: string) => { void navigator.clipboard?.writeText(text) }
