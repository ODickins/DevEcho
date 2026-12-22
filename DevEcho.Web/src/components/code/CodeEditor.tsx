import { lazy, Suspense } from 'react'
import { TextArea } from '@radix-ui/themes'
import type { EditorLanguage } from './languages'

export interface CodeEditorProps {
  value: string
  onChange?: (value: string) => void
  /** json: validated JSON with formatting. scriban: JSON-like Scriban template with {{ }} suggestions (also -xml, -text, and -expression without braces). Others: highlighting only. */
  language: EditorLanguage
  /** Grows with its content between these heights (px). Ignored with fill. */
  minHeight?: number
  maxHeight?: number
  /** Fills its parent's height instead of growing with the content. */
  fill?: boolean
  readOnly?: boolean
  /** Wrap long lines (default). Off, long lines scroll sideways. */
  wrap?: boolean
  label?: string
  /** For settings that hold one line: Enter does nothing and pasted line breaks become spaces. */
  singleLine?: boolean
  /** Extra problems to underline, e.g. from the template helper's preview. */
  markers?: EditorMarker[]
  /** Gives the parent a handle for inserting text at the cursor once the editor has loaded. */
  onReady?: (handle: EditorHandle) => void
}

export interface EditorMarker {
  line: number
  column: number
  /** Last column (exclusive); defaults to the end of the word at column. */
  endColumn?: number
  message: string
  severity: 'error' | 'warning'
}

export interface EditorHandle {
  /** Replaces the selection (or inserts at the cursor) with text. With snippet, ${1:x} placeholders become tab stops. */
  insert: (text: string, snippet?: boolean) => void
  /** The text from the start of the template up to the cursor. */
  textBeforeCursor: () => string
  focus: () => void
}

// Monaco is large, so it loads on first use; until then a plain text area shows the same text.
const Impl = lazy(() => import('./CodeEditorImpl'))

/** Monaco code editor with JSON checking, formatting and template suggestions. */
export function CodeEditor(props: CodeEditorProps) {
  const fallback = (
    <TextArea className="code-area" value={props.value} readOnly={props.readOnly} spellCheck={false}
      style={{ height: props.fill ? '100%' : props.minHeight ?? 120 }}
      onChange={(e) => props.onChange?.(e.target.value)} />
  )
  return (
    <Suspense fallback={fallback}>
      <Impl {...props} />
    </Suspense>
  )
}

/** Picks the editor language for a value: JSON when it looks like JSON, otherwise plain text. */
export function guessLanguage(text: string): 'json' | 'plaintext' {
  return /^\s*[[{]/.test(text) || text.trim() === '' ? 'json' : 'plaintext'
}
