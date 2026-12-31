import { replace, type LoaderFunctionArgs } from 'react-router'
import type { LaunchRecord, User } from '#@/api/models.ts'
import type { AuthMode } from '#@/constants/auth.ts'
import type { MountedLibraryStatus } from '#@/constants/mounted-library.ts'
import { resolveUserPreference, type ResolvedPreference } from '#@/constants/preference.ts'
import type { LocalCode } from '#@/locales/locales.ts'
import { getPublicRedirectPath, stripBasePath, withBasePath } from '#@/utils/isomorphic/base-url.ts'

export interface CommonLoaderData {
  authMode: AuthMode
  basePath: string
  cookieConsentStatus?: string
  currentUser?: User | null
  detectedLanguage: LocalCode
  env: {
    RETROASSEMBLY_RUN_TIME_ENABLE_SHARED_ROM_LIBRARY: string
    RETROASSEMBLY_RUN_TIME_MAX_AUTO_STATES_PER_ROM: string
    RETROASSEMBLY_RUN_TIME_MAX_ROM_COUNT: string
    RETROASSEMBLY_RUN_TIME_MAX_ROM_COUNT_2026: string
    RETROASSEMBLY_RUN_TIME_MAX_UPLOAD_AT_ONCE: string
    RETROASSEMBLY_RUN_TIME_SHARED_LIBRARY_ONLY: string
    RETROASSEMBLY_RUN_TIME_SHARED_ROM_METADATA_ENABLED: string
  }
  isLikelyDesktop: boolean
  isOfficialHost: boolean
  language: LocalCode
  mountedLibrary?: MountedLibraryStatus
  preference: ResolvedPreference
  title: string
}

export interface LibraryLoaderData extends CommonLoaderData {
  canRestoreMountedGames: boolean
  recentlyLaunchedRoms: LaunchRecord[]
}

export async function loadPageData<T extends CommonLoaderData = CommonLoaderData>({ request }: LoaderFunctionArgs) {
  const url = new URL(request.url)
  const path = stripBasePath(`${url.pathname}${url.search}`)
  if (!path || path.startsWith('//')) {
    throw new Response(null, { status: 404 })
  }

  const response = await fetch(`${withBasePath('/api/v1/page')}?${new URLSearchParams({ path })}`, {
    cache: 'no-store',
    credentials: 'same-origin',
    redirect: 'error',
    signal: request.signal,
  })
  if (!response.ok) {
    throw response
  }

  const data: T | { redirect: string } = await response.json()
  if ('redirect' in data) {
    const target = getPublicRedirectPath(data.redirect)
    if (!target || target === `${url.pathname}${url.search}`) {
      throw new Response(null, { status: 502 })
    }
    // Absolute same-origin URLs keep React Router from prepending the deployment prefix a second time.
    throw replace(new URL(target, url.origin).href)
  }
  data.preference = resolveUserPreference(data.preference)
  return data
}
