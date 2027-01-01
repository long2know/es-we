import { atom, useAtom } from 'jotai'
import { useEffect, useState } from 'react'
import { z } from 'zod'
import type { PlatformName } from '#@/constants/platform.ts'
import { useBrowseKey } from './browse-state.ts'

const positionSchema = z.object({
  system: z.string().optional(),
  games: z.record(z.string(), z.object({ id: z.string(), page: z.number().int().positive(), search: z.string().optional() })),
})
type Position = z.infer<typeof positionSchema>
const positionAtom = atom<Position | undefined>(undefined)

export function useBrowsePosition() {
  const key = `${useBrowseKey()}:position`
  const [changed, setChanged] = useAtom(positionAtom)
  const [saved] = useState<Position>(() => {
    try {
      return positionSchema.parse(JSON.parse(sessionStorage.getItem(key) ?? '{"games":{}}'))
    } catch {
      return { games: {} }
    }
  })
  useEffect(() => {
    if (!changed) {
      return
    }
    try {
      sessionStorage.setItem(key, JSON.stringify(changed))
    } catch {
      // Remember the cursor in memory for this visit.
    }
  }, [changed, key])

  function remember(system: PlatformName, id?: string, page = 1, search?: string) {
    setChanged((current) => {
      const position = current ?? saved
      const last = position.games[system]
      if (position.system === system && (!id || (id === last?.id && page === last.page && search === last.search))) {
        return current
      }
      const games = id ? { ...position.games, [system]: { id, page, search } } : position.games
      return { games, system }
    })
  }

  return { position: changed ?? saved, remember }
}
