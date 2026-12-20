import { createContext, useContext, useEffect, useState, type ReactNode } from 'react'

/** What the person picked. System follows the operating system's light or dark setting. */
export type ThemePreference = 'light' | 'dark' | 'system'
export type Appearance = 'light' | 'dark'

const STORAGE_KEY = 'devecho.theme'
const DARK_QUERY = '(prefers-color-scheme: dark)'

function readPreference(): ThemePreference {
  try {
    const stored = localStorage.getItem(STORAGE_KEY)
    if (stored === 'light' || stored === 'dark' || stored === 'system') return stored
  } catch {
    // Storage can be blocked (private mode, policies); fall back to System.
  }
  return 'system'
}

function systemAppearance(): Appearance {
  return typeof window !== 'undefined' && window.matchMedia?.(DARK_QUERY).matches ? 'dark' : 'light'
}

function resolve(preference: ThemePreference): Appearance {
  return preference === 'system' ? systemAppearance() : preference
}

/** Paints the page itself (scrollbars, overscroll, form controls) before React draws, so there is no white flash. */
export function applyDocumentAppearance(appearance: Appearance) {
  const root = document.documentElement
  root.classList.toggle('dark', appearance === 'dark')
  root.classList.toggle('light', appearance === 'light')
  root.style.colorScheme = appearance
}

/** Call before the first render. */
export function primeAppearance() {
  applyDocumentAppearance(resolve(readPreference()))
}

interface ThemeState {
  preference: ThemePreference
  appearance: Appearance
  setPreference: (preference: ThemePreference) => void
}

const ThemeContext = createContext<ThemeState>({ preference: 'system', appearance: 'light', setPreference: () => {} })

export function ThemePreferenceProvider({ children }: { children: (appearance: Appearance) => ReactNode }) {
  const [preference, setPreferenceState] = useState<ThemePreference>(readPreference)
  const [system, setSystem] = useState<Appearance>(systemAppearance)

  // Follow the operating system while System is picked (and keep it fresh for when it is picked later).
  useEffect(() => {
    const media = window.matchMedia?.(DARK_QUERY)
    if (!media) return
    const onChange = () => setSystem(media.matches ? 'dark' : 'light')
    media.addEventListener('change', onChange)
    return () => media.removeEventListener('change', onChange)
  }, [])

  // Another tab changed the setting.
  useEffect(() => {
    const onStorage = (e: StorageEvent) => {
      if (e.key === STORAGE_KEY) setPreferenceState(readPreference())
    }
    window.addEventListener('storage', onStorage)
    return () => window.removeEventListener('storage', onStorage)
  }, [])

  const appearance: Appearance = preference === 'system' ? system : preference
  useEffect(() => applyDocumentAppearance(appearance), [appearance])

  const setPreference = (next: ThemePreference) => {
    setPreferenceState(next)
    try {
      localStorage.setItem(STORAGE_KEY, next)
    } catch {
      // Not remembered, but still applied for this visit.
    }
  }

  return (
    <ThemeContext.Provider value={{ preference, appearance, setPreference }}>
      {children(appearance)}
    </ThemeContext.Provider>
  )
}

export function useThemePreference() {
  return useContext(ThemeContext)
}
