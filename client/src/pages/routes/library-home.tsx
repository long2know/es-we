import type { LaunchRecord, Rom, RomPlayback, SavedRom } from '#@/api/models.ts'
import { loadPageData, type LibraryLoaderData } from '#@/utils/client/loader-data.ts'

interface LibraryHomeData extends LibraryLoaderData, Partial<Pick<RomPlayback, 'core' | 'state'>> {
  favoriteRoms: Rom[]
  newAddedRoms: Rom[]
  recentlySavedRoms: SavedRom[]
  rom: LaunchRecord | SavedRom | Rom | null
}

export const loader = loadPageData<LibraryHomeData>
export { LibraryHomePage as Component } from '../library/home/page.tsx'
