import type { RomPage } from '#@/api/models.ts'
import type { PlatformName } from '#@/constants/platform.ts'
import { loadPageData, type LibraryLoaderData } from '#@/utils/client/loader-data.ts'

interface PlatformData extends LibraryLoaderData, RomPage {
  favorite?: boolean
  gameFilter: string
  gameInitial: string
  gameSort: string
  platform: PlatformName
}

export const loader = loadPageData<PlatformData>
export { default as Component } from '../library/platform/page.tsx'
