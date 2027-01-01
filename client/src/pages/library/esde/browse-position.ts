import { atom, useAtom } from 'jotai'
import { useState } from 'react'
import { z } from 'zod'
import type { PlatformName } from '#@/constants/platform.ts'
import { useBrowseKey } from './browse-state.ts'

const positionSchema = z.object({
  system: z.string().optional(),
  games: z.record(z.string(), z.object({ id: z.string(), page: z.number().int().positive() })),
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
  const position = changed ?? saved

  function remember(system: PlatformName, id?: string, page = 1) {
    const last = position.games[system]
    if (position.system === system && (!id || (id === last?.id && page === last.page))) {
      return
    }
    const games = id ? { ...position.games, [system]: { id, page } } : position.games
    const next = { games, system }
    setChanged(next)
    try {
      sessionStorage.setItem(key, JSON.stringify(next))
    } catch {
      // Remember the cursor in memory for this visit.
    }
  }

  return { position, remember }
}
