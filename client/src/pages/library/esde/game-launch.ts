import { useLayoutEffect, useState } from 'react'
import { NavigationType, useLocation, useNavigationType } from 'react-router'
import type { PlatformName } from '#@/constants/platform.ts'
import { useIsDemo } from '../hooks/use-demo.ts'
import { useBrowseKey, type GameView } from './browse-state.ts'
import type { BrowseButtons } from './use-esde-gamepad.ts'

interface LaunchOrigin {
  account: string
  from: string
  romId: string
  top: number
}

interface GamePosition extends LaunchOrigin {
  left: number
  view: GameView
}

export interface SearchPosition extends LaunchOrigin {
  page: number
  platform?: PlatformName
  query: string
  recentIds?: string[]
  title: string
  view: 'system'
}

type Position = GamePosition | SearchPosition

interface LaunchControls {
  buttons: BrowseButtons
  cancelKey?: string
  confirmKey?: string
}

// A failed loader has no preferences. Hand off only the resolved buttons and keys for this launch.
let activeControls: { account: string; from: string; controls: LaunchControls } | undefined

export function useLaunchControls(buttons: BrowseButtons, { cancelKey, confirmKey }: Omit<LaunchControls, 'buttons'>) {
  const account = useBrowseKey()
  const { key } = useLocation()
  useLayoutEffect(() => {
    if (!account) return
    const active = { account, from: key, controls: { buttons, cancelKey, confirmKey } }
    activeControls = active
    return () => {
      if (activeControls === active) activeControls = undefined
    }
  }, [account, buttons, cancelKey, confirmKey, key])
}

// Only the ticket goes into history. A copied URL, reload or traversal cannot issue a new launch.
let ticket = 0
let pending: (Position & { controls?: LaunchControls; startFresh: boolean }) | undefined
let returning: Position | undefined

export function requestGameLaunch(position: Position, startFresh = false) {
  const controls = activeControls?.account === position.account && activeControls.from === position.from
    ? activeControls.controls : undefined
  pending = { ...position, controls, startFresh }
  returning = position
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

  if (
    action === NavigationType.Push && arrival?.key === key &&
    arrival.request.account === account && arrival.request.romId === romId
  ) {
    return arrival.request
  }
}

function useReturnPosition(account: string | undefined) {
  const { key } = useLocation()
  const [saved, setSaved] = useState(() => returning?.from === key && returning.account === account ? returning : undefined)
  useLayoutEffect(() => {
    if (saved && saved === returning) {
      cancelGameLaunch()
      setSaved(undefined)
    }
  }, [saved])
  return saved?.from === key && saved.account === account ? saved : undefined
}

export function useGameListReturn(account: string | undefined, view: GameView) {
  const saved = useReturnPosition(account)
  return saved?.view === view ? saved : undefined
}

export function useSearchReturn(account: string | undefined) {
  const saved = useReturnPosition(account)
  return saved?.view === 'system' ? saved : undefined
}
