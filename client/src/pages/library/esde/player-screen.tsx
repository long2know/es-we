import { Spinner } from '@fluentui/react-components'
import { type ReactNode, useEffectEvent, useLayoutEffect, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { Button } from '#@/ui/index.ts'
import { useSettingsDialogOpen } from '../atoms.ts'
import { getKeyNameFromCode } from '../utils/keyboard.ts'
import { isDirection, useEsdeGamepad } from './use-esde-gamepad.ts'

interface PlayerScreenProps {
  back?: () => void
  cancelKey?: string
  confirmKey?: string
  error?: ReactNode
  gesture?: { label: string; play: () => void }
  name?: string
  retry?: () => void
  romId: string
}

export function PlayerScreen({
  back, cancelKey, confirmKey, error, gesture, name, retry, romId,
}: Readonly<PlayerScreenProps>) {
  const { t } = useTranslation()
  const [settings] = useSettingsDialogOpen()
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

  useEsdeGamepad(Boolean(back) && !settings, (action) => {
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
  })

  return (
    <main
      className='fixed inset-0 z-40 flex flex-col items-center justify-center-safe gap-6 overflow-auto bg-slate-950 p-6 text-center text-white'
      data-rom-id={romId}
      data-status={status}
      data-testid='esde-player'
      ref={panel}
    >
      {name ? <h1 className='max-w-full text-2xl font-semibold wrap-anywhere'>{name}</h1> : null}
      {error ? <div className='max-w-xl' role='alert'>{error}</div> : null}
      {status === 'loading' ? <Spinner appearance='inverted' aria-label={t('common.emulator')} /> : null}
      <div className='flex gap-4'>
        {back ? (
          <Button data-testid='esde-player-back' onClick={back} ref={backButton} size='4'>
            {t('common.back')}
          </Button>
        ) : null}
        {retry ? (
          <Button data-testid='esde-player-retry' onClick={retry} ref={actionButton} size='4'>
            {t('common.retry')}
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
