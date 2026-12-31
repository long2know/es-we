import { useLayoutEffect } from 'react'
import { createPortal } from 'react-dom'
import { useNavigation } from 'react-router'
import { ThemePortal } from '#@/pages/components/theme-portal.tsx'
import { GameAnimatePresence } from './game-animate-presence.tsx'
import { GameOverlay } from './game-overlay/game-overlay.tsx'
import { useEmulator } from './hooks/use-emulator.ts'

export function EmulatorPortal() {
  const navigation = useNavigation()
  const { exit } = useEmulator()

  useLayoutEffect(() => {
    if (navigation.state === 'loading') {
      ;(async () => {
        await exit()
      })()
    }
    document.body.style.removeProperty('overflow')
  }, [exit, navigation.state])

  // Nostalgist appends its canvas to the body. Only the controls belong above it in Fluent's portal.
  return (
    <>
      {createPortal(<GameAnimatePresence />, document.body)}
      <ThemePortal>
        <GameOverlay />
      </ThemePortal>
    </>
  )
}
