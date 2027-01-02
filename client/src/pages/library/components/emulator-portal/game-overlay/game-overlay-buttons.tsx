import { useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { supportsSaveStates } from '#@/constants/core.ts'
import { useIsDemo } from '#@/pages/library/hooks/use-demo.ts'
import { focus } from '#@/pages/library/utils/spatial-navigation.ts'
import { useEmulator } from '../hooks/use-emulator.ts'
import { useGameOverlay } from '../hooks/use-game-overlay.ts'
import { useGameStates } from '../hooks/use-game-states.ts'
import { GameExitDialog } from './game-exit-dialog.tsx'
import { GameOverlayButton } from './game-overlay-button.tsx'

export function GameOverlayButtons() {
  const { t } = useTranslation()
  const { core, emulator, playlist } = useEmulator()
  const canSave = supportsSaveStates(core)
  const { saveManualState } = useGameStates()
  const { exitGame, exitSource, hide, isPending, requestExit, setIsPending } = useGameOverlay()
  const isDemo = useIsDemo()
  const exitDialog = useRef<HTMLDialogElement>(null)
  const [saveFailed, setSaveFailed] = useState(false)
  const saveError = saveFailed && (playlist ? t('error.failedToSavePlaylistState') : t('emulator.saveFailed'))

  async function handleClickResume() {
    await hide()
  }

  async function handleClickRestart() {
    await hide()
    emulator?.restart()
  }

  async function finishExit() {
    // Classic restores launch-button focus before React unmounts the modal.
    exitDialog.current?.close()
    await exitGame()
  }

  async function saveState(andExit: boolean) {
    if (isPending || !canSave || isDemo) return
    setSaveFailed(false)
    setIsPending(true)
    try {
      await saveManualState()
    } catch {
      setSaveFailed(true)
      return
    } finally {
      setIsPending(false)
    }
    if (andExit) await finishExit()
    else focus('.game-overlay button')
  }

  async function handleClickSaveExit() {
    await saveState(true)
  }

  return (
    <>
      <GameOverlayButton
        dataSnLeft='.game-overlay-buttons button:last-child'
        disabled={isPending}
        onClick={handleClickResume}
      >
        <span className='icon-[mdi--play] size-5' />
        {t('game.resume')}
      </GameOverlayButton>

      {canSave ? (
        <GameOverlayButton disabled={isDemo || isPending} onClick={() => saveState(false)}>
          <span className='icon-[mdi--content-save] size-5' />
          {t('emulator.saveState')}
        </GameOverlayButton>
      ) : null}

      <div className='hidden lg:block lg:flex-1' />

      <GameOverlayButton disabled={isPending} onClick={handleClickRestart}>
        <span className='icon-[mdi--restart] size-5' />
        {t('emulator.restart')}
      </GameOverlayButton>

      <GameOverlayButton
        dataSnRight={canSave ? undefined : '.game-overlay-buttons button:first-child'}
        disabled={isPending}
        onClick={requestExit}
      >
        <span className='icon-[mdi--exit-to-app] size-5' />
        {t('common.exit')}
      </GameOverlayButton>

      {canSave ? (
        <GameOverlayButton
          dataSnRight='.game-overlay-buttons button:first-child'
          disabled={isDemo || isPending}
          onClick={handleClickSaveExit}
        >
          <span className='icon-[mdi--location-exit] size-5' />
          {t('emulator.saveAndExit')}
        </GameOverlayButton>
      ) : null}
      {exitSource ? (
        <GameExitDialog
          canSave={canSave}
          error={saveError}
          onCancel={hide}
          onExit={finishExit}
          onSaveAndExit={handleClickSaveExit}
          pending={isPending}
          ref={exitDialog}
        />
      ) : saveError ? (
        <p className='text-sm text-red-300' role='alert'>
          {saveError}
        </p>
      ) : null}
    </>
  )
}
