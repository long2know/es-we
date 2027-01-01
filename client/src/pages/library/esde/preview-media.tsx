import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { getEsdeCoverFileIds } from '#@/utils/client/mounted-cover.ts'
import { useMediaFailures } from '../hooks/use-media-failures.ts'
import { isImageFile, isVideoFile } from '../platform/rom/components/game-media-dialog/utils.ts'
import { getFileUrl } from '../utils/file.ts'
import { BrowseArtwork } from './browse-artwork.tsx'
import { PreviewVideo } from './preview-video.tsx'

export function gameClip(rom: Rom) {
  return rom.mountedSource?.esde?.media?.find(({ kind }) => kind === 'videos')?.fileId ||
    rom.gameThumbnailFileIds?.split(',').find(isVideoFile)
}

interface PreviewMediaProps {
  rom: Rom
  themeImage?: string
  themed?: boolean
  video?: boolean
}

export function PreviewMedia({ rom, themeImage, themed, video }: Readonly<PreviewMediaProps>) {
  const { t } = useTranslation()
  const { fail, failed } = useMediaFailures()
  const media = rom.mountedSource?.esde?.media
  const covers = getEsdeCoverFileIds(rom)
  const stills = [
    media?.find(({ kind, fileId }) => kind === 'screenshots' && covers.includes(fileId))?.fileId,
    rom.gameThumbnailFileIds?.split(',').find(isImageFile),
    media?.find(({ kind, fileId }) => kind === 'miximages' && covers.includes(fileId))?.fileId,
  ]
  const images = [themeImage, ...stills.map((id) => id && getFileUrl(id))]
  const image = images.find((src) => src && !failed(src))
  const clip = gameClip(rom)
  const removed = rom.mountedSource?.artwork === 'manual' && !rom.gameBoxartFileIds
  const marquee = !themed && !removed && media?.find(({ kind }) => kind === 'marquees')?.fileId
  const unavailable = video ? <span className='esde-no-video'>{t('esde.browse.noVideo', 'No video available')}</span> : null

  return (
    <>
      {image ? (
        <img
          alt=''
          className='esde-image'
          key={image}
          onError={() => fail(image)}
          src={image}
        />
      ) : (
        <BrowseArtwork eager failedPreview={failed} rom={rom} />
      )}
      {clip ? (
        <PreviewVideo
          fallback={unavailable}
          key={JSON.stringify([rom.id, clip, images, covers, rom.gameBoxartFileIds, marquee])}
          marquee={marquee || undefined}
          src={getFileUrl(clip)}
        />
      ) : unavailable}
    </>
  )
}
