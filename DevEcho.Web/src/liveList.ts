import { useEffect, useRef } from 'react'
import { useQueryClient, type InfiniteData, type QueryKey } from '@tanstack/react-query'

interface Page<T> {
  items: T[]
  nextBeforeId?: string | null
}

/**
 * Keeps a newest-first list live by polling its first page only and merging it in, so a list you've scrolled
 * 20 pages into costs one request per tick, not 20. Pass interval false to stop.
 */
export function useLiveHead<T extends { id: string }, P extends Page<T>>(
  queryKey: QueryKey,
  fetchHead: () => Promise<P>,
  interval: number | false,
) {
  const queryClient = useQueryClient()
  const fetchRef = useRef(fetchHead)
  fetchRef.current = fetchHead
  const keyText = JSON.stringify(queryKey)

  useEffect(() => {
    if (!interval) return
    let stopped = false
    let busy = false
    const timer = setInterval(async () => {
      if (busy) return
      busy = true
      try {
        const head = await fetchRef.current()
        if (!stopped) queryClient.setQueryData<InfiniteData<P, string | undefined>>(queryKey, (old) => mergeHead(old, head))
      } catch {
        // The next tick tries again.
      } finally {
        busy = false
      }
    }, interval)
    return () => {
      stopped = true
      clearInterval(timer)
    }
    // keyText stands in for queryKey, which is a new array on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [interval, keyText, queryClient])
}

/** Puts a freshly fetched first page in front of the pages already loaded, dropping the items it repeats. */
export function mergeHead<T extends { id: string }, P extends Page<T>>(
  old: InfiniteData<P, string | undefined> | undefined,
  head: P,
): InfiniteData<P, string | undefined> {
  const newest = old?.pages[0]?.items[0]?.id
  // One page loaded, an empty list, or more new items than a page holds (a gap): start again from the head.
  if (!old || old.pages.length <= 1 || newest === undefined || !head.items.some((i) => i.id === newest)) {
    return { pages: [head], pageParams: [undefined] }
  }

  const fresh = new Set(head.items.map((i) => i.id))
  const pages = old.pages.map((page, index) => index === 0
    ? { ...head, items: [...head.items, ...page.items.filter((i) => !fresh.has(i.id))], nextBeforeId: page.nextBeforeId }
    : { ...page, items: page.items.filter((i) => !fresh.has(i.id)) })
  return { pages, pageParams: old.pageParams }
}
