import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { useRomCover } from '../hooks/use-rom-cover.ts'
import { isVideoFile } from '../platform/rom/components/game-media-dialog/utils.ts'
import { getFileUrl } from '../utils/file.ts'

export function BrowseArtwork({ rom, video }: Readonly<{ rom: Rom; video?: boolean }>) {
  const { t } = useTranslation()
  const { data: cover } = useRomCover(rom)
  const [failedImage, setFailedImage] = useState<string>()
  const [failedVideo, setFailedVideo] = useState<string>()
  const image = cover?.src !== failedImage ? cover?.src : undefined
  const media = rom.mountedSource?.esde?.media
  const clip = video && (media?.find(({ kind }) => kind === 'videos')?.fileId ||
    rom.gameThumbnailFileIds?.split(',').find(isVideoFile))

  if (clip && clip !== failedVideo) {
    const removedArtwork = rom.mountedSource?.artwork === 'manual' && !rom.gameBoxartFileIds
    const marquee = !removedArtwork && media?.find(({ kind }) => kind === 'marquees')?.fileId
    return (
      <>
        <video
          autoPlay
          className='esde-video'
          key={clip}
          loop
          muted
          onError={() => setFailedVideo(clip)}
          playsInline
          poster={image}
          src={getFileUrl(clip)}
        />
        {marquee ? (
          <img
            alt=''
            className='esde-marquee'
            key={marquee}
            onError={({ currentTarget }) => { currentTarget.hidden = true }}
            src={getFileUrl(marquee)}
          />
        ) : null}
      </>
    )
  }

  return (
    <>
      {image ? (
        <img alt='' className='esde-image' loading='lazy' onError={() => setFailedImage(image)} src={image} />
      ) : (
        <span aria-hidden className='esde-platform-code'>{rom.platform}</span>
      )}
      {video ? <span className='esde-no-video'>{t('esde.browse.noVideo', 'No video available')}</span> : null}
    </>
  )
}
