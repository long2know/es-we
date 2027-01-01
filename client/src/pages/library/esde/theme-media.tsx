import { type CSSProperties, useId, useState } from 'react'
import type { Rom } from '#@/api/models.ts'
import { getEsdeCoverFileIds } from '#@/utils/client/mounted-cover.ts'
import { isVideoFile } from '../platform/rom/components/game-media-dialog/utils.ts'
import { getFileUrl } from '../utils/file.ts'
import type { ThemeElement } from './theme-converter.ts'
import { useRoomTheme } from './theme-state.ts'

function gameImage(rom: Rom, imageType: string) {
  const media = rom.mountedSource?.esde?.media ?? []
  const types = imageType.split(/[,\s]+/u).flatMap((type) => type === 'image' ? ['miximage', 'screenshot', 'cover'] : type)
  const covers = getEsdeCoverFileIds(rom)
  for (const type of types) {
    if (type === 'cover') {
      const id = rom.gameBoxartFileIds?.split(',')[0]
      if (id) return getFileUrl(id)
    }
    const kind = type === '3dbox' ? '3dboxes' : `${type}s`
    const item = media.find((item) => item.kind === kind)
    if (!item) continue
    const cleared = rom.mountedSource?.artwork === 'manual' && !rom.gameBoxartFileIds
    if (item.kind === 'screenshots' || (item.kind === 'marquees' && !cleared) || covers.includes(item.fileId)) {
      return getFileUrl(item.fileId)
    }
  }
}

interface MediaProps {
  element: ThemeElement
  style: CSSProperties
}

export function ThemeMedia({ element, style }: Readonly<MediaProps>) {
  const { resource, system, rom } = useRoomTheme()
  const [failedVideo, setFailedVideo] = useState<string>()
  const [failedImage, setFailedImage] = useState<string>()
  const filter = useId()
  const { color, name, path } = element
  const isVideo = element.kind === 'video'
  const imageType = element.imageType ?? (name === 'md_image' ? 'image' : '')
  const clip = isVideo && !path && (rom?.mountedSource?.esde?.media?.find(({ kind }) => kind === 'videos')?.fileId ||
    rom?.gameThumbnailFileIds?.split(',').find(isVideoFile))
  const video = isVideo && (resource(path, system, 'video') || (clip && getFileUrl(clip)) ||
    resource(element.default, system, 'video'))
  const image = (imageType && rom && gameImage(rom, imageType)) || (!isVideo && resource(path, system, 'image')) ||
    resource(isVideo ? element.defaultImage : element.default, system, 'image')
  const playing = video && failedVideo !== video
  if (!playing && (!image || failedImage === image)) {
    if (path || imageType || isVideo || !color) return null
    return <div aria-hidden className='esde-layer' data-esde-element={name} style={{ ...style, backgroundColor: color }} />
  }

  // A color shift multiplies the source channels, including alpha, without tinting the transparent padding.
  function channel(index: number) {
    return Number.parseInt(color?.slice(index, index + 2) || 'FF', 16) / 255
  }
  const props = {
    'aria-hidden': true,
    className: 'esde-layer',
    'data-esde-element': name,
    'data-esde-media': isVideo || imageType ? element.kind : undefined,
    style: { ...style, filter: color ? `url(#${filter})` : undefined },
  }
  return (
    <>
      {color ? (
        <svg aria-hidden height='0' style={{ position: 'absolute' }} width='0'>
          <filter id={filter}>
            <feComponentTransfer colorInterpolationFilters='sRGB'>
              <feFuncR slope={channel(1)} type='linear' />
              <feFuncG slope={channel(3)} type='linear' />
              <feFuncB slope={channel(5)} type='linear' />
              <feFuncA slope={channel(7)} type='linear' />
            </feComponentTransfer>
          </filter>
        </svg>
      ) : null}
      {video && playing ? (
        <video {...props} autoPlay loop muted onError={() => setFailedVideo(video)} playsInline poster={image} src={video} />
      ) : (
        <img {...props} alt='' draggable={false} onError={() => setFailedImage(image)} src={image} />
      )}
    </>
  )
}
