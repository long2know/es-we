import type { CoreName } from '#@/constants/core.ts'
import type { EsdeMedia, MountedPlaylistState, MountedSource } from '#@/constants/mounted-library.ts'
import type { PlatformName } from '#@/constants/platform.ts'

export type { MountedLibrarySettings, MountedLibraryStatus, MountedSource } from '#@/constants/mounted-library.ts'
export type { Preference, PreferenceSnippet } from '#@/constants/preference.ts'

export const libraryModeEnum = { isolated: 0, shared: 1 } as const
export const authenticationMethodEnum = { oidc: 'oidc', password: 'password' } as const

export interface User {
  id: string
  libraryMode: number
  username: string
}

export interface ManagedUser extends User {
  createdAt: string
  isSuper: boolean
  lastActivityAt: string | null
}

export interface LoginResult {
  session: {
    authenticationMethod: (typeof authenticationMethodEnum)[keyof typeof authenticationMethodEnum]
    expiresAt: string
    lastActivityAt: string
    userId: string
  }
  user: User
}

interface LibraryEntry {
  createdAt: string
  id: string
  status: number
  updatedAt: string
}

export interface Favorite extends LibraryEntry {
  romId: string
  userId: string
}

export interface RawGameMetadata {
  launchbox?: {
    databaseId?: number
    developer?: string
    genres?: string
    maxPlayers?: number
    name?: string
    overview?: string
    publisher?: string
    releaseDate?: string
    releaseYear?: number
    videoUrl?: string
    wikipediaUrl?: string
  } | null
  libretro?: {
    developer?: string
    genres?: string
    id?: string
    name?: string
    platform?: string
    publisher?: string
    releaseyear?: number
    users?: number
  } | null
}

export interface RomDetails extends LibraryEntry {
  fileId: string
  fileName: string
  gameBoxartFileIds: string | null
  gameDescription: string | null
  gameDeveloper: string | null
  gameGenres: string | null
  gameName: string | null
  gamePlayers: number | null
  gamePublisher: string | null
  gameRating: number | null
  gameReleaseDate: string | null
  gameReleaseYear: number | null
  gameThumbnailFileIds: string | null
  launchboxGameId: number | null
  libretroGameId: string | null
  mountedSource: MountedSource | null
  platform: PlatformName
  rawGameMetadata: RawGameMetadata | null
  userId: string | null
}

export interface Rom extends RomDetails {
  canResume?: boolean
  isFavorite: boolean
}

export interface RomsPagination {
  current: number
  pages: number
  size: number
  total: number
}

export type Roms = Rom[]
export type SearchRom = Rom
export type SearchRoms = SearchRom[]
export type SearchRomsPagination = RomsPagination

export interface RomPage<T = Rom> {
  pagination: RomsPagination
  roms: T[]
}

export interface SearchResult extends RomPage<SearchRom> {
  platform?: PlatformName
  query: string
  trimmedQuery: string
}

type RomSummary = Pick<
  Rom,
  | 'fileId'
  | 'fileName'
  | 'gameBoxartFileIds'
  | 'gameName'
  | 'id'
  | 'isFavorite'
  | 'launchboxGameId'
  | 'libretroGameId'
  | 'mountedSource'
  | 'platform'
  | 'rawGameMetadata'
>

export interface LaunchRecord extends RomSummary {
  canResume?: boolean
  core: string
  count: number
  lastLaunched: string | null
}

export interface SavedRom extends RomSummary {
  createdAt: string
}

export interface State extends LibraryEntry {
  core: string
  fileId: string
  platform: string
  playlist: MountedPlaylistState | null
  romId: string
  thumbnailFileId: string
  type: 'auto' | 'manual'
  userId: string
}

export type States = State[]

export interface GameCorePreference {
  override: CoreName | null
  platformCore: CoreName
}

export interface RomPlayback {
  core: CoreName
  gameCorePreference: GameCorePreference | null
  state?: State | null
}

export interface Collection {
  id: string
  name: string
}

export interface CollectionSummary extends Collection {
  total: number
}

export interface CollectionMembership extends Collection {
  includesGame: boolean
}

export interface CollectionRom extends Pick<Rom, 'fileName' | 'gameBoxartFileIds' | 'gameName' | 'id' | 'platform'> {
  mountedSource: boolean | { artwork?: MountedSource['artwork']; esde: { media: EsdeMedia[] } }
  rawGameMetadata: { libretro: { name?: string; platform?: string } }
}

export interface CollectionGames extends RomPage<CollectionRom> {
  collection: Collection
}

// Existing collection props derive their type from the loader signature, not a runtime API function.
declare function getCollectionGames(collectionId: string, requestedPage: number): Promise<CollectionGames | null>
export type { getCollectionGames }

export interface HiddenMountedGame extends Pick<Rom, 'fileName' | 'gameName' | 'id' | 'platform'> {
  available: boolean
}
