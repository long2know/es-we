import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { useDate } from '../hooks/use-date.ts'
import { BrowseArtwork } from './browse-artwork.tsx'

export function GamePreview({ rom, video }: Readonly<{ rom: Rom; video: boolean }>) {
  const { t } = useTranslation()
  const { formatDate } = useDate()
  const catalog = !rom.mountedSource ? rom.rawGameMetadata?.launchbox : undefined
  const description = rom.gameDescription || catalog?.overview
  const developer = rom.gameDeveloper || catalog?.developer
  const publisher = rom.gamePublisher || catalog?.publisher
  const players = rom.gamePlayers || catalog?.maxPlayers
  const facts = [
    formatDate(rom.gameReleaseDate || catalog?.releaseDate || '') || rom.gameReleaseYear || catalog?.releaseYear,
    developer,
    developer !== publisher && publisher,
    rom.gameGenres || catalog?.genres,
    players && `${t('common.players')}: ${players}`,
  ].filter(Boolean)

  return (
    <aside className='esde-preview'>
      <div className='esde-artwork'>
        <BrowseArtwork rom={rom} video={video} />
      </div>
      <div className='esde-details'>
        <h2 className='esde-title'>{rom.gameName || getRomGoodcodes(rom).rom}</h2>
        {facts.length > 0 ? <p className='esde-facts'>{facts.join('  ·  ')}</p> : null}
        {description ? <p className='esde-description'>{description}</p> : null}
      </div>
    </aside>
  )
}
