import type { OpenApiEndpoint } from './api'

/** A folder in the endpoint tree: a tag, or a stretch of path. */
export interface EndpointGroup {
  /** Unique in the tree, and the same after a search, so open folders stay open. */
  key: string
  label: string
  groups: EndpointGroup[]
  endpoints: OpenApiEndpoint[]
}

export type TreeKind = 'tag' | 'path'

const NO_TAG = 'No tag'

/** Every endpoint in a folder, at any depth. */
export function endpointsIn(group: EndpointGroup): OpenApiEndpoint[] {
  return [...group.endpoints, ...group.groups.flatMap(endpointsIn)]
}

export function buildTree(endpoints: OpenApiEndpoint[], kind: TreeKind): EndpointGroup[] {
  return kind === 'tag' ? byTag(endpoints) : byPath(endpoints)
}

/** One folder per tag, in the order the spec first uses them, with untagged endpoints last. */
function byTag(endpoints: OpenApiEndpoint[]): EndpointGroup[] {
  const groups = new Map<string, EndpointGroup>()
  for (const endpoint of endpoints) {
    const label = endpoint.tag ?? NO_TAG
    if (!groups.has(label)) groups.set(label, { key: `tag:${label}`, label, groups: [], endpoints: [] })
    groups.get(label)!.endpoints.push(endpoint)
  }
  return [...groups.values()].sort((a, b) => Number(a.label === NO_TAG) - Number(b.label === NO_TAG))
}

/** Folders by path segment. A folder that only holds one other folder is joined with it: /api/v1/orders, not three levels. */
function byPath(endpoints: OpenApiEndpoint[]): EndpointGroup[] {
  const root: EndpointGroup = { key: 'path:', label: '', groups: [], endpoints: [] }
  for (const endpoint of endpoints) {
    let at = root
    for (const segment of endpoint.path.split('/').filter(Boolean)) {
      const key = `${at.key}/${segment}`
      let next = at.groups.find((g) => g.key === key)
      if (!next) {
        next = { key, label: `/${segment}`, groups: [], endpoints: [] }
        at.groups.push(next)
      }
      at = next
    }
    at.endpoints.push(endpoint)
  }

  const join = (group: EndpointGroup): EndpointGroup => {
    let joined = group
    while (joined.endpoints.length === 0 && joined.groups.length === 1) {
      joined = { ...joined.groups[0], label: joined.label + joined.groups[0].label }
    }
    // A folder around one endpoint is just another click, so the endpoint sits in the parent instead.
    const groups = joined.groups.map(join)
    const single = (g: EndpointGroup) => g.groups.length === 0 && g.endpoints.length === 1
    return {
      ...joined,
      groups: groups.filter((g) => !single(g)),
      endpoints: [...joined.endpoints, ...groups.filter(single).flatMap((g) => g.endpoints)],
    }
  }

  const groups = root.groups.map(join)
  return root.endpoints.length > 0 ? [{ key: 'path:/', label: '/', groups: [], endpoints: root.endpoints }, ...groups] : groups
}
