import { useEffect, useRef, useState } from 'react'
import Editor, { type OnMount } from '@monaco-editor/react'
import { useQuery } from '@tanstack/react-query'
import { Flex, IconButton, Tooltip } from '@radix-ui/themes'
import { MagicWandIcon } from '@radix-ui/react-icons'
import { api } from '../../api'
import { checkTemplateJson, EDITOR_THEME, monaco, registerScriban, SCRIBAN, setFakeCatalogue, setFunctionCatalogue } from './monaco'
import type { CodeEditorProps } from './CodeEditor'
import { prettyJson } from '../../format'

registerScriban()

let catalogueLoaded = false
let functionsLoaded = false

/** Follows the Radix Themes appearance (the closest .dark / .light theme root). */
export function useDark(ref: React.RefObject<HTMLElement | null>) {
  const [dark, setDark] = useState(false)
  useEffect(() => {
    const root = ref.current?.closest('.radix-themes')
    const read = () => setDark(!!root?.classList.contains('dark') || !!root?.classList.contains('dark-theme')
      || (!root?.classList.contains('light') && !root?.classList.contains('light-theme') && document.documentElement.classList.contains('dark')))
    read()
    if (!root) return
    const observer = new MutationObserver(read)
    observer.observe(root, { attributes: true, attributeFilter: ['class'] })
    return () => observer.disconnect()
  }, [ref])
  return dark
}

export default function CodeEditorImpl({ value, onChange, language, minHeight = 120, maxHeight = 420, fill, readOnly, wrap = true, label, markers, singleLine, onReady }: CodeEditorProps) {
  const box = useRef<HTMLDivElement>(null)
  const editorRef = useRef<Parameters<OnMount>[0] | null>(null)
  const dark = useDark(box)
  const [height, setHeight] = useState(minHeight)
  // The other Scriban languages are registered under their own names.
  const lang = language === 'scriban' ? SCRIBAN : language
  const isTemplate = language.startsWith('scriban')

  const processors = useQuery({ queryKey: ['processors'], queryFn: api.processors, enabled: isTemplate && !catalogueLoaded })
  const functions = useQuery({ queryKey: ['template-functions'], queryFn: api.templateFunctions, staleTime: Infinity, enabled: isTemplate && !functionsLoaded })
  useEffect(() => {
    if (functionsLoaded || !functions.data) return
    setFunctionCatalogue(functions.data)
    functionsLoaded = true
  }, [functions.data])
  useEffect(() => {
    if (catalogueLoaded || !processors.data) return
    const kind = processors.data.find((t) => t.type === 'fake-data')?.fields.find((f) => f.key === 'values')?.columns?.find((c) => c.key === 'kind')
    if (kind?.options) {
      setFakeCatalogue(kind.options, kind.optionLabels ?? [])
      catalogueLoaded = true
    }
  }, [processors.data])

  // Templates that look like JSON get a gentle warning where the JSON breaks.
  useEffect(() => {
    const model = editorRef.current?.getModel()
    if (!model || language !== 'scriban') return
    const problem = checkTemplateJson(value)
    monaco.editor.setModelMarkers(model, 'devecho-json', problem ? [{
      severity: monaco.MarkerSeverity.Warning,
      message: problem.message,
      startLineNumber: problem.line, startColumn: problem.column, endLineNumber: problem.line, endColumn: problem.column + 1,
    }] : [])
  }, [value, language])

  // Problems found by someone else (the template helper's preview).
  const [mounted, setMounted] = useState(false)
  useEffect(() => {
    const model = editorRef.current?.getModel()
    if (!model) return
    monaco.editor.setModelMarkers(model, 'devecho-helper', (markers ?? []).map((m) => {
      const line = Math.min(Math.max(1, m.line), model.getLineCount())
      const word = model.getWordAtPosition({ lineNumber: line, column: m.column })
      return {
        severity: m.severity === 'error' ? monaco.MarkerSeverity.Error : monaco.MarkerSeverity.Warning,
        message: m.message,
        startLineNumber: line,
        startColumn: m.column,
        endLineNumber: line,
        endColumn: m.endColumn ?? Math.max(word?.endColumn ?? m.column + 1, m.column + 1),
      }
    }))
  }, [markers, mounted, value])

  // The wrapper's own value prop writes a render's text back when it differs, which undoes what was typed since that
  // render and moves the cursor to the end. So we remember what we sent, and only write values from somewhere else.
  const sent = useRef<string[]>([])
  useEffect(() => {
    const editor = editorRef.current
    const model = editor?.getModel()
    if (!editor || !model) return
    if (value === model.getValue()) {
      sent.current = []
      return
    }
    const echo = sent.current.indexOf(value)
    if (echo >= 0) {
      sent.current.splice(0, echo + 1)
      return
    }
    sent.current = []
    if (readOnly) editor.setValue(value)
    else {
      model.pushEditOperations([], [{ range: model.getFullModelRange(), text: value }], () => null)
      editor.pushUndoStop()
    }
  }, [value, mounted, readOnly])
  const changed = (text: string) => {
    if (onChange && text !== value) sent.current.push(text)
    onChange?.(text)
  }

  const onMount: OnMount = (editor) => {
    editorRef.current = editor
    setMounted(true)
    if (singleLine) {
      // Something inserted straight away goes after what's there.
      editor.setPosition({ lineNumber: 1, column: value.length + 1 })
      // Enter still picks a suggestion when the list is open.
      editor.addAction({
        id: 'devecho-no-line-break', label: 'Ignore Enter', keybindings: [monaco.KeyCode.Enter, monaco.KeyMod.Shift | monaco.KeyCode.Enter],
        keybindingContext: 'editorTextFocus && !suggestWidgetVisible', run: () => {},
      })
      editor.onDidPaste(() => {
        const model = editor.getModel()
        if (!model || model.getLineCount() < 2) return
        const joined = model.getValue().replace(/\s*\r?\n\s*/g, ' ')
        editor.executeEdits('devecho-single-line', [{ range: model.getFullModelRange(), text: joined }])
        editor.setPosition({ lineNumber: 1, column: joined.length + 1 })
      })
    }
    onReady?.({
      insert: (text, snippet) => {
        editor.focus()
        if (snippet) {
          const controller = editor.getContribution('snippetController2') as { insert(template: string): void } | null
          if (controller) {
            controller.insert(text)
            return
          }
        }
        const selection = editor.getSelection()
        if (!selection) return
        editor.executeEdits('devecho-helper', [{ range: selection, text, forceMoveMarkers: true }])
      },
      textBeforeCursor: () => {
        const model = editor.getModel()
        const position = editor.getPosition()
        if (!model || !position) return ''
        return model.getValueInRange({ startLineNumber: 1, startColumn: 1, endLineNumber: position.lineNumber, endColumn: position.column })
      },
      focus: () => editor.focus(),
    })
    if (!fill) {
      const fit = () => setHeight(Math.min(maxHeight, Math.max(minHeight, editor.getContentHeight())))
      editor.onDidContentSizeChange(fit)
      fit()
    }
  }

  const canFormat = !readOnly && (language === 'json' || (language === 'scriban' && !value.includes('{{')))
  const format = () => {
    if (language === 'json') {
      editorRef.current?.getAction('editor.action.formatDocument')?.run()
      return
    }
    // prettyJson keeps numbers exactly as written; null means it isn't plain JSON, so leave it.
    const pretty = prettyJson(value)
    if (pretty !== null) onChange?.(pretty)
  }

  return (
    <div ref={box} className="code-editor" style={{ height: fill ? '100%' : height, position: 'relative' }} aria-label={label}>
      <Editor
        defaultValue={value}
        language={lang}
        theme={dark ? EDITOR_THEME.dark : EDITOR_THEME.light}
        onChange={(v) => changed(v ?? '')}
        onMount={onMount}
        loading={null}
        options={{
          readOnly,
          minimap: { enabled: false },
          overviewRulerLanes: 0,
          overviewRulerBorder: false,
          hideCursorInOverviewRuler: true,
          scrollBeyondLastLine: false,
          fontSize: 13,
          fontFamily: "'JetBrains Mono Variable', ui-monospace, monospace",
          tabSize: 2,
          lineNumbers: singleLine ? 'off' : 'on',
          lineNumbersMinChars: 3,
          folding: !singleLine,
          wordWrap: wrap ? 'on' : 'off',
          automaticLayout: true,
          renderLineHighlight: 'none',
          padding: { top: 8, bottom: 8 },
          scrollbar: { alwaysConsumeMouseWheel: false },
          fixedOverflowWidgets: true,
          quickSuggestions: { other: true, strings: true, comments: false },
          formatOnPaste: language === 'json',
          stickyScroll: { enabled: false },
          ariaLabel: label,
        }}
      />
      {canFormat && value.trim() !== '' && (
        <Flex position="absolute" top="2" right="4" style={{ zIndex: 1 }}>
          <Tooltip content="Format JSON (Shift+Alt+F)">
            <IconButton size="1" variant="soft" color="gray" onClick={format} aria-label="Format JSON">
              <MagicWandIcon />
            </IconButton>
          </Tooltip>
        </Flex>
      )}
    </div>
  )
}

export type { CodeEditorProps }
