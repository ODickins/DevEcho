import { useEffect, useRef, useState } from 'react'
import { EDITOR_THEME, monaco, registerScriban, SCRIBAN } from './monaco'
import { useDark } from './CodeEditorImpl'
import type { DiffViewerProps } from './DiffViewer'

registerScriban()

const MIN_HEIGHT = 60
const MAX_HEIGHT = 360

export default function DiffViewerImpl({ before, after, language, label }: DiffViewerProps) {
  const box = useRef<HTMLDivElement>(null)
  const [height, setHeight] = useState(MIN_HEIGHT)
  const dark = useDark(box)

  useEffect(() => monaco.editor.setTheme(dark ? EDITOR_THEME.dark : EDITOR_THEME.light), [dark])

  useEffect(() => {
    const lang = language === 'scriban' ? SCRIBAN : language
    const original = monaco.editor.createModel(before, lang)
    const modified = monaco.editor.createModel(after, lang)
    const editor = monaco.editor.createDiffEditor(box.current!, {
      readOnly: true,
      originalEditable: false,
      renderSideBySide: true,
      useInlineViewWhenSpaceIsLimited: true,
      renderSideBySideInlineBreakpoint: 640,
      hideUnchangedRegions: { enabled: true },
      ignoreTrimWhitespace: false,
      renderOverviewRuler: false,
      minimap: { enabled: false },
      scrollBeyondLastLine: false,
      fontSize: 13,
      fontFamily: "'JetBrains Mono Variable', ui-monospace, monospace",
      lineNumbersMinChars: 3,
      wordWrap: 'on',
      automaticLayout: true,
      renderLineHighlight: 'none',
      padding: { top: 8, bottom: 8 },
      scrollbar: { alwaysConsumeMouseWheel: false },
      originalAriaLabel: `${label}, before`,
      modifiedAriaLabel: `${label}, after`,
    })
    editor.setModel({ original, modified })
    const sides = [editor.getOriginalEditor(), editor.getModifiedEditor()]
    const fit = () => setHeight(Math.min(MAX_HEIGHT, Math.max(MIN_HEIGHT, ...sides.map((side) => side.getContentHeight()))))
    const listeners = [editor.onDidUpdateDiff(fit), ...sides.map((side) => side.onDidContentSizeChange(fit))]
    fit()
    return () => {
      listeners.forEach((listener) => listener.dispose())
      editor.dispose()
      original.dispose()
      modified.dispose()
    }
  }, [before, after, language, label])

  return <div ref={box} className="code-editor" style={{ height }} />
}
