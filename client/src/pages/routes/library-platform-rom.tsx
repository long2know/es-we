import type { Rom, RomPlayback } from '#@/api/models.ts'
import { loadPageData, type LibraryLoaderData } from '#@/utils/client/loader-data.ts'

export const loader = loadPageData<LibraryLoaderData & RomPlayback & { rom: Rom }>
export { default as Component } from '../library/platform/rom/page.tsx'
