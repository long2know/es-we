import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { useDate } from '../hooks/use-date.ts'

export function useGameMetadata(rom: Rom) {
  const { t } = useTranslation()
  const { formatDate } = useDate()
  const catalog = !rom.mountedSource ? rom.rawGameMetadata : undefined
  const launchbox = catalog?.launchbox
  const libretro = catalog?.libretro
  const title = rom.gameName || getRomGoodcodes(rom).rom || rom.fileName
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
  return { description, facts, title }
}
