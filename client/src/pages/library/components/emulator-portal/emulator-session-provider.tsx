import type { Nostalgist } from 'nostalgist'
import {
  createContext,
  type Dispatch,
  type ReactNode,
  type SetStateAction,
  useContext,
  useEffect,
  useLayoutEffect,
  useMemo,
  useReducer,
  useState,
} from 'react'
import type { Blocker } from 'react-router'
import { attempt, attemptAsync } from 'es-toolkit'
import type { CoreName } from '#@/constants/core.ts'
import type { MountedPlaylistState } from '#@/constants/mounted-library.ts'
import {
  useEmulatorLaunched,
  useIsFullscreen,
  useIsGameOverlayPendingAtom,
  useShowGameOverlayContent,
  useSpatialNavigationPaused,
} from '#@/pages/library/atoms.ts'
import { useGamepadMapping, type GamepadMapping } from '#@/pages/library/hooks/use-gamepad-mapping.ts'
import { useRom } from '#@/pages/library/hooks/use-rom.ts'
import type { InGameSaveSession } from '#@/pages/library/utils/in-game-save.ts'
import { createMountedPbpPreparation } from '#@/pages/library/utils/mounted-pbp.ts'
import type { PlaylistPlayback } from '#@/pages/library/utils/mounted-playlist.ts'
import { offCancel } from '../../utils/spatial-navigation.ts'
import { useExitGuard } from './hooks/use-exit-guard.ts'

type MountedPbpPreparation = ReturnType<typeof createMountedPbpPreparation>

export interface PreparedEmulator {
  core: CoreName
  emulator: Nostalgist
  inGameSave?: InGameSaveSession
  mountedPbp?: MountedPbpPreparation
  options: Parameters<typeof Nostalgist.prepare>[0]
  playlistPlayback?: PlaylistPlayback
  resumePlaylistState?: { state: MountedPlaylistState; url: string }
  romId: string
}

type Playback = Pick<PreparedEmulator, 'emulator' | 'playlistPlayback'>
type StartFailure = 'playlist' | 'platform'
type ExitSource = 'pause' | 'playing'

interface DirectSession {
  controller: AbortController
  onExit: () => void
  own: (playback: Playback) => void
  startFresh: boolean
}

function dispose({ emulator, playlistPlayback }: Playback) {
  playlistPlayback?.close()
  if (emulator.getStatus() !== 'terminated') {
    attempt(() => emulator.exit())
  }
}

function useDirectSession(onExit: (() => void) | undefined, startFresh: boolean) {
  const [session, setSession] = useState<DirectSession>()
  const [, setLaunched] = useEmulatorLaunched()
  const [, setFullscreen] = useIsFullscreen()
  const [, setVisible] = useShowGameOverlayContent()
  const [, setPending] = useIsGameOverlayPendingAtom()
  const [, setPaused] = useSpatialNavigationPaused()

  useLayoutEffect(() => {
    if (!onExit) return
    const controller = new AbortController()
    const owned = new Set<Playback>()
    setSession({
      controller,
      onExit() {
        // An explicit exit is already approved when DirectPlayer navigates back.
        controller.abort()
        onExit()
      },
      startFresh,
      own(playback) {
        // A core may finish preparing after Back, before SWR even publishes its result.
        if (controller.signal.aborted) {
          dispose(playback)
          controller.signal.throwIfAborted()
        }
        owned.add(playback)
      },
    })
    return () => {
      controller.abort()
      for (const playback of owned) dispose(playback)
      if (document.fullscreenElement) void attemptAsync(() => document.exitFullscreen())
      offCancel()
      setLaunched(false)
      setFullscreen(false)
      setVisible(false)
      setPending(false)
      setPaused(false)
    }
  }, [onExit, setFullscreen, setLaunched, setPaused, setPending, setVisible, startFresh])
  return session
}

const EmulatorSessionContext = createContext<{
  activeEmulator: PreparedEmulator | null
  blocker: Blocker
  direct?: DirectSession
  emulatorGamepadMapping: GamepadMapping
  exitSource?: ExitSource
  mountedPbp?: MountedPbpPreparation
  startFailure?: StartFailure
  setActiveEmulator: Dispatch<SetStateAction<PreparedEmulator | null>>
  setExitSource: (source?: ExitSource) => void
  setStartFailure: (failure?: StartFailure) => void
} | null>(null)

interface EmulatorSessionProviderProps {
  children: ReactNode
  onExit?: () => void
  startFresh?: boolean
}

export function EmulatorSessionProvider({ children, onExit, startFresh = false }: Readonly<EmulatorSessionProviderProps>) {
  const direct = useDirectSession(onExit, startFresh)
  const { fileId, mountedSource } = useRom()
  const { end, offset } = mountedSource?.pbpEndPatch ?? {}
  const revision = mountedSource?.revision
  const mountedPbp = useMemo(
    () =>
      revision && end !== undefined && offset !== undefined
        ? createMountedPbpPreparation({ fileId, patch: { end, offset }, revision })
        : undefined,
    [fileId, revision, end, offset],
  )
  useEffect(() => mountedPbp?.cancel, [mountedPbp])
  const gamepadMapping = useGamepadMapping()
  const [emulatorGamepadMapping] = useReducer((mapping: GamepadMapping) => mapping, gamepadMapping)
  const [activeEmulator, setActiveEmulator] = useState<PreparedEmulator | null>(null)
  const blocker = useExitGuard(activeEmulator, direct?.controller.signal)
  const [exitSource, setExitSource] = useState<ExitSource>()
  const [startFailure, setStartFailure] = useState<StartFailure>()
  const session = useMemo(
    () => ({
      activeEmulator,
      blocker,
      direct,
      emulatorGamepadMapping,
      exitSource,
      mountedPbp,
      startFailure,
      setActiveEmulator,
      setExitSource,
      setStartFailure,
    }),
    [activeEmulator, blocker, direct, emulatorGamepadMapping, exitSource, mountedPbp, startFailure],
  )

  if (onExit && !direct) return null
  return <EmulatorSessionContext.Provider value={session}>{children}</EmulatorSessionContext.Provider>
}

export function useEmulatorSession() {
  const session = useContext(EmulatorSessionContext)
  if (!session) {
    throw new Error('useEmulatorSession must be used within EmulatorSessionProvider')
  }

  return session
}
