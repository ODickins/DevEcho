import { type ReactNode } from 'react'
import { Button, Flex, IconButton, Text, Tooltip } from '@radix-ui/themes'
import { ChevronLeftIcon, ChevronRightIcon, DoubleArrowLeftIcon, DoubleArrowRightIcon } from '@radix-ui/react-icons'

/** The row under a paged table: what's shown on the left, the page buttons on the right. Pages count from 1. */
export function Pager({ page, pageCount, onPage, label, disabled = false, children }: {
  page: number
  pageCount: number
  onPage: (page: number) => void
  label: ReactNode
  disabled?: boolean
  /** Extra controls beside the label, such as a page size. */
  children?: ReactNode
}) {
  const first = disabled || page <= 1
  const last = disabled || page >= pageCount
  return (
    <Flex justify="between" align="center" gap="3" wrap="wrap">
      <Flex gap="3" align="center" wrap="wrap">
        <Text size="2" color="gray">{label}</Text>
        {children}
      </Flex>
      {pageCount > 1 && (
        <Flex asChild gap="2" align="center">
          <nav aria-label="Pages">
            <Tooltip content="First page">
              <IconButton variant="soft" color="gray" aria-label="First page" disabled={first} onClick={() => onPage(1)}>
                <DoubleArrowLeftIcon />
              </IconButton>
            </Tooltip>
            <Button variant="soft" color="gray" aria-label="Previous page" disabled={first} onClick={() => onPage(page - 1)}>
              <ChevronLeftIcon /> <span className="hide-sm">Previous</span>
            </Button>
            <Text size="2" color="gray" aria-live="polite" style={{ whiteSpace: 'nowrap' }}>
              Page {page.toLocaleString()} of {pageCount.toLocaleString()}
            </Text>
            <Button variant="soft" color="gray" aria-label="Next page" disabled={last} onClick={() => onPage(page + 1)}>
              <span className="hide-sm">Next</span> <ChevronRightIcon />
            </Button>
            <Tooltip content="Last page">
              <IconButton variant="soft" color="gray" aria-label="Last page" disabled={last} onClick={() => onPage(pageCount)}>
                <DoubleArrowRightIcon />
              </IconButton>
            </Tooltip>
          </nav>
        </Flex>
      )}
    </Flex>
  )
}
