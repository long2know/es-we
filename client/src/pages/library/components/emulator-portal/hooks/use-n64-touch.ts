import { useLayoutEffect, useMemo } from 'react'
import { createN64Touch } from '#@/pages/library/utils/n64-input.ts'
import { useEmulatorSession } from '../emulator-session-provider.tsx'

export type { N64TouchButton } from '#@/pages/library/utils/n64-input.ts'

export function useN64Touch() {
  const { activeEmulator } = useEmulatorSession()
  const emulator = activeEmulator?.core === 'mupen64plus_next' ? activeEmulator.emulator : undefined
  const touch = useMemo(() => createN64Touch(emulator), [emulator])

  useLayoutEffect(() => touch.reset, [touch])

  return touch
}
