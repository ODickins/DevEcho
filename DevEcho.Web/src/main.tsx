import { StrictMode } from 'react'
import { createRoot } from 'react-dom/client'
import { BrowserRouter } from 'react-router'
import { QueryClient, QueryClientProvider } from '@tanstack/react-query'
import { Theme } from '@radix-ui/themes'
import '@fontsource-variable/inter'
import '@fontsource-variable/jetbrains-mono'
import '@radix-ui/themes/styles.css'
import './styles.css'
import { App } from './App'
import { basePath } from './api'
import { primeAppearance, ThemePreferenceProvider } from './theme'

primeAppearance()

const queryClient = new QueryClient({
  defaultOptions: { queries: { refetchOnWindowFocus: false, retry: 1 } },
})

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <BrowserRouter basename={basePath || '/'}>
        <ThemePreferenceProvider>
          {(appearance) => (
            <Theme appearance={appearance} accentColor="indigo" grayColor="slate" radius="medium" scaling="100%" panelBackground="solid">
              <App />
            </Theme>
          )}
        </ThemePreferenceProvider>
      </BrowserRouter>
    </QueryClientProvider>
  </StrictMode>,
)
