import { Badge, Button, Flex, IconButton, Text, Tooltip } from '@radix-ui/themes'
import { ChevronDownIcon, ChevronRightIcon, DragHandleDots2Icon, LockClosedIcon } from '@radix-ui/react-icons'
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import {
  closestCenter, DndContext, DragOverlay, KeyboardSensor, PointerSensor, useDraggable, useDroppable, useSensor, useSensors,
  type DragOverEvent, type DragStartEvent,
} from '@dnd-kit/core'
import { RightClickMenu, type MenuEntry } from './ActionMenu'
import { BREAKPOINT, SECTION, TODO, type ProcessorStep, type ProcessorType } from '../api'

/** Steps whose pill looks different: a Section heads the pills after it, a To do is amber, a Breakpoint has a red dot. */
type PillKind = 'section' | 'todo' | 'breakpoint' | undefined

const kindOf = (step: ProcessorStep): PillKind =>
  step.type === SECTION ? 'section' : step.type === TODO ? 'todo' : step.type === BREAKPOINT ? 'breakpoint' : undefined

/**
 * For each step, the index of the Section it sits under (the nearest one before it), or -1.
 * A section's own entry is -1, so folding it never hides itself.
 */
export function sectionOf(steps: ProcessorStep[]): number[] {
  let current = -1
  return steps.map((step, i) => {
    if (step.type === SECTION) {
      current = i
      return -1
    }
    return current
  })
}

interface Props {
  steps: ProcessorStep[]
  typesByName: Map<string, ProcessorType>
  selected: number
  /** Index of the locked first step (Response Setup), or -1 when there isn't one. */
  lockedIndex: number
  hasErrors: (index: number) => boolean
  onSelect: (index: number) => void
  onReorder: (from: number, to: number) => void
  /** What right-clicking a pill offers. */
  menuFor: (index: number) => MenuEntry[]
  /** Rendered after the last pill, e.g. the Add processor menu. */
  children?: ReactNode
}

// Stable ids per step object, so a pill keeps its DOM node when the order changes (needed for the slide animation).
const ids = new WeakMap<object, string>()
let nextId = 0
const idFor = (step: ProcessorStep) => {
  let id = ids.get(step)
  if (!id) ids.set(step, (id = `step-${nextId++}`))
  return id
}

/**
 * One pill per processor, in run order. Click a pill to open it. Drag a pill to move it: the others stay put,
 * its old place stays empty and a bar shows where it will land; on drop everything slides into place.
 */
export function ProcessorPills({ steps, typesByName, selected, lockedIndex, hasErrors, onSelect, onReorder, menuFor, children }: Props) {
  const sensors = useSensors(
    // A small distance, so a plain click still selects instead of starting a drag.
    useSensor(PointerSensor, { activationConstraint: { distance: 6 } }),
    useSensor(KeyboardSensor, { keyboardCodes: { start: ['Space'], cancel: ['Escape'], end: ['Space', 'Enter'] } }),
  )
  const [activeId, setActiveId] = useState<string | null>(null)
  const [overId, setOverId] = useState<string | null>(null)
  // Folded sections, by step id. Only for this editor session: folding doesn't change the flow.
  const [folded, setFolded] = useState<Set<string>>(new Set())
  const nodes = useRef(new Map<string, HTMLElement>())
  const before = useRef<Map<string, DOMRect> | null>(null)
  const dropped = useRef<string | null>(null)

  const stepIds = steps.map(idFor)
  const from = activeId ? stepIds.indexOf(activeId) : -1
  const overIndex = overId ? stepIds.indexOf(overId) : -1
  const target = from >= 0 && overIndex >= 0 ? Math.max(overIndex, lockedIndex + 1) : -1

  // FLIP: after a drop, each pill starts where it was and slides to its new place.
  useLayoutEffect(() => {
    const old = before.current
    if (!old) return
    before.current = null
    for (const [id, node] of nodes.current) {
      const was = old.get(id)
      if (!was || id === dropped.current) continue
      const now = node.getBoundingClientRect()
      const dx = was.left - now.left
      const dy = was.top - now.top
      if (dx || dy) {
        node.animate([{ transform: `translate(${dx}px, ${dy}px)` }, { transform: 'translate(0, 0)' }],
          { duration: 220, easing: 'cubic-bezier(0.2, 0, 0, 1)' })
      }
    }
  })

  const clear = () => {
    setActiveId(null)
    setOverId(null)
  }
  const handleStart = ({ active }: DragStartEvent) => setActiveId(String(active.id))
  const handleOver = ({ over }: DragOverEvent) => setOverId(over ? String(over.id) : null)
  const handleEnd = () => {
    if (from >= 0 && target >= 0 && target !== from) {
      before.current = new Map([...nodes.current].map(([id, node]) => [id, node.getBoundingClientRect()]))
      dropped.current = activeId
      onReorder(from, target)
    }
    clear()
  }

  // A step's own name wins; otherwise a section's title, then the processor type's name.
  const typeOf = (step: ProcessorStep) => typesByName.get(step.type)?.name ?? step.type
  const titleOf = (step: ProcessorStep) =>
    step.type === SECTION && typeof step.settings?.title === 'string' ? step.settings.title.trim() : ''
  const nameOf = (step: ProcessorStep) => step.name?.trim() || titleOf(step) || typeOf(step)

  const sections = sectionOf(steps)
  // The open step stays visible even inside a folded section (Previous / Next can land there).
  const hidden = (i: number) => sections[i] >= 0 && folded.has(stepIds[sections[i]]) && i !== selected
  const hiddenUnder = (i: number) => sections.filter((s, j) => s === i && j !== selected).length
  const toggleFold = (id: string) => setFolded((was) => {
    const next = new Set(was)
    if (next.has(id)) next.delete(id)
    else next.add(id)
    return next
  })

  return (
    <DndContext sensors={sensors} collisionDetection={closestCenter}
      onDragStart={handleStart} onDragOver={handleOver} onDragEnd={handleEnd} onDragCancel={clear}>
      <Flex gap="2" wrap="wrap" align="center" role="tablist" aria-label="Processors">
        {steps.map((step, i) => {
          if (hidden(i)) return null
          const kind = kindOf(step)
          const pill = (
            <Pill
              key={stepIds[i]}
              id={stepIds[i]}
              index={i}
              name={nameOf(step)}
              kind={kind}
              title={nameOf(step) !== typeOf(step) ? `${typeOf(step)}: ${nameOf(step)}` : undefined}
              locked={i === lockedIndex}
              enabled={step.enabled}
              selected={i === selected}
              error={hasErrors(i)}
              placeholder={i === from}
              drop={i === target && target !== from ? (target < from ? 'before' : 'after') : null}
              register={(node) => { if (node) nodes.current.set(stepIds[i], node); else nodes.current.delete(stepIds[i]) }}
              onSelect={() => onSelect(i)}
              menu={() => menuFor(i)}
            />
          )
          if (kind !== 'section') return pill
          const isFolded = folded.has(stepIds[i])
          const count = hiddenUnder(i)
          return (
            <Flex key={stepIds[i]} gap="1" align="center" className="proc-section">
              {pill}
              {sections.some((s) => s === i) && (
                <Tooltip content={isFolded ? 'Show the steps in this section' : 'Hide the steps in this section'}>
                  <IconButton size="1" variant="ghost" color="gray" aria-expanded={!isFolded}
                    aria-label={isFolded ? `Show the steps in ${nameOf(step)}` : `Hide the steps in ${nameOf(step)}`}
                    onClick={() => toggleFold(stepIds[i])}>
                    {isFolded ? <ChevronRightIcon /> : <ChevronDownIcon />}
                  </IconButton>
                </Tooltip>
              )}
              {isFolded && count > 0 && (
                <Badge size="1" color="gray" variant="soft" radius="full">{count} hidden</Badge>
              )}
            </Flex>
          )
        })}
        {children}
      </Flex>
      {/* Portalled to the theme root: a transformed or scrolling ancestor would otherwise offset the floating copy. */}
      {createPortal(<DragOverlay style={{ width: 'auto', height: 'auto' }} dropAnimation={{ duration: 200, easing: 'cubic-bezier(0.2, 0, 0, 1)' }}>
        {from >= 0 && (
          <PillFace index={target >= 0 ? target : from} name={nameOf(steps[from])} kind={kindOf(steps[from])} locked={false}
            enabled={steps[from].enabled} selected error={hasErrors(from)} dragging />
        )}
      </DragOverlay>, document.querySelector('.radix-themes') ?? document.body)}
    </DndContext>
  )
}

interface PillProps {
  id: string
  /** Hover text: the processor type, when the step has its own name. */
  title?: string
  index: number
  name: string
  kind: PillKind
  locked: boolean
  enabled: boolean
  selected: boolean
  error: boolean
  placeholder: boolean
  drop: 'before' | 'after' | null
  register: (node: HTMLElement | null) => void
  onSelect: () => void
  menu: () => MenuEntry[]
}

function Pill({ id, title, index, name, kind, locked, enabled, selected, error, placeholder, drop, register, onSelect, menu }: PillProps) {
  const drag = useDraggable({ id, disabled: locked })
  const dropZone = useDroppable({ id })
  const setRef = (node: HTMLButtonElement | null) => {
    drag.setNodeRef(node)
    dropZone.setNodeRef(node)
    register(node)
  }
  // The locked pill can't be dragged, but it can still be opened, so it isn't marked disabled.
  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  const { 'aria-disabled': _disabled, ...attributes } = drag.attributes
  const face = (
    <PillFace
      ref={setRef}
      {...attributes}
      {...drag.listeners}
      index={index}
      name={name}
      kind={kind}
      locked={locked}
      enabled={enabled}
      selected={selected}
      error={error}
      placeholder={placeholder}
      drop={drop}
      onClick={onSelect}
      title={title}
    />
  )
  return (
    <RightClickMenu entries={menu}>
      {locked ? (
        // The tooltip doesn't pass props on, so the menu needs an element of its own.
        <span role="presentation" className="proc-pill-slot" style={{ display: 'inline-flex' }}>
          <Tooltip content="Response setup always runs first, so it can't be moved.">{face}</Tooltip>
        </span>
      ) : face}
    </RightClickMenu>
  )
}

interface FaceProps extends Omit<React.ComponentPropsWithoutRef<'button'>, 'color'> {
  index: number
  name: string
  kind?: PillKind
  locked: boolean
  enabled: boolean
  selected: boolean
  error: boolean
  placeholder?: boolean
  dragging?: boolean
  drop?: 'before' | 'after' | null
  ref?: React.Ref<HTMLButtonElement>
}

/** How a pill looks; used both in the row and for the copy that follows the pointer while dragging. */
function PillFace({ index, name, kind, locked, enabled, selected, error, placeholder, dragging, drop, ref, className, style, ...rest }: FaceProps) {
  const classes = ['proc-pill', placeholder && 'proc-pill-placeholder', drop && `proc-pill-drop-${drop}`, className].filter(Boolean).join(' ')
  return (
    <Button
      ref={ref}
      {...rest}
      role="tab"
      aria-selected={selected}
      size="2"
      radius="full"
      variant={selected ? 'solid' : kind === 'section' ? 'outline' : 'soft'}
      color={error ? 'red' : !enabled ? 'gray' : kind === 'todo' ? 'amber' : kind === 'section' ? 'gray' : undefined}
      highContrast={kind === 'section' && !selected && enabled && !error}
      className={classes}
      style={{
        ...style,
        cursor: locked ? 'pointer' : dragging ? 'grabbing' : 'grab',
        boxShadow: dragging ? 'var(--shadow-5)' : undefined,
        opacity: enabled || selected ? 1 : 0.7,
        textDecoration: enabled ? undefined : 'line-through',
      }}
    >
      {locked ? <LockClosedIcon /> : <DragHandleDots2Icon style={{ opacity: 0.6 }} />}
      <Text weight="bold">{index + 1}</Text>
      {kind === 'breakpoint' && <span className="proc-pill-breakpoint" aria-label="Breakpoint" />}
      {name}
    </Button>
  )
}
