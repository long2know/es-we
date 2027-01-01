import { useTranslation } from 'react-i18next'
import { VirtualGamepadButton } from './virtual-gamepad-button.tsx'

export function VirtualGamepadDirections({ cButtons = false }: Readonly<{ cButtons?: boolean }>) {
  const { t } = useTranslation()
  const up = t('emulator.touchUp')
  const down = t('emulator.touchDown')
  const left = t('emulator.touchLeft')
  const right = t('emulator.touchRight')

  if (cButtons) {
    return (
      <div className='touch-diamond touch-c'>
        <VirtualGamepadButton control='c-up' title={`C ${up}`}>C↑</VirtualGamepadButton>
        <VirtualGamepadButton control='c-left' title={`C ${left}`}>C←</VirtualGamepadButton>
        <VirtualGamepadButton control='c-right' title={`C ${right}`}>C→</VirtualGamepadButton>
        <VirtualGamepadButton control='c-down' title={`C ${down}`}>C↓</VirtualGamepadButton>
      </div>
    )
  }

  return (
    <div className='touch-dpad'>
      <VirtualGamepadButton control='up-left' title={`${up}, ${left}`}>↖</VirtualGamepadButton>
      <VirtualGamepadButton control='up' title={up}>↑</VirtualGamepadButton>
      <VirtualGamepadButton control='up-right' title={`${up}, ${right}`}>↗</VirtualGamepadButton>
      <VirtualGamepadButton control='left' title={left}>←</VirtualGamepadButton>
      <VirtualGamepadButton control='right' title={right}>→</VirtualGamepadButton>
      <VirtualGamepadButton control='down-left' title={`${down}, ${left}`}>↙</VirtualGamepadButton>
      <VirtualGamepadButton control='down' title={down}>↓</VirtualGamepadButton>
      <VirtualGamepadButton control='down-right' title={`${down}, ${right}`}>↘</VirtualGamepadButton>
    </div>
  )
}
