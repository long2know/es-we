import type { Rom } from '#@/api/models.ts'
import { useGameMetadata } from './game-metadata.ts'
import { PreviewMedia } from './preview-media.tsx'
import { useThemeArtwork } from './theme-media.tsx'

export function GamePreview({ rom, video }: Readonly<{ rom: Rom; video: boolean }>) {
  const themed = useThemeArtwork()
  const { description, facts, title } = useGameMetadata(rom)

  return (
    <aside className='esde-preview'>
      {!themed ? (
        <div className='esde-artwork'>
          <PreviewMedia rom={rom} video={video} />
        </div>
      ) : null}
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
    </aside>
  )
}
