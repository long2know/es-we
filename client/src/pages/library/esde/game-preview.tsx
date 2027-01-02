import { FullScreenMaximize20Regular } from '@fluentui/react-icons'
import { useContext } from 'react'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { useGameMetadata } from './game-metadata.ts'
import { OpenMediaContext } from './media-viewer.tsx'
import { PreviewMedia } from './preview-media.tsx'
import { useThemeArtwork } from './theme-media.tsx'

export function GamePreview({ rom, video }: Readonly<{ rom: Rom; video: boolean }>) {
  const { t } = useTranslation()
  const themed = useThemeArtwork()
  const { description, facts, title } = useGameMetadata(rom)
  const openMedia = useContext(OpenMediaContext)
  const artwork = <PreviewMedia rom={rom} video={video} />

  return (
    <aside className='esde-preview'>
      {themed ? null : openMedia ? (
        <button
          aria-haspopup='dialog'
          aria-label={t('esde.browse.viewMedia')}
          className='esde-artwork esde-preview-media'
          data-testid='esde-preview-media'
          onClick={({ currentTarget }) => {
            const active = currentTarget.querySelector('.esde-video[data-playing]') ?? currentTarget.querySelector('.esde-image')
            currentTarget.focus({ preventScroll: true })
            openMedia(active?.getAttribute('src') ?? undefined)
          }}
          title={t('esde.browse.viewMedia')}
          type='button'
        >
          {artwork}
          <span className='esde-expand'><FullScreenMaximize20Regular aria-hidden /></span>
        </button>
      ) : (
        <div className='esde-artwork'>{artwork}</div>
      )}
      <div className='esde-preview-copy'>
        <div className='esde-details'>
          <h2 className='esde-title'>{title}</h2>
          {description ? <p className='esde-description'>{description}</p> : null}
        </div>
        {facts.length ? (
          <dl className='esde-facts'>
            {facts.map(([field, label, value]) => (
              <div data-fact={field} key={field}>
                <dt>{label}</dt>
                <dd>{value}</dd>
              </div>
            ))}
          </dl>
        ) : null}
      </div>
    </aside>
  )
}
