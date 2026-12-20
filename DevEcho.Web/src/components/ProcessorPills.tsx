import { Button, Flex, Text, Tooltip } from '@radix-ui/themes'
import { DragHandleDots2Icon, LockClosedIcon } from '@radix-ui/react-icons'
import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import {
  closestCenter, DndContext, DragOverlay, KeyboardSensor, PointerSensor, useDraggable, useDroppable, useSensor, useSensors,
  type DragOverEvent, type DragStartEvent,
} from '@dnd-kit/core'
import type { ProcessorStep, ProcessorType } from '../api'

interface Props {
  steps: ProcessorStep[]
  typesByName: Map<string, ProcessorType>
  selected: number
  /** Index of the locked first step (Response Setup), or -1 when there isn't one. */
  lockedIndex: number
  hasErrors: (index: number) => boolean
  onSelect: (index: number) => void
  onReorder: (from: number, to: number) => void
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
export function ProcessorPills({ steps, typesByName, selected, lockedIndex, hasErrors, onSelect, onReorder, children }: Props) {
  const sensors = useSensors(
    // A small distance, so a plain click still selects instead of starting a drag.
    useSensor(PointerSensor, { activationConstraint: { distance: 6 } }),
    useSensor(KeyboardSensor, { keyboardCodes: { start: ['Space'], cancel: ['Escape'], end: ['Space', 'Enter'] } }),
  )
  const [activeId, setActiveId] = useState<string | null>(null)
  const [overId, setOverId] = useState<string | null>(null)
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

  // A step's own name wins; otherwise the processor type's name.
  const typeOf = (step: ProcessorStep) => typesByName.get(step.type)?.name ?? step.type
  const nameOf = (step: ProcessorStep) => step.name?.trim() || typeOf(step)

  return (
    <DndContext sensors={sensors} collisionDetection={closestCenter}
      onDragStart={handleStart} onDragOver={handleOver} onDragEnd={handleEnd} onDragCancel={clear}>
      <Flex gap="2" wrap="wrap" align="center" role="tablist" aria-label="Processors">
        {steps.map((step, i) => (
          <Pill
            key={stepIds[i]}
            id={stepIds[i]}
            index={i}
            name={nameOf(step)}
            title={step.name?.trim() ? `${typeOf(step)}: ${step.name.trim()}` : undefined}
            locked={i === lockedIndex}
            enabled={step.enabled}
            selected={i === selected}
            error={hasErrors(i)}
            placeholder={i === from}
            drop={i === target && target !== from ? (target < from ? 'before' : 'after') : null}
            register={(node) => { if (node) nodes.current.set(stepIds[i], node); else nodes.current.delete(stepIds[i]) }}
            onSelect={() => onSelect(i)}
          />
        ))}
        {children}
      </Flex>
      {/* Portalled to the theme root: a transformed or scrolling ancestor would otherwise offset the floating copy. */}
      {createPortal(<DragOverlay style={{ width: 'auto', height: 'auto' }} dropAnimation={{ duration: 200, easing: 'cubic-bezier(0.2, 0, 0, 1)' }}>
        {from >= 0 && (
          <PillFace index={target >= 0 ? target : from} name={nameOf(steps[from])} locked={false}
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
  locked: boolean
  enabled: boolean
  selected: boolean
  error: boolean
  placeholder: boolean
  drop: 'before' | 'after' | null
  register: (node: HTMLElement | null) => void
  onSelect: () => void
}

function Pill({ id, title, index, name, locked, enabled, selected, error, placeholder, drop, register, onSelect }: PillProps) {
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
  const pill = (
    <PillFace
      ref={setRef}
      {...attributes}
      {...drag.listeners}
      index={index}
      name={name}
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
  if (locked) return <Tooltip content="Response setup always runs first, so it can't be moved.">{pill}</Tooltip>
  return pill
}

interface FaceProps extends Omit<React.ComponentPropsWithoutRef<'button'>, 'color'> {
  index: number
  name: string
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
function PillFace({ index, name, locked, enabled, selected, error, placeholder, dragging, drop, ref, className, ...rest }: FaceProps) {
  const classes = ['proc-pill', placeholder && 'proc-pill-placeholder', drop && `proc-pill-drop-${drop}`, className].filter(Boolean).join(' ')
  return (
    <Button
      ref={ref}
      {...rest}
      role="tab"
      aria-selected={selected}
      size="2"
      radius="full"
      variant={selected ? 'solid' : 'soft'}
      color={error ? 'red' : enabled ? undefined : 'gray'}
      className={classes}
      style={{
        cursor: locked ? 'pointer' : dragging ? 'grabbing' : 'grab',
        boxShadow: dragging ? 'var(--shadow-5)' : undefined,
        opacity: enabled || selected ? 1 : 0.7,
        textDecoration: enabled ? undefined : 'line-through',
      }}
    >
      {locked ? <LockClosedIcon /> : <DragHandleDots2Icon style={{ opacity: 0.6 }} />}
      <Text weight="bold">{index + 1}</Text>
      {name}
    </Button>
  )
}
