import { useEffect, useLayoutEffect } from 'react'
import { createPortal } from 'react-dom'
import { useNavigation } from 'react-router'
import { ThemePortal } from '#@/pages/components/theme-portal.tsx'
import { keepScreenAwake } from '../../utils/screen-wake-lock.ts'
import { useEmulatorSession } from './emulator-session-provider.tsx'
import { GameAnimatePresence } from './game-animate-presence.tsx'
import { GameOverlay } from './game-overlay/game-overlay.tsx'
import { useAutosave } from './hooks/use-autosave.ts'
import { useEmulator } from './hooks/use-emulator.ts'

export function EmulatorPortal() {
  const navigation = useNavigation()
  const { direct } = useEmulatorSession()
  const { exit, launched } = useEmulator()
  useAutosave()

  useEffect(() => {
    if (launched) return keepScreenAwake()
  }, [launched])

  useLayoutEffect(() => {
    if (!direct && navigation.state === 'loading') {
      ;(async () => {
        await exit()
      })()
    }
    document.body.style.removeProperty('overflow')
  }, [direct, exit, navigation.state])

  // Nostalgist appends its canvas to the body. Only the controls belong above it in Fluent's portal.
  return (
    <>
      {!direct && createPortal(<GameAnimatePresence />, document.body)}
      <ThemePortal>
        <GameOverlay />
      </ThemePortal>
    </>
  )
}
