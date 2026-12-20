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

const queryClient = new QueryClient({
  defaultOptions: { queries: { refetchOnWindowFocus: false, retry: 1 } },
})

createRoot(document.getElementById('root')!).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <BrowserRouter basename={basePath || '/'}>
        <Theme accentColor="indigo" grayColor="slate" radius="medium" scaling="100%" panelBackground="solid">
          <App />
        </Theme>
      </BrowserRouter>
    </QueryClientProvider>
  </StrictMode>,
)
