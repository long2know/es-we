import { attempt } from 'es-toolkit'
import { useLayoutEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { useEmulatorLaunched } from '#@/pages/library/atoms.ts'
import { useGamepads } from '#@/pages/library/hooks/use-gamepads.ts'
import { usePreference } from '#@/pages/library/hooks/use-preference.ts'
import { useRom } from '#@/pages/library/hooks/use-rom.ts'
import { useEmulatorSession } from '../emulator-session-provider.tsx'
import { useGameOverlay } from '../hooks/use-game-overlay.ts'
import { useN64Touch } from '../hooks/use-n64-touch.ts'
import { bindTouchInput, type TouchLayout } from './touch-input.ts'
import { VirtualGamepadButton } from './virtual-gamepad-button.tsx'
import { VirtualGamepadDirections } from './virtual-gamepad-directions.tsx'
import './virtual-gamepad.css'

export function GameOverlayVirtualGamepad() {
  const { t } = useTranslation()
  const { connected } = useGamepads()
  const { show, visible: paused } = useGameOverlay()
  const [launched] = useEmulatorLaunched()
  const { basePath, currentUser } = useGlobalLoaderData()
  const { platform } = useRom()
  const { preference } = usePreference()
  const { activeEmulator } = useEmulatorSession()
  const touch = useN64Touch()
  const emulator = activeEmulator?.emulator
  const n64 = activeEmulator?.core === 'mupen64plus_next' ? touch : undefined
  const puae = activeEmulator?.core === 'puae'
  const storageKey = `es-we:${basePath}:${currentUser?.id ?? 'demo'}:touch-layout`
  const [preferredLayout, setPreferredLayout] = useState<TouchLayout>(() =>
    attempt(() => localStorage.getItem(storageKey))[1] === 'dpad' ? 'dpad' : 'stick',
  )
  const [override, setOverride] = useState<{ connected: boolean; visible: boolean }>()
  const [stickVisible, showStick] = useState(false)
  const surface = useRef<HTMLDivElement>(null)
  const gamepadVisible = override?.connected === connected ? override.visible : !connected
  const enabled = launched && !paused && gamepadVisible
  // PUAE needs the uncovered canvas for mouse input, including the left side.
  const layout = puae ? 'dpad' : preferredLayout

  useLayoutEffect(() => {
    if (enabled && emulator && surface.current) {
      return bindTouchInput(surface.current, emulator, n64, showStick)
    }
  }, [enabled, emulator, layout, n64])

  if (!launched || paused || !emulator) return null

  function toggleLayout() {
    const next = layout === 'stick' ? 'dpad' : 'stick'
    setPreferredLayout(next)
    attempt(() => localStorage.setItem(storageKey, next))
  }

  const rewindEnabled =
    !puae && !activeEmulator.playlistPlayback && !activeEmulator.inGameSave && preference.emulator.platform[platform].rewindEnabled
  const basic = ['nes', 'famicom', 'gb', 'gbc', 'ngp', 'ngpc'].includes(platform)
  const twoButtons = layout === 'stick' && (basic || platform === 'gba')
  const shoulders = basic ? 0 : n64 || ['gba', 'sfc', 'snes'].includes(platform) ? 1 : 2

  return (
    <div className='pointer-events-none! lg:hidden'>
      <div className='touch-gamepad' ref={surface}>
        <div className='absolute top-0 left-0 flex gap-1.5'>
          <VirtualGamepadButton control='pause' onActivate={show} title={t('emulator.pause')}>
            <span className='icon-[mdi--pause] size-5' />
          </VirtualGamepadButton>
          {enabled && rewindEnabled ? (
            <VirtualGamepadButton control='rewind' title={t('emulator.rewind')}>
              <span className='icon-[mdi--rewind] size-5' />
            </VirtualGamepadButton>
          ) : null}
          {enabled && !puae ? (
            <VirtualGamepadButton control='fast-forward' title={t('emulator.fastForward')}>
              <span className='icon-[mdi--fast-forward] size-5' />
            </VirtualGamepadButton>
          ) : null}
        </div>
        <div className='absolute top-0 right-0 flex gap-1.5'>
          {enabled && !puae ? (
            <VirtualGamepadButton
              control='layout'
              layout={layout}
              onActivate={toggleLayout}
              title={layout === 'stick' ? t('emulator.touchDpad') : t('emulator.touchStick')}
            >
              {layout === 'stick' ? (
                <span className='icon-[mdi--gamepad] size-5' />
              ) : (
                <span className='icon-[mdi--circle-double] size-5' />
              )}
            </VirtualGamepadButton>
          ) : null}
          <VirtualGamepadButton
            control='visibility'
            onActivate={() => setOverride({ connected, visible: !gamepadVisible })}
            title={gamepadVisible ? t('emulator.touchHide') : t('emulator.touchShow')}
          >
            {gamepadVisible ? (
              <span className='icon-[mdi--eye-off-outline] size-5' />
            ) : (
              <span className='icon-[mdi--gamepad-variant] size-5' />
            )}
          </VirtualGamepadButton>
        </div>
        {enabled ? (
          <>
            <div className='touch-play'>
              {layout === 'stick' ? (
                <div aria-label={t('emulator.touchMove')} className='touch-stick-zone' data-testid='touch-stick-zone' role='group'>
                  {stickVisible ? (
                    <div aria-hidden className='touch-stick' data-testid='touch-stick'>
                      <span />
                    </div>
                  ) : null}
                </div>
              ) : (
                <VirtualGamepadDirections />
              )}
              {shoulders ? (
                <div className='touch-left-shoulder flex gap-1.5'>
                  <VirtualGamepadButton control='l'>{shoulders === 2 ? 'L1' : 'L'}</VirtualGamepadButton>
                  {shoulders === 2 ? <VirtualGamepadButton control='l2' /> : null}
                </div>
              ) : null}
              {n64 ? (
                <div className='touch-n64'>
                  <VirtualGamepadButton control='r' />
                  <VirtualGamepadDirections cButtons />
                  <VirtualGamepadButton className='touch-face' control='b' />
                  <VirtualGamepadButton control='z' />
                  <VirtualGamepadButton className='touch-face' control='a' />
                </div>
              ) : (
                <div className='absolute right-0 bottom-0 flex flex-col items-end gap-2'>
                  {shoulders ? (
                    <div className='flex gap-1.5'>
                      {shoulders === 2 ? <VirtualGamepadButton control='r2' /> : null}
                      <VirtualGamepadButton control='r'>{shoulders === 2 ? 'R1' : 'R'}</VirtualGamepadButton>
                    </div>
                  ) : null}
                  {twoButtons ? (
                    <div className='flex items-start gap-2'>
                      <VirtualGamepadButton className='touch-face mt-5' control='b' />
                      <VirtualGamepadButton className='touch-face' control='a' />
                    </div>
                  ) : (
                    <div className='touch-diamond'>
                      <VirtualGamepadButton control='x' />
                      <VirtualGamepadButton control='y' />
                      <VirtualGamepadButton control='a' />
                      <VirtualGamepadButton control='b' />
                    </div>
                  )}
                </div>
              )}
            </div>
            <div className='absolute bottom-0 left-1/2 flex -translate-x-1/2 gap-2'>
              {n64 ? null : <VirtualGamepadButton control='select'>{t('common.select')}</VirtualGamepadButton>}
              <VirtualGamepadButton control='start'>{t('emulator.start')}</VirtualGamepadButton>
            </div>
          </>
        ) : null}
      </div>
    </div>
  )
}
