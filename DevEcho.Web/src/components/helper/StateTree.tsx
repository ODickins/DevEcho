import { useState } from 'react'
import { Badge, Button, Flex, IconButton, Text, Tooltip } from '@radix-ui/themes'
import { ChevronDownIcon, ChevronRightIcon, LoopIcon } from '@radix-ui/react-icons'
import type { TreeNode } from './helperModel'

/** Paths open when the helper first shows the state. */
const OPEN_AT_START = ['request', 'request.json', 'vars']

/**
 * The state the template sees, as a tree. Clicking a row inserts its path at the cursor; a list's loop button
 * opens the loop builder for it.
 */
export function StateTree({ nodes, searching, onInsert, onLoop }: {
  nodes: TreeNode[]
  /** While searching every match shows, so nothing is folded away. */
  searching: boolean
  onInsert: (node: TreeNode) => void
  onLoop: (node: TreeNode) => void
}) {
  const [open, setOpen] = useState<Set<string>>(() => new Set(OPEN_AT_START))
  const toggle = (path: string) => setOpen((o) => {
    const next = new Set(o)
    if (next.has(path)) next.delete(path)
    else next.add(path)
    return next
  })

  const row = (node: TreeNode, depth: number) => {
    const expanded = searching || open.has(node.path)
    const hasChildren = node.children.length > 0
    return (
      <div key={node.path} role="treeitem" aria-expanded={hasChildren ? expanded : undefined}>
        <Flex align="center" gap="1" style={{ paddingLeft: depth * 16 }}>
          {hasChildren ? (
            <IconButton size="1" variant="ghost" color="gray" className="helper-tree-toggle" onClick={() => toggle(node.path)}
              aria-label={expanded ? `Fold ${node.path}` : `Unfold ${node.path}`}>
              {expanded ? <ChevronDownIcon /> : <ChevronRightIcon />}
            </IconButton>
          ) : <span className="helper-tree-spacer" />}
          <Tooltip content={node.label === 'each item' ? `Inside a loop over ${node.path.replace(/\[0\]$/, '')}, each item` : `Insert ${node.path}`}>
            <Button size="1" variant="ghost" color="gray" className="helper-tree-row" onClick={() => onInsert(node)}>
              <Text className="mono" size="1" weight={depth === 0 ? 'bold' : 'regular'} highContrast>{node.label}</Text>
              {node.kind === 'list' && <Badge size="1" variant="soft">list · {node.count ?? 0}</Badge>}
              {node.kind !== 'list' && node.kind !== 'object' && (
                <Text className="mono helper-tree-preview" size="1" color="gray">{node.preview}</Text>
              )}
              {node.source && <Text size="1" color="gray">{node.source}</Text>}
            </Button>
          </Tooltip>
          {node.kind === 'list' && (
            <Tooltip content="Loop over this list">
              <IconButton size="1" variant="soft" onClick={() => onLoop(node)} aria-label={`Loop over ${node.path}`}>
                <LoopIcon />
              </IconButton>
            </Tooltip>
          )}
        </Flex>
        {hasChildren && expanded && node.children.map((child) => row(child, depth + 1))}
      </div>
    )
  }

  if (nodes.length === 0) return <Text size="2" color="gray">Nothing matches.</Text>
  return <div role="tree" aria-label="State the template can read" className="helper-tree">{nodes.map((n) => row(n, 0))}</div>
}
