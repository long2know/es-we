import type { Rom } from '#@/api/models.ts'
import { useMediaFailures } from '../hooks/use-media-failures.ts'
import { useRomCover } from '../hooks/use-rom-cover.ts'

interface BrowseArtworkProps {
  rom: Rom
  eager?: boolean
  failedPreview?: (src: string) => boolean
}

export function BrowseArtwork({ rom, eager, failedPreview }: Readonly<BrowseArtworkProps>) {
  const { data: cover } = useRomCover(rom, failedPreview)
  const { fail, failed } = useMediaFailures()
  const image = cover && !failed(cover.src) ? cover.src : undefined

  return image ? (
    <img
      alt=''
      className='esde-image'
      key={image}
      loading={eager ? 'eager' : 'lazy'}
      onError={() => fail(image)}
      src={image}
    />
  ) : (
    <span aria-hidden className='esde-platform-code'>{rom.platform}</span>
  )
}
