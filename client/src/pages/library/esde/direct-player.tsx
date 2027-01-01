import { useCallback, useEffect, useEffectEvent, useLayoutEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigate, useNavigation, useRevalidator } from 'react-router'
import { SWRConfig } from 'swr'
import { metadata } from '#@/constants/metadata.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { useSettingsDialogOpen } from '../atoms.ts'
import { EmulatorPortal } from '../components/emulator-portal/emulator-portal.tsx'
import { EmulatorSessionProvider, useEmulatorSession } from '../components/emulator-portal/emulator-session-provider.tsx'
import { useEmulator } from '../components/emulator-portal/hooks/use-emulator.ts'
import { BioseMissingMessage } from '../components/game-buttons/biose-missing-message.tsx'
import {
  needsLaunchGesture,
  useLaunchError,
  useMissingBioses,
  useUnsupportedReason,
} from '../components/game-buttons/launch-checks.ts'
import { FocusIndicator } from '../components/library-layout/focus-indicator.tsx'
import { SettingsDialog } from '../components/library-layout/layout-menu/settings-dialog/settings-dialog.tsx'
import { useInputMapping } from '../hooks/use-input-mapping.ts'
import { useRom } from '../hooks/use-rom.ts'
import { PlayerScreen } from './player-screen.tsx'

interface LaunchFailure {
  error: unknown
  playlistStartFailed?: boolean
}

// Prepared cores are single-use. Keep them out of the account cache, including on retry.
const sessionCache = { provider: () => new Map() }

export function DirectPlayer({ startFresh }: Readonly<{ startFresh: boolean }>) {
  const { t } = useTranslation()
  const rom = useRom()
  const name = rom.gameName || getRomGoodcodes(rom).rom || rom.fileName
  const navigate = useNavigate()
  const navigation = useNavigation()
  const { revalidate } = useRevalidator()
  const [failure, setFailure] = useState<LaunchFailure>()
  const [manual, setManual] = useState(
    () => needsLaunchGesture && navigator.maxTouchPoints > 0 && navigator.userActivation?.hasBeenActive === false,
  )
  const [settingsOpen, setSettingsOpen] = useSettingsDialogOpen()
  const [exiting, setExiting] = useState(false)
  const leaving = useRef(false)
  const { cancelKey, confirmKey } = useInputMapping()
  const unsupported = useUnsupportedReason()
  const missing = useMissingBioses()
  const message = useLaunchError(failure?.error, Boolean(failure?.playlistStartFailed))
  const unavailable = rom.mountedSource && !rom.mountedSource.available
  const back = useCallback(() => {
    if (!leaving.current) {
      leaving.current = true
      setExiting(true)
      void navigate(-1)
    }
  }, [navigate])

  useLayoutEffect(() => {
    leaving.current = navigation.state !== 'idle'
    if (leaving.current) {
      // If navigation is interrupted, require an explicit retry instead of reopening the core.
      setFailure({ error: undefined })
      setSettingsOpen(false)
    } else {
      setExiting(false)
    }
  }, [navigation.state, setSettingsOpen])

  const fail = useCallback((failure: LaunchFailure) => {
    if (!manual && failure.error instanceof DOMException && failure.error.name === 'NotAllowedError') {
      setManual(true)
    } else {
      setFailure(failure)
    }
  }, [manual])

  if (exiting || navigation.state !== 'idle') return <PlayerScreen name={name} romId={rom.id} />

  const error =
    unsupported ||
    (unavailable && t('game.metadataRepair.source-unavailable')) ||
    (missing?.length ? <BioseMissingMessage bioses={missing} /> : null) ||
    (failure && message)
  const screen = { back, cancelKey, confirmKey, name, romId: rom.id }

  return (
    <>
      <title>{`${name} - ${metadata.title}`}</title>
      {error || settingsOpen ? (
        <>
          <PlayerScreen {...screen} error={error} retry={failure ? () => setFailure(undefined) : revalidate} />
          <SettingsDialog esde onOpenChange={setSettingsOpen} open={settingsOpen} />
        </>
      ) : (
        <SWRConfig key={manual ? 'gesture' : 'auto'} value={sessionCache}>
          <EmulatorSessionProvider onExit={back} startFresh={startFresh}>
            <DirectSession {...screen} fail={fail} manual={manual} />
          </EmulatorSessionProvider>
        </SWRConfig>
      )}
    </>
  )
}

interface SessionProps {
  back: () => void
  cancelKey?: string
  confirmKey?: string
  fail: (failure: LaunchFailure) => void
  manual: boolean
  name: string
  romId: string
}

function DirectSession({ fail, manual, ...screen }: Readonly<SessionProps>) {
  const { t } = useTranslation()
  const { state } = useRevalidator()
  const { activeEmulator, direct } = useEmulatorSession()
  const { emulator, error, isPreparing, launch, launched, playlist, resumeState } = useEmulator()
  const started = useRef(false)
  const signal = direct?.controller.signal
  const ready = !activeEmulator && !isPreparing && !error && state === 'idle' && emulator?.getStatus() === 'initial'

  async function play() {
    if (!ready || started.current || !signal || signal.aborted) return
    started.current = true
    try {
      await launch({ withState: Boolean(resumeState) })
    } catch (error) {
      if (!signal.aborted) fail({ error, playlistStartFailed: Boolean(playlist) })
    }
  }

  const autoPlay = useEffectEvent(play)
  useEffect(() => {
    if (error || emulator?.getStatus() === 'terminated') {
      if (!signal?.aborted) fail({ error })
    } else if (ready && !manual) {
      void autoPlay()
    }
  }, [emulator, error, fail, manual, ready, signal])

  if (!launched) {
    const gesture = ready && manual ? { label: t(resumeState ? 'game.resume' : 'esde.browse.play'), play } : undefined
    return <PlayerScreen {...screen} gesture={gesture} />
  }

  return (
    <main className='fixed inset-0 bg-black' data-rom-id={screen.romId} data-status='playing' data-testid='esde-player'>
      <EmulatorPortal />
      <FocusIndicator />
    </main>
  )
}
