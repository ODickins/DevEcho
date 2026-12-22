import { Navigate, Route, Routes, useLocation, Link } from 'react-router'
import { Badge, Box, Button, Code, DropdownMenu, Flex, Text } from '@radix-ui/themes'
import { ActivityLogIcon, ArchiveIcon, CounterClockwiseClockIcon, DashboardIcon, EnvelopeClosedIcon, HamburgerMenuIcon, IdCardIcon, Share1Icon, ReaderIcon } from '@radix-ui/react-icons'
import { useQuery } from '@tanstack/react-query'
import { api } from './api'
import { formatTimeSpan } from './format'
import { Logo } from './components/Page'
import { DashboardPage } from './pages/DashboardPage'
import { FlowsPage } from './pages/FlowsPage'
import { HistoryPage } from './pages/HistoryPage'
import { HistoryDetailPage } from './pages/HistoryDetailPage'
import { GuidesPage } from './pages/GuidesPage'
import { InboxPage } from './mail/InboxPage'
import { MessagesPage } from './mail/MessagesPage'
import { InboxNavBadge } from './mail/InboxNavBadge'
import { StoresPage } from './stores/StoresPage'
import { TrafficPage } from './traffic/TrafficPage'
import { IdentityPage } from './identity/IdentityPage'
import { SignInPage } from './identity/SignInPage'
import { ThemeMenuItems, ThemeSwitch } from './components/ThemeSwitch'

const NAV = [
  { to: '/dashboard', label: 'Dashboard', icon: <DashboardIcon /> },
  { to: '/flows', label: 'Flows', icon: <Share1Icon /> },
  { to: '/history', label: 'History', icon: <CounterClockwiseClockIcon /> },
  { to: '/stores', label: 'Stores', icon: <ArchiveIcon /> },
  { to: '/inbox', label: 'Inbox', icon: <EnvelopeClosedIcon /> },
  { to: '/traffic', label: 'Traffic', icon: <ActivityLogIcon /> },
  { to: '/identity', label: 'Identity', icon: <IdCardIcon /> },
  { to: '/guides', label: 'Guides', icon: <ReaderIcon /> },
]

export function App() {
  const location = useLocation()
  const info = useQuery({ queryKey: ['info'], queryFn: api.info })
  const isActive = (to: string) => location.pathname.startsWith(to)
  const current = NAV.find((n) => isActive(n.to))

  // The sign-in picker stands in for a provider's own page, so it has no admin top bar.
  if (location.pathname.startsWith('/sign-in/')) {
    return (
      <Routes>
        <Route path="/sign-in/:requestId" element={<SignInPage />} />
      </Routes>
    )
  }

  return (
    <Flex className="app-shell" direction="column">
      <header className="top-bar">
        <Flex className="top-bar-inner" align="center" gap="5">
          <Link to="/dashboard" className="brand" aria-label="DevEcho Server home">
            <Logo />
            <Text size="3" weight="bold" style={{ letterSpacing: '-0.01em' }} className="brand-name">DevEcho Server</Text>
          </Link>

          <nav aria-label="Main" className="top-nav">
            {NAV.map((item) => {
              const active = isActive(item.to)
              return (
                <Button key={item.to} asChild size="2" variant={active ? 'soft' : 'ghost'} color={active ? undefined : 'gray'}
                  highContrast={!active} className="top-nav-link" data-active={active || undefined}>
                  <Link to={item.to} aria-current={active ? 'page' : undefined}>
                    {item.icon}
                    {item.label}
                    {item.to === '/inbox' && <InboxNavBadge />}
                  </Link>
                </Button>
              )
            })}
          </nav>

          <Box flexGrow="1" />

          <Box className="server-info">
            {info.isError ? (
              <Badge color="red" variant="soft">We can't reach the server</Badge>
            ) : info.data ? (
              <Text size="1" color="gray" style={{ whiteSpace: 'nowrap' }}>
                Admin path <Code size="1" variant="ghost">{info.data.adminPath || '/'}</Code>
                <span aria-hidden> · </span>
                History kept {formatTimeSpan(info.data.historyRetention)}
              </Text>
            ) : null}
          </Box>

          <Box className="theme-switch-box">
            <ThemeSwitch />
          </Box>

          {/* Phones: the sections and the theme fold into one menu. */}
          <Box className="nav-menu">
            <DropdownMenu.Root>
              <DropdownMenu.Trigger>
                <Button variant="soft" color="gray" size="2" aria-label="Open menu">
                  {current?.icon}{current?.label ?? 'Menu'}<HamburgerMenuIcon />
                </Button>
              </DropdownMenu.Trigger>
              <DropdownMenu.Content align="end" size="2" style={{ minWidth: 200 }}>
                {NAV.map((item) => (
                  <DropdownMenu.Item key={item.to} asChild>
                    <Link to={item.to} aria-current={isActive(item.to) ? 'page' : undefined}>
                      {item.icon} {item.label}
                      {item.to === '/inbox' && <InboxNavBadge />}
                    </Link>
                  </DropdownMenu.Item>
                ))}
                <DropdownMenu.Separator />
                <ThemeMenuItems />
                {info.data && (
                  <>
                    <DropdownMenu.Separator />
                    <Box px="3" py="1">
                      <Text size="1" color="gray">
                        Admin path {info.data.adminPath || '/'}, history kept {formatTimeSpan(info.data.historyRetention)}
                      </Text>
                    </Box>
                  </>
                )}
              </DropdownMenu.Content>
            </DropdownMenu.Root>
          </Box>
        </Flex>
      </header>
      <main className="app-main">
        <Routes>
          <Route path="/" element={<Navigate to="/dashboard" replace />} />
          <Route path="/dashboard" element={<DashboardPage />} />
          <Route path="/flows" element={<FlowsPage />} />
          <Route path="/flows/:flowId" element={<FlowsPage />} />
          <Route path="/history" element={<HistoryPage />} />
          <Route path="/history/:id" element={<HistoryDetailPage />} />
          <Route path="/stores" element={<StoresPage />} />
          <Route path="/inbox" element={<InboxPage />} />
          <Route path="/inbox/messages" element={<MessagesPage />} />
          <Route path="/inbox/messages/:id" element={<MessagesPage />} />
          <Route path="/inbox/:id" element={<InboxPage />} />
          <Route path="/traffic" element={<TrafficPage />} />
          <Route path="/traffic/:id" element={<TrafficPage />} />
          <Route path="/identity" element={<IdentityPage />} />
          <Route path="/identity/:providerId" element={<IdentityPage />} />
          <Route path="/identity/:providerId/:sub" element={<IdentityPage />} />
          <Route path="/guides" element={<GuidesPage />} />
          <Route path="/guides/:slug" element={<GuidesPage />} />
          <Route path="*" element={<Navigate to="/dashboard" replace />} />
        </Routes>
      </main>
    </Flex>
  )
}
