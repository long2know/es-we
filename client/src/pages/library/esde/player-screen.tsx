import { Spinner } from '@fluentui/react-components'
import { type ReactNode, useEffectEvent, useId, useLayoutEffect, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { useRouteError } from 'react-router'
import { Button } from '#@/ui/index.ts'
import { useSettingsDialogOpen } from '../atoms.ts'
import { getKeyNameFromCode } from '../utils/keyboard.ts'
import { type BrowseAction, isDirection, useEsdeGamepad } from './use-esde-gamepad.ts'

interface PlayerScreenProps {
  back?: () => void
  cancelKey?: string
  checkAgain?: boolean
  confirmKey?: string
  error?: ReactNode
  gesture?: { label: string; play: () => void }
  name?: string
  retry?: () => void
  romId: string
}

// The route error screen still needs Back and Retry when its loader returned no input preferences.
function PlayerGamepad({ onAction }: Readonly<{ onAction: (action: BrowseAction) => void }>) {
  useEsdeGamepad(true, onAction)
  return null
}

export function PlayerScreen({
  back, cancelKey, checkAgain, confirmKey, error, gesture, name, retry, romId,
}: Readonly<PlayerScreenProps>) {
  const { t } = useTranslation()
  const routeError = useRouteError()
  const [settings] = useSettingsDialogOpen()
  const checkHelp = useId()
  const panel = useRef<HTMLElement>(null)
  const backButton = useRef<HTMLButtonElement>(null)
  const actionButton = useRef<HTMLButtonElement>(null)
  const status = error ? 'error' : gesture ? 'gesture' : 'loading'

  function confirm() {
    const active = document.activeElement
    if (active instanceof HTMLButtonElement && panel.current?.contains(active)) active.click()
  }

  useLayoutEffect(() => {
    if (status !== 'loading') {
      (actionButton.current ?? backButton.current)?.focus({ preventScroll: true })
    }
  }, [status])

  const handleKey = useEffectEvent((event: KeyboardEvent) => {
    if (event.defaultPrevented || settings || event.isComposing || event.ctrlKey || event.altKey || event.metaKey) return
    const key = getKeyNameFromCode(event.code)
    if (event.key === 'Escape' || event.key === 'Backspace' || (cancelKey && key === cancelKey)) {
      event.preventDefault()
      if (!event.repeat) back?.()
    } else if (confirmKey && key === confirmKey) {
      event.preventDefault()
      if (!event.repeat) confirm()
    } else if (event.repeat && (event.key === 'Enter' || event.key === ' ')) {
      event.preventDefault()
    }
  })

  useLayoutEffect(() => {
    const controller = new AbortController()
    document.addEventListener('keydown', handleKey, { signal: controller.signal })
    return () => controller.abort()
  }, [])

  function handleGamepad(action: BrowseAction) {
    if (action === 'back') {
      back?.()
    } else if (action === 'confirm') {
      confirm()
    } else if (isDirection(action)) {
      const buttons = Array.from(panel.current?.querySelectorAll<HTMLButtonElement>('button:enabled') ?? [])
      const current = buttons.findIndex((button) => button === document.activeElement)
      const step = action === 'left' || action === 'up' ? -1 : 1
      buttons.at(current < 0 ? 0 : (current + step) % buttons.length)?.focus()
    }
  }

  return (
    <main
      className='fixed inset-0 z-40 flex flex-col items-center justify-center-safe gap-6 overflow-auto bg-slate-950 p-6 text-center text-white'
      data-rom-id={romId}
      data-status={status}
      data-testid='esde-player'
      ref={panel}
    >
      {back && !settings && !routeError ? <PlayerGamepad onAction={handleGamepad} /> : null}
      {name ? <h1 className='max-w-full text-2xl font-semibold wrap-anywhere'>{name}</h1> : null}
      {error ? (
        <div className='max-w-xl' role='alert'>
          {error}
          {checkAgain ? (
            <p className='mt-3 text-sm' data-testid='esde-player-check-help' id={checkHelp}>
              {t('esde.browse.checkAgainHelp')}
            </p>
          ) : null}
        </div>
      ) : null}
      {status === 'loading' ? <Spinner appearance='inverted' aria-label={t('common.emulator')} /> : null}
      <div className='flex max-w-full flex-wrap justify-center gap-4'>
        {back ? (
          <Button data-testid='esde-player-back' onClick={back} ref={backButton} size='4'>
            {t('common.back')}
          </Button>
        ) : null}
        {retry ? (
          <Button
            aria-describedby={checkAgain ? checkHelp : undefined}
            data-testid='esde-player-retry'
            onClick={retry}
            ref={actionButton}
            size='4'
          >
            {t(checkAgain ? 'esde.browse.checkAgain' : 'common.retry')}
          </Button>
        ) : null}
        {gesture ? (
          <Button onClick={gesture.play} ref={actionButton} size='4'>
            <span aria-hidden className='icon-[mdi--gesture-touch]' />
            {gesture.label}
          </Button>
        ) : null}
      </div>
    </main>
  )
}
