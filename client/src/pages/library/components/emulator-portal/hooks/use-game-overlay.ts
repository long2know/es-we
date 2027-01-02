import { delay } from 'es-toolkit'
import { useStore } from 'jotai'
import type { MouseEvent } from 'react'
import { showGameOverlayContentAtom, useIsGameOverlayPendingAtom, useShowGameOverlayContent } from '#@/pages/library/atoms.ts'
import { useIsDemo } from '#@/pages/library/hooks/use-demo.ts'
import { focus } from '#@/pages/library/utils/spatial-navigation.ts'
import { useEmulatorSession } from '../emulator-session-provider.tsx'
import { useEmulator } from './use-emulator.ts'
import { useGameStates } from './use-game-states.ts'

export function useGameOverlay() {
  const store = useStore()
  const [visible, setVisible] = useShowGameOverlayContent()
  const [isOverlayPending, setIsPending] = useIsGameOverlayPendingAtom()
  const { blocker, direct, exitSource, setExitSource } = useEmulatorSession()
  const { emulator, exit, inGameSave, playlistPlayback } = useEmulator()
  const isDemo = useIsDemo()
  const isPending = isOverlayPending || inGameSave?.phase === 'syncing'
  const { reloadStates } = useGameStates()

  function pause() {
    if (emulator && (!playlistPlayback || playlistPlayback.hasStarted())) {
      const status = emulator.getStatus()
      if (status === 'running' || status === 'paused') {
        emulator.pause()
        setVisible(true)
        return true
      }
    }
    return false
  }

  async function show() {
    if (pause()) await reloadStates()
  }

  async function exitGame() {
    setExitSource()
    setVisible(false)
    if (blocker.state === 'blocked') {
      // Replay the original transition, not DirectPlayer's separate navigate(-1).
      if (!direct) void exit({ discard: true })
      blocker.proceed()
      return
    }
    await exit({ reloadAfterExit: true })
  }

  async function requestExit(event?: MouseEvent<HTMLButtonElement>) {
    if (isPending || exitSource) return
    if (isDemo) {
      await exitGame()
      return
    }
    if (!visible && !pause()) return
    if (!visible) focus(emulator?.getCanvas())
    else if (event) focus(event.currentTarget)
    else if (!document.activeElement?.closest('.game-overlay')) focus('.game-overlay button')
    setExitSource(visible ? 'pause' : 'playing')
  }

  async function hide() {
    if (isPending) {
      return
    }
    if (exitSource) {
      if (blocker.state === 'blocked') blocker.reset()
      setExitSource()
      if (exitSource === 'pause') return
    }
    setVisible(false)
    focus('canvas')
    await delay(100)
    if (!store.get(showGameOverlayContentAtom) && emulator?.getStatus() === 'paused') emulator.resume()
  }

  async function toggle() {
    await (visible ? hide() : show())
  }

  return { exitGame, exitSource, hide, isPending, requestExit, setIsPending, show, toggle, visible }
}
