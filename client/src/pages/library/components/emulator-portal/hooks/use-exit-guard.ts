import { useCallback, useEffect } from 'react'
import { useBlocker } from 'react-router'
import { useEmulatorLaunched } from '#@/pages/library/atoms.ts'
import { useIsDemo } from '#@/pages/library/hooks/use-demo.ts'
import type { PreparedEmulator } from '../emulator-session-provider.tsx'

export function useExitGuard(session: PreparedEmulator | null, signal?: AbortSignal) {
  const [launched] = useEmulatorLaunched()
  const isDemo = useIsDemo()
  const enabled = launched && !isDemo && Boolean(session)
  const shouldBlock = useCallback(() => {
    if (!enabled || signal?.aborted || (session?.playlistPlayback && !session.playlistPlayback.hasStarted())) return false
    const status = session?.emulator.getStatus()
    return status === 'running' || status === 'paused'
  }, [enabled, session, signal])
  const blocker = useBlocker(shouldBlock)

  useEffect(() => {
    if (!enabled || blocker.state === 'proceeding') return
    const controller = new AbortController()
    window.addEventListener('beforeunload', (event) => {
      if (shouldBlock()) {
        event.preventDefault()
        event.returnValue = true
      }
    }, { signal: controller.signal })
    return () => controller.abort()
  }, [blocker.state, enabled, shouldBlock])

  return blocker
}
