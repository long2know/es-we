import { atom, useAtom } from 'jotai'
import { useState } from 'react'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { useIsDemo } from '../hooks/use-demo.ts'

export const gameViews = ['detailed', 'video', 'grid', 'basic'] as const
export type GameView = (typeof gameViews)[number]
const modeAtom = atom<GameView | 'classic' | undefined>(undefined)

export function useBrowseKey() {
  const { basePath, currentUser } = useGlobalLoaderData()
  const demo = useIsDemo()
  return currentUser && !demo ? `es-we:${basePath}:${currentUser.id}:browse` : undefined
}

export function useBrowseMode() {
  const key = useBrowseKey()
  const [mode, setMode] = useAtom(modeAtom)
  const [saved] = useState(() => {
    try {
      return key && localStorage.getItem(key)
    } catch {
      return undefined
    }
  })
  const view = key ? gameViews.find((item) => item === (mode ?? saved)) : undefined

  function switchTo(next: GameView | 'classic') {
    if (key) {
      setMode(next)
      try {
        localStorage.setItem(key, next)
      } catch {
        // The account-scoped Jotai store still works with browser storage disabled.
      }
    }
  }

  return { available: Boolean(key), switchTo, view }
}
