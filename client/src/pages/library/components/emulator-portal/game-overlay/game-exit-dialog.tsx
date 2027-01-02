import { type RefObject, useId, useLayoutEffect } from 'react'
import { useTranslation } from 'react-i18next'
import { Button } from '#@/ui/index.ts'

interface GameExitDialogProps {
  canSave: boolean
  error: string | false
  onCancel: () => void
  onExit: () => void
  onSaveAndExit: () => void
  pending: boolean
  ref: RefObject<HTMLDialogElement | null>
}

// Keep spatial navigation in the modal even though the pause controls remain mounted.
function directions(previous: string, next: string) {
  return {
    'data-sn-down': `[data-exit-action="${next}"]`,
    'data-sn-enabled': true,
    'data-sn-left': `[data-exit-action="${previous}"]`,
    'data-sn-right': `[data-exit-action="${next}"]`,
    'data-sn-up': `[data-exit-action="${previous}"]`,
  }
}

export function GameExitDialog({
  canSave, error, onCancel, onExit, onSaveAndExit, pending, ref,
}: Readonly<GameExitDialogProps>) {
  const { t } = useTranslation()
  const title = useId()
  const description = useId()

  useLayoutEffect(() => {
    const modal = ref.current
    if (!modal) return
    modal.showModal()
    return () => modal.close()
  }, [ref])

  return (
    <dialog
      aria-describedby={description}
      aria-labelledby={title}
      aria-modal
      className='m-auto max-h-[calc(100dvh-2rem)] w-[calc(100vw-2rem)] max-w-sm overflow-auto overscroll-contain rounded-xl bg-(--colorNeutralBackground1) p-6 text-(--colorNeutralForeground1) shadow-xl backdrop:bg-black/70'
      onCancel={(event) => {
        event.preventDefault()
        onCancel()
      }}
      ref={ref}
      role='alertdialog'
    >
      <h2 className='mb-2 text-xl font-semibold' id={title}>{t('emulator.exitTitle')}</h2>
      <p id={description}>{t(canSave ? 'emulator.exitWarning' : 'emulator.exitWarningUnsupported')}</p>
      {error ? <p className='mt-3 text-(--colorStatusDangerForeground1)' role='alert'>{error}</p> : null}
      <div className='mt-5 grid gap-3 [&_button:focus]:outline-2! [&_button:focus]:outline-offset-2! [&_button:focus]:outline-(--colorStrokeFocus2)!'>
        <Button
          {...directions('discard', canSave ? 'save' : 'discard')}
          data-exit-action='cancel'
          disabled={pending}
          onClick={onCancel}
          size='4'
          variant='soft'
        >
          {t('common.cancel')}
        </Button>
        {canSave ? (
          <Button
            {...directions('cancel', 'discard')}
            data-exit-action='save'
            disabledFocusable={pending}
            loading={pending}
            onClick={onSaveAndExit}
            size='4'
          >
            {t('emulator.saveAndExit')}
          </Button>
        ) : null}
        <Button
          {...directions(canSave ? 'save' : 'cancel', 'cancel')}
          color='red'
          data-exit-action='discard'
          disabled={pending}
          onClick={onExit}
          size='4'
          variant='outline'
        >
          {t('emulator.exitWithoutSaving')}
        </Button>
      </div>
    </dialog>
  )
}
