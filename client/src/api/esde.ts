import { attemptAsync } from 'es-toolkit'
import { z } from 'zod'
import type { EsdeMedia, EsdeMetadata } from '#@/constants/mounted-library.ts'
import type { PlatformName } from '#@/constants/platform.ts'
import { apiUrl, get, parseResponse, patch, post } from './transport.ts'

export type ScraperProvider = 'screenscraper' | 'thegamesdb'
export type ScraperAsset = 'metadata' | EsdeMedia['kind']

export interface ScraperSettings {
  provider: ScraperProvider
  language: string
  region: string
  networkAllowed: boolean
  configured: Record<ScraperProvider, boolean>
  systems: { system: string; platform: PlatformName }[]
}

export interface ScraperSettingsUpdate extends Partial<Pick<ScraperSettings, 'provider' | 'language' | 'region'>> {
  screenScraperDevId?: string
  screenScraperDevPassword?: string
  screenScraperUser?: string
  screenScraperPassword?: string
  theGamesDbApiKey?: string
}

export interface ScraperCandidate {
  candidateId: string
  metadata: EsdeMetadata & { gameName: string }
  media: { kind: EsdeMedia['kind']; previewId?: string }[]
}

export interface ScraperMatches {
  snapshot: string
  existing: ScraperAsset[]
  candidates: ScraperCandidate[]
}

export interface ScraperSelection {
  assets: ScraperAsset[]
  overwrite: ScraperAsset[]
}

export interface ScraperResult {
  written: ScraperAsset[]
  skipped: ScraperAsset[]
}

const count = z.int().nonnegative()
export const scraperProgress = z.object({
  state: z.enum(['running', 'completed', 'failed']),
  total: count,
  processed: count,
  written: count,
  skipped: count,
  errors: count,
})
export type ScraperProgress = z.infer<typeof scraperProgress>

type Search = { romId: string; provider: ScraperProvider; query?: string }
type Apply = ScraperSelection & { romId: string; snapshot: string; candidateId: string }
type Batch = ScraperSelection & { provider: ScraperProvider; system?: string; missingOnly: boolean }

export interface EsdeDiffFile {
  path: string
  change: 'added' | 'modified'
  bytes: number
  media?: EsdeMedia
  changedGames?: number
  games?: { path: string; fields: { field: string; before: string | null; after: string }[] }[]
}

const scraper = 'mounted-library/scraper'
const desktop = 'mounted-library/esde'
const settings = get<ScraperSettings>(`${scraper}/settings`)
const saveSettings = patch<ScraperSettings, { json: ScraperSettingsUpdate }>(`${scraper}/settings`)
const search = post<ScraperMatches, { json: Search }>(`${scraper}/search`)
const apply = post<ScraperResult, { json: Apply }>(`${scraper}/apply`)
const start = post<{ jobId: string }, { json: Batch }>(`${scraper}/jobs`)
const diff = get<{ files: EsdeDiffFile[] }, { query: { system?: string; preview: 1 } }>(`${desktop}/diff`)
const permissionsFailure = z.object({ code: z.literal('scraper-permissions') })

export class ScraperPermissionsError extends Error {}

// Preserve HTTP status for stale matches and busy jobs without retaining or displaying error bodies.
async function checkedFetch(input: RequestInfo | URL, init?: RequestInit) {
  const response = await fetch(input, { ...init, cache: 'no-store', credentials: 'same-origin', redirect: 'error' })
  if (!response.ok) {
    if (response.status === 503 && init?.method === 'PATCH') {
      const [, problem] = await attemptAsync(() => response.json())
      if (permissionsFailure.safeParse(problem).success) {
        throw new ScraperPermissionsError()
      }
    } else {
      await response.body?.cancel()
    }
    throw response
  }
  return response
}

export const esde = {
  settings() {
    return parseResponse(settings({}, { fetch: checkedFetch }))
  },
  saveSettings(json: ScraperSettingsUpdate) {
    return parseResponse(saveSettings({ json }, { fetch: checkedFetch }))
  },
  search(json: Search, signal: AbortSignal) {
    return parseResponse(search({ json }, { fetch: checkedFetch, init: { signal } }))
  },
  apply(json: Apply) {
    return parseResponse(apply({ json }, { fetch: checkedFetch }))
  },
  start(json: Batch) {
    return parseResponse(start({ json }, { fetch: checkedFetch }))
  },
  previewUrl(id: string) {
    return apiUrl(`${scraper}/preview/:id`, { param: { id } }).href
  },
  eventsUrl(id: string) {
    return apiUrl(`${scraper}/jobs/:id/events`, { param: { id } }).href
  },
  diff(system?: string) {
    return parseResponse(diff({ query: { system, preview: 1 } }, { fetch: checkedFetch }))
  },
  exportUrl(system?: string) {
    return apiUrl(`${desktop}/export.zip`, { query: { system } }).href
  },
}
