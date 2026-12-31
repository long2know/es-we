import { Skeleton } from '#@/ui/index.ts'
import { Atropos } from 'atropos/react'
import type { ReactNode } from 'react'
import type { Rom } from '#@/api/models.ts'
import { skeletonClassnames } from '#@/pages/library/constants/skeleton-classnames.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { useRomCover } from '../../../hooks/use-rom-cover.ts'

interface GameCoverProps {
  className?: string
  parallax?: boolean
  rom: Rom
}

export function GameCover({ className = '', parallax = false, rom }: Readonly<GameCoverProps>) {
  const { data: cover, isLoading } = useRomCover(rom)
  const name = getRomGoodcodes(rom).rom

  let content: ReactNode
  if (isLoading) {
    content = <Skeleton className={skeletonClassnames[rom.platform] || 'aspect-square! size-full!'} loading />
  } else if (cover) {
    const img = <img alt={name} className='block h-auto w-full' loading='lazy' src={cover.src} />
    content = parallax ? (
      <Atropos activeOffset={0} className='size-full!' highlight={false} shadow={false}>
        {img}
      </Atropos>
    ) : (
      img
    )
  }

  return (
    <a className={className} href={cover?.src} rel='noreferrer noopener' target='_blank' title={name}>
      {content}
    </a>
  )
}
