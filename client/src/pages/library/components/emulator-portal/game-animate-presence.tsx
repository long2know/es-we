import { delay } from 'es-toolkit'
import { isMatch } from 'es-toolkit/compat'
import { AnimatePresence, motion, type TargetAndTransition } from 'motion/react'
import { useLayoutEffect } from 'react'
import { useLaunchButton } from '../../atoms.ts'
import { useEmulator } from './hooks/use-emulator.ts'

export function GameAnimatePresence() {
  const { emulator, launched, start } = useEmulator()
  const animateStyle = { height: '100%', left: 0, top: 0, width: '100%' }
  const [launchButton] = useLaunchButton()
  const rect = launchButton?.getBoundingClientRect()
  const initialStyle = rect ? { height: rect.height, left: rect.left, top: rect.top, width: rect.width } : {}

  // An unsuccessful start unmounts the portal without an exit animation.
  useLayoutEffect(() => () => document.body.classList.remove('overflow-hidden'), [])

  async function handleAnimationComplete(definition: TargetAndTransition) {
    if (isMatch(definition, animateStyle) && emulator) {
      document.body.classList.add('overflow-hidden')
      await delay(0)
      await start()
    } else {
      document.body.classList.remove('overflow-hidden')
    }
  }

  return (
    <AnimatePresence>
      {launched ? (
        <motion.div
          animate={{ ...animateStyle, backgroundColor: 'black', opacity: 1 }}
          className='pointer-events-none fixed z-20 bg-black'
          exit={{ ...initialStyle, backgroundColor: 'var(--primary)', opacity: 0.5 }}
          initial={{ ...initialStyle, backgroundColor: 'var(--primary)', opacity: 1 }}
          onAnimationComplete={handleAnimationComplete}
          transition={{ duration: 0.2 }}
        />
      ) : null}
    </AnimatePresence>
  )
}
