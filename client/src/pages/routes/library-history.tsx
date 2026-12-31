import type { LaunchRecord, RomPage } from '#@/api/models.ts'
import { loadPageData, type LibraryLoaderData } from '#@/utils/client/loader-data.ts'

export const loader = loadPageData<LibraryLoaderData & RomPage<LaunchRecord> & { page: number }>
export { default as Component } from '../library/history/page.tsx'
