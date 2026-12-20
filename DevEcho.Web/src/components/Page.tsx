import type { ReactNode } from 'react'
import { Link } from 'react-router'
import { Box, Callout, Flex, Heading, ScrollArea, Spinner, Text } from '@radix-ui/themes'
import { ChevronRightIcon, ExclamationTriangleIcon } from '@radix-ui/react-icons'

/**
 * Shared page furniture so every screen has the same rhythm: a breadcrumb, a 24px title,
 * a muted description, actions on the right, and content with generous side padding.
 */

/** The DevEcho mark from the design: an indigo tile with a white pulse line. */
export function Logo({ size = 28 }: { size?: number }) {
  return (
    <Flex align="center" justify="center" flexShrink="0" aria-hidden
      style={{ width: size, height: size, borderRadius: size * 0.22, background: 'var(--indigo-9)' }}>
      <svg width={size * 0.58} height={size * 0.58} viewBox="0 0 24 24" fill="none" stroke="#fff" strokeWidth="2.2"
        strokeLinecap="round" strokeLinejoin="round">
        <path d="M4 12h4l3-7 4 14 3-7h2" />
      </svg>
    </Flex>
  )
}

export interface Crumb {
  label: string
  to?: string
}

export function PageHeader({ title, description, crumbs, badge, actions, mb = '5' }: {
  mb?: '0' | '5'
  title: ReactNode
  description?: ReactNode
  crumbs?: Crumb[]
  badge?: ReactNode
  actions?: ReactNode
}) {
  return (
    <Flex justify="between" align="end" gap="4" wrap="wrap" mb={mb}>
      <Flex direction="column" gap="2" style={{ minWidth: 0, flex: '1 1 360px' }}>
        {crumbs && crumbs.length > 0 && (
          <Flex as="div" align="center" gap="1" wrap="wrap" aria-label="Breadcrumb">
            {crumbs.map((c, i) => (
              <Flex key={i} align="center" gap="1">
                {c.to
                  ? <Text size="2" color="gray" asChild><Link to={c.to} className="crumb-link">{c.label}</Link></Text>
                  : <Text size="2" color="gray" truncate>{c.label}</Text>}
                {i < crumbs.length - 1 && <ChevronRightIcon color="var(--gray-8)" />}
              </Flex>
            ))}
          </Flex>
        )}
        <Flex align="center" gap="3" style={{ minWidth: 0 }}>
          <Heading as="h1" size="6" weight="bold" truncate style={{ letterSpacing: '-0.01em' }}>{title}</Heading>
          {badge}
        </Flex>
        {description && (
          <Text as="p" size="2" color="gray" style={{ maxWidth: 640, lineHeight: 1.6 }}>{description}</Text>
        )}
      </Flex>
      {actions && <Flex gap="3" align="center" wrap="wrap" flexShrink="0" style={{ maxWidth: '100%' }}>{actions}</Flex>}
    </Flex>
  )
}

/**
 * Scrolling content area: a centred container as wide as the top bar's, with responsive side padding
 * (see --page-max and --page-pad-x in styles.css). Pass maxWidth only for a deliberately narrower page.
 */
export function PageBody({ children, maxWidth }: { children: ReactNode; maxWidth?: string }) {
  return (
    <ScrollArea type="auto" scrollbars="vertical" className="page-scroll" style={{ height: '100%' }}>
      <Box className="page-body" style={{ maxWidth: maxWidth ?? 'var(--page-max)' }}>
        {children}
      </Box>
    </ScrollArea>
  )
}

/** Centered "nothing here yet" panel: icon, title, one line of help and an optional action. */
export function EmptyState({ icon, title, children, action, compact }: {
  icon?: ReactNode
  title: string
  children?: ReactNode
  action?: ReactNode
  compact?: boolean
}) {
  return (
    <Flex direction="column" align="center" justify="center" gap="3" py={compact ? '6' : '9'} px="5"
      style={{ textAlign: 'center' }}>
      {icon && (
        <Flex align="center" justify="center" className="empty-icon">{icon}</Flex>
      )}
      <Flex direction="column" gap="1" align="center">
        <Text size="3" weight="medium">{title}</Text>
        {children && <Text size="2" color="gray" style={{ maxWidth: 420, lineHeight: 1.6 }}>{children}</Text>}
      </Flex>
      {action && <Box mt="2">{action}</Box>}
    </Flex>
  )
}

export function LoadingState({ label = 'Loading…' }: { label?: string }) {
  return (
    <Flex align="center" justify="center" gap="3" py="9">
      <Spinner size="3" />
      <Text size="2" color="gray">{label}</Text>
    </Flex>
  )
}

export function ErrorCallout({ children, mb }: { children: ReactNode; mb?: '3' | '4' | '5' }) {
  return (
    <Callout.Root color="red" mb={mb}>
      <Callout.Icon><ExclamationTriangleIcon /></Callout.Icon>
      <Callout.Text>{children}</Callout.Text>
    </Callout.Root>
  )
}

/** Small uppercase-free section label used above header tables and bodies. */
export function SectionLabel({ children, right }: { children: ReactNode; right?: ReactNode }) {
  return (
    <Flex justify="between" align="center" mb="2" gap="3">
      <Text as="div" size="2" weight="medium" color="gray">{children}</Text>
      {right}
    </Flex>
  )
}
