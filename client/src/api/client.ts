import type { CoreName } from '#@/constants/core.ts'
import type { inGameSaveAccountHeader, inGameSaveCore } from '#@/constants/in-game-save.ts'
import type {
  MountedArtworkOutcome,
  MountedLibrarySettings,
  MountedLibraryStatus,
  MountedMatchCandidate,
  MountedMatchIntent,
  MountedMetadataField,
} from '#@/constants/mounted-library.ts'
import type { PlatformName } from '#@/constants/platform.ts'
import type { Preference, PreferenceSnippet } from '#@/constants/preference.ts'
import type {
  Collection,
  CollectionMembership,
  Favorite,
  HiddenMountedGame,
  LaunchRecord,
  LoginResult,
  ManagedUser,
  Rom,
  RomDetails,
  RomPage,
  SearchResult,
  State,
  States,
  User,
} from './models.ts'
import { apiUrl, file, get, patch, post, put, remove } from './transport.ts'

export { type InferRequestType, type InferResponseType, parseResponse } from './transport.ts'

type Form<T> = { form: T }
type Json<T> = { json: T }
type Query<T> = { query: T }
type ById = { param: { id: string } }
type ByRom = { param: { romId: string } }
type ByCollection = { param: { collectionId: string } }
type PageQuery = { page?: string | number; page_size?: string | number }
type Credentials = Form<{ username: string; password: string }>
type CreateUser = Form<{ username: string; password?: string; libraryMode?: string | number }>
type CollectionName = Json<{ name: string }>
type Upload = { file: File; platform: PlatformName }
type Attachment = ById & Form<{ file: File }>
type RomEdits = Partial<Record<MountedMetadataField | 'gameBoxartFileIds' | 'gameThumbnailFileIds', string>>
type CoreChoice = { core: CoreName | null }
type MetadataScope = { platform?: PlatformName }
type MatchResults = { candidates: MountedMatchCandidate[]; snapshot: string }
type MatchSelection = { candidateId: string; intent?: MountedMatchIntent; snapshot: string }
type Identification = { launchboxId?: number; libretroId?: string; name?: string }
type ArtworkResult = { artwork: MountedArtworkOutcome }
type SaveState = Form<{
  core: string
  disc?: string
  playlistRevision?: string
  rom: string
  state: Blob
  thumbnail: Blob
  type: State['type']
}>
type InGameSaveBinding = ById & {
  header: { [inGameSaveAccountHeader]: string }
  query: { core: typeof inGameSaveCore; revision?: string; romDigest: string }
}
type InGameSave = { data: string | null; version: string | null }
type SaveCartridge = InGameSaveBinding & Json<{ data: string; version: string | null }>

const collectionPath = 'collections/:collectionId'
const membershipPath = `${collectionPath}/roms/:romId`
const mountedPath = 'mounted-library'
const romPath = 'roms/:id'
const savePath = `${romPath}/in-game-save`

export const client = {
  auth: {
    login: { $post: post<LoginResult, Credentials>('auth/login') },
    password: { $patch: patch<true, Form<{ new_password: string; password: string }>>('auth/password') },
    register: { $post: post<LoginResult, Credentials>('auth/register') },
  },
  collections: {
    $post: post<Collection, CollectionName>('collections'),
    ':collectionId': {
      $delete: remove<null, ByCollection>(collectionPath),
      $patch: patch<Collection, ByCollection & CollectionName>(collectionPath),
      roms: {
        ':romId': {
          $delete: remove<null, ByCollection & ByRom>(membershipPath),
          $put: put<null, ByCollection & ByRom>(membershipPath),
        },
      },
    },
    'for-rom': {
      ':romId': { $get: get<CollectionMembership[], ByRom>('collections/for-rom/:romId') },
    },
  },
  favorites: {
    $post: post<Favorite, Json<{ romId: string }>>('favorites'),
    $url(input?: ByRom) {
      return apiUrl('favorites', input)
    },
    ':romId': { $delete: remove<null, ByRom>('favorites/:romId') },
  },
  files: {
    ':id{.+}': file<ById>('files/:id{.+}'),
  },
  launch_records: {
    $get: get<RomPage<LaunchRecord>, { query?: PageQuery }>('launch_records'),
    $post: post<null, Form<{ core: string; rom: string }>>('launch_records'),
  },
  'mounted-library': {
    $get: get<MountedLibraryStatus>(mountedPath),
    $patch: patch<MountedLibraryStatus, Json<Partial<MountedLibrarySettings>>>(mountedPath),
    $post: post<MountedLibraryStatus>(mountedPath),
    artwork: { $post: post<MountedLibraryStatus, Json<MetadataScope>>(`${mountedPath}/artwork`) },
    cancel: { $post: post<MountedLibraryStatus>(`${mountedPath}/cancel`) },
    hidden: {
      $get: get<HiddenMountedGame[]>(`${mountedPath}/hidden`),
      ':id': { restore: { $post: post<{ id: string }, ById>(`${mountedPath}/hidden/:id/restore`) } },
    },
    metadata: {
      $post: post<MountedLibraryStatus, Json<MetadataScope & { retryArtwork?: boolean }>>(`${mountedPath}/metadata`),
    },
  },
  preference: {
    $get: get<Preference>('preference'),
    $post: post<Preference, Json<PreferenceSnippet>>('preference'),
    bioses: {
      $delete: remove<Preference, Query<{ file_name: string; platform: PlatformName }>>('preference/bioses'),
      $post: post<Preference, Form<Upload>>('preference/bioses'),
    },
    roms: {
      ':id': { core: { $put: put<CoreChoice, ById & Json<CoreChoice>>('preference/roms/:id/core') } },
    },
  },
  roms: {
    $delete: remove<null, Query<{ ids: string }>>('roms'),
    $get: get<RomPage>('roms'),
    $post: post<RomDetails, Form<Upload & { md5?: string }>>('roms'),
    ':id': {
      $delete: remove<null, ById>(romPath),
      $get: get<Rom, ById>(romPath),
      $patch: patch<RomDetails, ById & Form<RomEdits>>(romPath),
      boxart: {
        $delete: remove<null, ById>(`${romPath}/boxart`),
        $post: post<string | null, Attachment>(`${romPath}/boxart`),
      },
      content: file<ById>(`${romPath}/content`),
      discs: {
        ':disc': file<{ param: { disc: string; id: string }; query: { revision: string } }>(`${romPath}/discs/:disc`),
      },
      identify: { $post: post<RomDetails, ById & Json<Identification>>(`${romPath}/identify`) },
      'in-game-save': {
        $get: get<InGameSave, InGameSaveBinding>(savePath),
        $put: put<{ version: string }, SaveCartridge>(savePath),
      },
      launch_records: { $delete: remove<null, ById>(`${romPath}/launch_records`) },
      match: {
        $get: get<MatchResults, ById & Query<{ query: string }>>(`${romPath}/match`),
        $post: post<ArtworkResult, ById & Json<MatchSelection>>(`${romPath}/match`),
      },
      'retry-artwork': { $post: post<ArtworkResult, ById>(`${romPath}/retry-artwork`) },
      states: { $get: get<States, ById & { query?: { type?: State['type'] } }>(`${romPath}/states`) },
      thumbnail: {
        $post: post<string | null, Attachment>(`${romPath}/thumbnail`),
        ':thumbnailId{.+}': {
          $delete: remove<string | null, { param: { id: string; thumbnailId: string } }>(
            `${romPath}/thumbnail/:thumbnailId{.+}`,
          ),
        },
      },
    },
    search: {
      $get: get<SearchResult, Query<PageQuery & { platform?: PlatformName; query: string }>>('roms/search'),
    },
  },
  states: {
    $get: get<States, Query<{ rom: string; type: State['type'] }>>('states'),
    $post: post<State, SaveState>('states'),
    ':id': { $delete: remove<null, ById>('states/:id') },
  },
  users: {
    $get: get<ManagedUser[]>('users'),
    $post: post<User, CreateUser>('users'),
    ':id': {
      $delete: remove<{ success: true }, ById>('users/:id'),
      $patch: patch<User, ById & Form<{ libraryMode: string | number }>>('users/:id'),
    },
    current: { $get: get<User | null>('users/current') },
  },
}
