import { useLayoutEffect, useState } from 'react'
import { NavigationType, useLocation, useNavigationType } from 'react-router'
import { useIsDemo } from '../hooks/use-demo.ts'
import type { GameView } from './browse-state.ts'

interface GameLaunch {
  account: string
  from: string
  left: number
  romId: string
  top: number
  view: GameView
}

// Only the ticket goes into history. A copied URL, reload or traversal cannot issue a new launch.
let ticket = 0
let pending: GameLaunch | undefined
let returning: GameLaunch | undefined

export function requestGameLaunch(launch: GameLaunch) {
  pending = launch
  returning = launch
  return { esdePlay: ++ticket }
}

export function getOpeningGame(value: unknown) {
  return value === ticket ? pending : undefined
}

export function cancelGameLaunch() {
  pending = undefined
  returning = undefined
}

export function usePendingGameLaunch() {
  const { search, state } = useLocation()
  const action = useNavigationType()
  const demo = useIsDemo()
  const launch = getOpeningGame(state?.esdePlay)
  if (!demo && action === NavigationType.Push && launch?.romId === new URLSearchParams(search).get('rom_id')) {
    return launch
  }
}

export function useDirectGameLaunch(account: string | undefined, romId: string) {
  const { key } = useLocation()
  const action = useNavigationType()
  const request = usePendingGameLaunch()
  const [arrival] = useState(() => request && { key, request })

  // Consume on commit, not during render: React can render the destination more than once.
  useLayoutEffect(() => {
    if (arrival?.request === pending) {
      pending = undefined
    }
  }, [arrival])

  return action === NavigationType.Push && arrival?.key === key &&
    arrival.request.account === account && arrival.request.romId === romId
}

export function useGameListReturn(account: string | undefined, view: GameView) {
  const { key } = useLocation()
  const [saved, setSaved] = useState(() => returning?.from === key && returning.account === account ? returning : undefined)
  useLayoutEffect(() => {
    if (saved && saved === returning) {
      cancelGameLaunch()
      setSaved(undefined)
    }
  }, [saved])
  return saved?.from === key && saved.view === view ? saved : undefined
}
