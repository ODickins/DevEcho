import { createContext, useContext, type FocusEvent } from 'react'

/** How flow editor fields report that they were touched, so the server can check the draft. */
export interface ValidationApi {
  /** Marks a path touched (its errors may now show) and checks the draft. */
  touch: (path: string) => void
  /** Checks the draft without marking anything touched, e.g. after adding a step. */
  check: () => void
  /** Keeps touched paths and errors with their items after a list (e.g. `branches[0].processors`) changes order. */
  remap: (list: string, order: number[]) => void
  /** True when errors at this path may show: it was touched, or a save was tried. */
  isTouched: (path: string) => boolean
}

const noop: ValidationApi = { touch: () => {}, check: () => {}, remap: () => {}, isTouched: () => true }

export const ValidationScope = createContext<ValidationApi>(noop)

export function useValidation() {
  return useContext(ValidationScope)
}

/**
 * onBlur for a field's wrapper: runs only when focus leaves the whole field, not when it moves between
 * parts of it (a row's cells, Monaco's text area and its widgets).
 */
export function onLeave(fn: () => void) {
  return (e: FocusEvent<HTMLElement>) => {
    const next = e.relatedTarget as Node | null
    if (next && e.currentTarget.contains(next)) return
    fn()
  }
}
