import { useEffect, useState } from 'react'
import { useSearchParams } from 'react-router'

const PAGE_SIZE_KEY = 'devecho-page-size'
export const PAGE_SIZES = [10, 15, 25, 50, 100]
/** Rows per page where the list is a pane beside what you're reading. */
export const PANE_PAGE_SIZE = 15

/** How many rows a page of a table holds, remembered in this browser. */
export function usePageSize() {
  const [size, setSize] = useState(() => {
    try {
      const stored = Number(localStorage.getItem(PAGE_SIZE_KEY))
      return PAGE_SIZES.includes(stored) ? stored : PAGE_SIZES[0]
    } catch {
      return PAGE_SIZES[0]
    }
  })
  const change = (next: number) => {
    setSize(next)
    try {
      localStorage.setItem(PAGE_SIZE_KEY, String(next))
    } catch {
      // Storage is blocked: the choice lasts until the page is closed.
    }
  }
  return [size, change] as const
}

/** The page the address asks for: ?page=3&upTo=<id>. */
export function usePageAddress() {
  const [params] = useSearchParams()
  const wantedPage = Math.max(1, Math.min(1_000_000, Math.trunc(Number(params.get('page'))) || 1))
  // The newest row when we left page 1. Later pages count from it, so they hold still while new rows arrive.
  return { wantedPage, upTo: wantedPage > 1 ? params.get('upTo') ?? undefined : undefined }
}

interface PagedQuery {
  data: { items: { id: string }[]; page: number | null; total: number | null } | undefined
  isPlaceholderData: boolean
}

/** Where we are in a newest-first list that the server hands out in pages, and how to get to another one. */
export function usePaging({ data, isPlaceholderData }: PagedQuery, pageSize: number) {
  const [params, setParams] = useSearchParams()
  const { wantedPage, upTo } = usePageAddress()
  const total = data?.total ?? 0
  // The server gives us the last page when the address asks for one past the end.
  const page = isPlaceholderData ? wantedPage : data?.page ?? wantedPage

  const goToPage = (next: number, options?: { replace: boolean }) => {
    const query = new URLSearchParams(params)
    query.delete('page')
    query.delete('upTo')
    if (next > 1) {
      query.set('page', String(next))
      const newest = upTo ?? (page === 1 ? data?.items[0]?.id : undefined)
      if (newest) query.set('upTo', newest)
    }
    setParams(query, options)
  }

  // Everything up to where we counted from is gone (cleared, or too old), but there may be newer rows.
  const gone = wantedPage > 1 && !isPlaceholderData && data?.total === 0
  useEffect(() => {
    if (gone) goToPage(1, { replace: true })
    // goToPage is new on every render.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [gone])

  return {
    page,
    total,
    pageCount: Math.max(1, Math.ceil(total / pageSize)),
    // On page 1 the rows on screen decide where later pages count from, so wait for the right ones.
    disabled: isPlaceholderData && wantedPage === 1,
    range: rangeText(data, pageSize),
    goToPage,
  }
}

/** "11–20 of 120", for the rows on screen, which are still the old page's while the next one loads. */
export function rangeText(data: { items: unknown[]; page: number | null; total: number | null } | undefined, pageSize: number): string {
  const from = ((data?.page ?? 1) - 1) * pageSize
  return `${(from + 1).toLocaleString()}–${(from + (data?.items.length ?? 0)).toLocaleString()} of ${(data?.total ?? 0).toLocaleString()}`
}

/** The page that holds the first row of this one, once pages have another size. */
export const pageAfterResize = (page: number, oldSize: number, newSize: number) => Math.floor(((page - 1) * oldSize) / newSize) + 1
