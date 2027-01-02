import { clsx } from 'clsx'
import type { PropsWithChildren, ReactNode } from 'react'
import { useLocation } from 'react-router'
import { GameList } from './game-list/game-list.tsx'
import { PageBreadcrumb } from './page-breadcrumb.tsx'

interface GameListMainProps extends PropsWithChildren {
  compact?: boolean
  filter?: ReactNode
}

export function GameListMain({ children, compact, filter }: Readonly<GameListMainProps>) {
  const { key } = useLocation()

  return (
    <>
      {compact ? null : <PageBreadcrumb />}
      <div
        className={clsx('flex min-h-full w-full flex-col', compact ? 'gap-2 p-2 landscape:gap-1 landscape:py-1' : 'gap-5 p-4')}
      >
        <div className={clsx('relative flex flex-col justify-between lg:flex-row lg:px-4', !compact && 'pt-4')}>
          {children}
        </div>
        {filter}
        <GameList compact={compact} key={key} />
      </div>
    </>
  )
}
