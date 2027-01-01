import { clsx } from 'clsx'
import { AnimatePresence, motion } from 'motion/react'
import { useTranslation } from 'react-i18next'
import { useEmulatorLaunched } from '#@/pages/library/atoms.ts'
import { useRom } from '#@/pages/library/hooks/use-rom.ts'
import { useEmulator } from '../hooks/use-emulator.ts'
import { useGameOverlay } from '../hooks/use-game-overlay.ts'
import { useMouseIdle } from '../hooks/use-mouse-idle.ts'
import { ControllerButton } from './controller-button.tsx'
import { GameInputMessage } from './game-input-message.tsx'

export function GameOverlayController() {
  const { t } = useTranslation()
  const rom = useRom()
  if (!rom) {
    throw new Error('No rom found')
  }
  const idle = useMouseIdle(3000)
  const { hide, show, visible } = useGameOverlay()
  const { core, emulator, exit, isFullscreen, toggleFullscreen } = useEmulator()
  const ds = rom.platform === 'nds'
  const vice = rom.platform === 'c64' || rom.platform === 'vic20'
  const [launched] = useEmulatorLaunched()

  async function handleClickExit() {
    await Promise.all([hide(), exit({ reloadAfterExit: true })])
  }

  async function handleClickPause() {
    await show()
  }

  const controllerVisible = launched && !idle && !visible

  return (
    <AnimatePresence>
      {controllerVisible ? (
        <motion.div
          animate={{ opacity: 1 }}
          className={clsx('hidden flex-col lg:flex', {
            'pointer-events-none! [&_button]:pointer-events-auto': core === 'puae' || ds,
            'justify-between': !ds,
          })}
          exit={{ opacity: 0 }}
          initial={{ opacity: 0 }}
          role='toolbar'
          transition={{ duration: 0.2 }}
        >
          <div className={ds ? 'absolute top-0 right-0 z-10' : undefined}>
            <div className={clsx('flex h-20 w-full items-center justify-end px-4', !ds && 'bg-linear-to-b from-black/70 to-black/40')}>
              <ControllerButton onClick={handleClickExit} title={t('common.exit')}>
                <span className='icon-[mdi--close]' />
              </ControllerButton>
            </div>
            {ds ? null : <div className='h-20 bg-linear-to-b from-black/40 to-transparent' />}
          </div>

          <div>
            {ds ? null : <div className='h-20 bg-linear-to-b from-transparent to-black/40' />}
            <div className={clsx('flex h-20 w-full items-center px-4', ds ? 'bg-black/50 pr-16' : 'bg-linear-to-b from-black/40 to-black/70')}>
              <ControllerButton onClick={handleClickPause} title={t('emulator.pause')}>
                <span className='icon-[mdi--pause]' />
              </ControllerButton>
              {vice ? (
                <ControllerButton
                  aria-label={t('emulator.viceKeyboard')}
                  onClick={() => emulator?.press('select')}
                  onMouseDown={(event) => event.preventDefault()}
                  title={t('emulator.viceKeyboard')}
                >
                  <span className='icon-[mdi--keyboard]' />
                </ControllerButton>
              ) : null}
              <div className='hidden flex-1 items-center justify-center gap-4 lg:flex'>
                <GameInputMessage />
              </div>
              {isFullscreen ? (
                <ControllerButton onClick={toggleFullscreen} title={t('emulator.exitFullscreen')}>
                  <span className='icon-[mdi--fullscreen-exit]' />
                </ControllerButton>
              ) : (
                <ControllerButton onClick={toggleFullscreen} title={t('emulator.fullscreen')}>
                  <span className='icon-[mdi--fullscreen]' />
                </ControllerButton>
              )}
            </div>
          </div>
        </motion.div>
      ) : null}
    </AnimatePresence>
  )
}
