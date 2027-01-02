import { noop } from 'es-toolkit'
import { AnimatePresence, motion } from 'motion/react'
import { useEffect, useId } from 'react'
import { useTranslation } from 'react-i18next'
import { supportsSaveStates } from '#@/constants/core.ts'
import { isExtendedPlatform, platformMap } from '#@/constants/platform.ts'
import { useIsDemo } from '#@/pages/library/hooks/use-demo.ts'
import { useRomCover } from '#@/pages/library/hooks/use-rom-cover.ts'
import { useRom } from '#@/pages/library/hooks/use-rom.ts'
import { focus, offCancel, onCancel } from '#@/pages/library/utils/spatial-navigation.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { SnapshotHint } from '../../game-buttons/snapshot-hint.tsx'
import { useEmulator } from '../hooks/use-emulator.ts'
import { useGameOverlay } from '../hooks/use-game-overlay.ts'
import { ControllerButton } from './controller-button.tsx'
import { GameDiscs } from './game-discs.tsx'
import { GameInputMessage } from './game-input-message.tsx'
import { GameOverlayButtons } from './game-overlay-buttons.tsx'
import { GameStates } from './game-states.tsx'
import { InGameSaveControls } from './in-game-save-controls.tsx'

function handleAnimationComplete(animation: unknown) {
  if (typeof animation === 'object' && animation && 'opacity' in animation && animation.opacity === 1 &&
    !document.activeElement?.closest('.game-overlay')) {
    focus('.game-overlay button')
  }
}

export function GameOverlayContent() {
  const { t } = useTranslation()
  const rom = useRom()
  if (!rom) {
    throw new Error('No rom found')
  }
  const { hide, visible } = useGameOverlay()
  const goodcodes = getRomGoodcodes(rom)
  const { data: cover } = useRomCover(rom)
  const isDemo = useIsDemo()
  const { core, emulator, isFullscreen, playlistPlayback, toggleFullscreen } = useEmulator()
  const canSave = !isDemo && supportsSaveStates(core)
  const saveHint = useId()

  useEffect(() => {
    const status = emulator?.getStatus()
    if (visible) {
      onCancel(hide)
    } else if (status === 'running') {
      onCancel(noop)
    } else {
      offCancel()
    }
    return offCancel
  }, [visible, emulator, hide])

  return (
    <AnimatePresence>
      {visible ? (
        <motion.div
          animate={{ opacity: 1, scale: 1 }}
          className='game-overlay p-safe flex flex-col bg-black/70'
          exit={{ opacity: 0, scale: 1.1 }}
          initial={{ opacity: 0, scale: 1.1 }}
          onAnimationComplete={handleAnimationComplete}
          transition={{ duration: 0.2 }}
        >
          <div className='to-text-transparent h-4 w-full bg-linear-to-b from-black lg:h-32' />

          <div className='flex w-full flex-1 flex-col gap-8 overflow-auto px-4 lg:mx-auto lg:max-w-6xl'>
            <div className='hidden items-center gap-4 lg:flex'>
              <div className='size-30 shrink-0'>
                {cover ? (
                  <img alt={goodcodes.rom} className='size-30 object-contain object-center' src={cover.src} />
                ) : null}
              </div>
              <div className='text-3xl font-semibold'>{goodcodes.rom}</div>
            </div>
            <div className='flex flex-col gap-3'>
              {canSave ? (
                <p className='px-2 text-sm' data-testid='overlay-save-hint' id={saveHint}><SnapshotHint /></p>
              ) : null}
              <div
                aria-describedby={canSave ? saveHint : undefined}
                aria-label={t('emulator.pause')}
                className='game-overlay-buttons flex flex-col gap-2 lg:flex-row lg:gap-5'
                role='group'
              >
                <GameOverlayButtons />
              </div>
            </div>
            {isExtendedPlatform(rom.platform) ? (
              <p className='px-2 text-sm text-white/80'>{t(platformMap[rom.platform].info.notesI18nKey)}</p>
            ) : null}
            <InGameSaveControls />
            {playlistPlayback ? <GameDiscs playback={playlistPlayback} /> : null}
            {canSave ? <GameStates /> : null}
          </div>

          <div className='h-4 w-full bg-linear-to-b from-transparent to-black text-transparent lg:h-32' />

          <div className='absolute bottom-0 hidden h-20 w-full flex-1 items-center justify-end gap-4 px-4 lg:flex'>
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
        </motion.div>
      ) : null}
    </AnimatePresence>
  )
}
