import { uniqBy } from 'es-toolkit'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { getEsdeCoverFileIds } from '#@/utils/client/mounted-cover.ts'
import { useMediaFailures } from '../hooks/use-media-failures.ts'
import { isImageFile, isVideoFile } from '../platform/rom/components/game-media-dialog/utils.ts'
import { getFileUrl } from '../utils/file.ts'
import { BrowseArtwork } from './browse-artwork.tsx'
import { PreviewVideo } from './preview-video.tsx'

const mediaOrder = ['screenshots', 'miximages', 'covers', '3dboxes', 'marquees', 'videos'] as const
type MediaKind = (typeof mediaOrder)[number]

export function getLocalMedia(rom: Rom) {
  const covers = getEsdeCoverFileIds(rom)
  const removed = rom.mountedSource?.artwork === 'manual' && !rom.gameBoxartFileIds
  const files: Record<MediaKind, string[]> = {
    screenshots: [],
    miximages: [],
    covers: rom.gameBoxartFileIds?.split(',') ?? [],
    '3dboxes': [],
    marquees: [],
    videos: [],
  }
  for (const { fileId, kind } of rom.mountedSource?.esde?.media ?? []) {
    if (kind === 'manuals') continue
    if (kind === 'videos' || (kind === 'marquees' ? !removed : covers.includes(fileId))) {
      files[kind].push(fileId)
    }
  }
  for (const fileId of rom.gameThumbnailFileIds?.split(',') ?? []) {
    if (isImageFile(fileId)) files.screenshots.push(fileId)
    if (isVideoFile(fileId)) files.videos.push(fileId)
  }
  const items = mediaOrder.flatMap((kind) => files[kind].filter(Boolean).map((fileId) => ({ fileId, kind })))
  return uniqBy(items, ({ fileId }) => fileId)
}

export function gameClip(rom: Rom) {
  return getLocalMedia(rom).find(({ kind }) => kind === 'videos')?.fileId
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
  const media = getLocalMedia(rom)
  const stills = media.filter(({ kind }) => kind === 'screenshots' || kind === 'miximages')
  const images = [themeImage, ...stills.map(({ fileId }) => getFileUrl(fileId))]
  const image = images.find((src) => src && !failed(src))
  const clip = media.find(({ kind }) => kind === 'videos')?.fileId
  const marquee = !themed && media.find(({ kind }) => kind === 'marquees')?.fileId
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
          key={JSON.stringify([rom.id, themeImage, media])}
          marquee={marquee || undefined}
          src={getFileUrl(clip)}
        />
      ) : unavailable}
    </>
  )
}
