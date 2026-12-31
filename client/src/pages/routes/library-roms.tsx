import type { RomPage } from '#@/api/models.ts'
import { loadPageData, type LibraryLoaderData } from '#@/utils/client/loader-data.ts'

export const loader = loadPageData<LibraryLoaderData & RomPage & { platformCount: number }>
export { default as Component } from '../library/roms/page.tsx'
