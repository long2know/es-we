import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { useDate } from '../hooks/use-date.ts'
import { PreviewMedia } from './preview-media.tsx'
import { useThemeArtwork } from './theme-media.tsx'

export function GamePreview({ rom, video }: Readonly<{ rom: Rom; video: boolean }>) {
  const { t } = useTranslation()
  const { formatDate } = useDate()
  const themed = useThemeArtwork()
  const catalog = !rom.mountedSource ? rom.rawGameMetadata : undefined
  const launchbox = catalog?.launchbox
  const libretro = catalog?.libretro
  const description = rom.gameDescription || launchbox?.overview
  const released = formatDate(rom.gameReleaseDate || launchbox?.releaseDate || '') ||
    rom.gameReleaseYear || launchbox?.releaseYear || libretro?.releaseyear
  const facts = [
    ['releasedate', t('common.released'), released],
    ['players', t('common.players'), rom.gamePlayers || launchbox?.maxPlayers || libretro?.users],
    ['genre', t('common.genres'), rom.gameGenres || launchbox?.genres || libretro?.genres],
    ['developer', t('common.developer'), rom.gameDeveloper || launchbox?.developer || libretro?.developer],
    ['publisher', t('common.publisher'), rom.gamePublisher || launchbox?.publisher || libretro?.publisher],
  ].filter(([, , value]) => value)

  return (
    <aside className='esde-preview'>
      {!themed ? (
        <div className='esde-artwork'>
          <PreviewMedia rom={rom} video={video} />
        </div>
      ) : null}
      <div className='esde-details'>
        <h2 className='esde-title'>{rom.gameName || getRomGoodcodes(rom).rom || rom.fileName}</h2>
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
