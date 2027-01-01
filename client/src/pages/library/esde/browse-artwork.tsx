import { useState } from 'react'
import type { Rom } from '#@/api/models.ts'
import { useRomCover } from '../hooks/use-rom-cover.ts'

export function BrowseArtwork({ rom, eager }: Readonly<{ rom: Rom; eager?: boolean }>) {
  const { data: cover } = useRomCover(rom)
  const [failedImage, setFailedImage] = useState<string>()
  const image = cover?.src !== failedImage ? cover?.src : undefined

  return image ? (
    <img
      alt=''
      className='esde-image'
      key={image}
      loading={eager ? 'eager' : 'lazy'}
      onError={() => setFailedImage(image)}
      src={image}
    />
  ) : (
    <span aria-hidden className='esde-platform-code'>{rom.platform}</span>
  )
}
