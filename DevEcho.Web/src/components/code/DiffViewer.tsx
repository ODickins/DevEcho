import { lazy, Suspense } from 'react'
import { Spinner } from '@radix-ui/themes'
import type { EditorLanguage } from './languages'

export interface DiffViewerProps {
  before: string
  after: string
  language: EditorLanguage
  label: string
}

// Monaco is large, so it loads on first use.
const Impl = lazy(() => import('./DiffViewerImpl'))

/** Two texts side by side (one above the other when narrow), with what changed marked. */
export function DiffViewer(props: DiffViewerProps) {
  return <Suspense fallback={<Spinner />}><Impl {...props} /></Suspense>
}
