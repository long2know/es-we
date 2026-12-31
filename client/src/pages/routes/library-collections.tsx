import type { CollectionGames, CollectionSummary } from '#@/api/models.ts'
import { loadPageData, type LibraryLoaderData } from '#@/utils/client/loader-data.ts'

type CollectionsData = LibraryLoaderData & ({ collections: CollectionSummary[] } | CollectionGames)

export const loader = loadPageData<CollectionsData>
export { CollectionsPage as Component } from '../library/collections/page.tsx'
