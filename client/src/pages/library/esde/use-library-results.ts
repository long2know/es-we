import { attemptAsync } from 'es-toolkit'
import { useEffect, useMemo, useState } from 'react'
import { useLoaderData } from 'react-router'
import { client, parseResponse } from '#@/api/client.ts'
import type { LaunchRecord, SearchResult } from '#@/api/models.ts'
import type { PlatformName } from '#@/constants/platform.ts'
import type { loader } from '#@/pages/routes/library-home.tsx'

const pageSize = 20

export interface LibraryQuery {
  page: number
  platform?: PlatformName
  text: string
  typing?: boolean
}

interface ResponsePage {
  request: LibraryQuery
  result?: SearchResult
}

function recentGames(games: LaunchRecord[], order?: string[]) {
  if (!order) return games.slice(0, pageSize)
  // A launch moves one entry to the top. Restore the old order using only this account's current rows.
  const remaining = new Map(games.map((game) => [game.id, game]))
  const recent = []
  for (const id of order) {
    const game = remaining.get(id)
    if (game) recent.push(game)
    remaining.delete(id)
  }
  return [...recent, ...remaining.values()].slice(0, pageSize)
}

export function useLibraryResults(request: LibraryQuery, enabled: PlatformName[], paused: boolean, recentIds?: string[]) {
  const { recentlyLaunchedRoms } = useLoaderData<typeof loader>()
  const { platform } = request
  const recent = useMemo(() => {
    const games = recentlyLaunchedRoms.filter((game) => enabled.includes(game.platform) && (!platform || game.platform === platform))
    return recentGames(games, recentIds)
  }, [enabled, platform, recentIds, recentlyLaunchedRoms])
  const [response, setResponse] = useState<ResponsePage>()
  const query = request.text.trim()
  // Identity matters even when a user types, deletes, then retypes the same text.
  const current = response?.request === request ? response : undefined

  useEffect(() => {
    if (!query || paused || current) return
    const controller = new AbortController()
    const { signal } = controller
    const timer = setTimeout(async () => {
      const [error, result] = await attemptAsync(() => parseResponse(client.roms.search.$get(
        { query: { query, page: request.page, page_size: pageSize, platform } },
        { init: { cache: 'no-store', signal } },
      )))
      if (signal.aborted) return
      if (
        error || result?.query !== query || result.platform !== platform || result.pagination?.current !== request.page ||
        !Array.isArray(result.roms) || (platform && result.roms.some((game) => game.platform !== platform))
      ) {
        setResponse({ request })
      } else {
        setResponse({ request, result: { ...result, roms: result.roms.slice(0, pageSize) } })
      }
    }, request.typing ? 250 : 0)
    return () => {
      clearTimeout(timer)
      controller.abort()
    }
  }, [current, paused, platform, query, request])

  return {
    failed: Boolean(!paused && query && current && !current.result),
    loading: paused || Boolean(query && !current),
    pagination: paused ? undefined : current?.result?.pagination,
    query,
    rows: paused ? [] : query ? current?.result?.roms ?? [] : recent,
  }
}
