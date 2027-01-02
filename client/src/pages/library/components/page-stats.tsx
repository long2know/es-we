import { clsx } from 'clsx'
import type { PropsWithChildren, ReactNode } from 'react'

interface PageStatsProps extends PropsWithChildren {
  compact?: boolean
  suffix?: ReactNode
}

export function PageStats({ children, compact, suffix }: Readonly<PageStatsProps>) {
  return (
    <div
      className={clsx(
        'flex',
        compact
          ? 'flex-wrap items-center justify-between gap-2 text-sm portrait:mt-1'
          : 'mt-4 flex-col items-end justify-end gap-4 lg:flex-row lg:items-center lg:pr-4',
      )}
    >
      <div className='flex items-center justify-end gap-2 text-(--gray-11)'>{children}</div>
      {suffix}
    </div>
  )
}
