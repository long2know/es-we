import { attempt, attemptAsync, delay, noop } from 'es-toolkit'
import type { Nostalgist } from 'nostalgist'
import { useEffect, useMemo } from 'react'
import { useLoaderData, useRevalidator } from 'react-router'
import useSWRImmutable from 'swr/immutable'
import { client, parseResponse } from '#@/api/client.ts'
import { type CoreName, supportsSaveStates } from '#@/constants/core.ts'
import { isInGameSaveCandidate } from '#@/constants/in-game-save.ts'
import { isCompatiblePlaylistState } from '#@/constants/mounted-library.ts'
import { getPuaePreference } from '#@/constants/preference.ts'
import type { Rom, State } from '#@/api/models.ts'
import {
  useEmulatorLaunched,
  useIsFullscreen,
  useIsGameOverlayPendingAtom,
  useLaunchButton,
  useShowGameOverlayContent,
  useSpatialNavigationPaused,
} from '#@/pages/library/atoms.ts'
import { useIsDemo } from '#@/pages/library/hooks/use-demo.ts'
import { useRom } from '#@/pages/library/hooks/use-rom.ts'
import { getFileUrl } from '#@/pages/library/utils/file.ts'
import {
  type InGameSaveState,
  preloadInGameSave,
  prepareDirectGame,
  readCartridgeRam,
  syncInGameSave,
} from '#@/pages/library/utils/in-game-save.ts'
import { prepareMountedPlaylist } from '#@/pages/library/utils/mounted-playlist.ts'
import { enableN64PadStartup, n64InputBindings } from '#@/pages/library/utils/n64-input.ts'
import { getPlatformSource, preparePlatformMedia } from '#@/pages/library/utils/platform-runtime.ts'
import { withPuaeControls } from '#@/pages/library/utils/puae-controls.ts'
import { PuaeBootError } from '#@/pages/library/utils/puae-media.ts'
import { preparePuaeMedia, startPuae } from '#@/pages/library/utils/puae.ts'
import { getCompatibleSnapshot } from '#@/pages/library/utils/resume-state.ts'
import { focus, offCancel, onCancel } from '#@/pages/library/utils/spatial-navigation.ts'
import { getDemoFileURL } from '#@/utils/isomorphic/cdn.ts'
import { getGlobalCSSVars } from '#@/utils/isomorphic/misc.ts'
import { usePreference } from '../../../hooks/use-preference.ts'
import '../../../utils/nostalgist.ts'
import { useEmulatorSession, type PreparedEmulator } from '../emulator-session-provider.tsx'

type NostalgistOption = Parameters<typeof Nostalgist.prepare>[0]
type RetroarchConfig = Partial<NostalgistOption['retroarchConfig']> & { video_viewport_bias_y: number }

const defaultRetroarchConfig: RetroarchConfig = {
  fastforward_ratio: 10,
  input_player1_analog_dpad_mode: 1,
  input_player2_analog_dpad_mode: 1,
  input_player3_analog_dpad_mode: 1,
  input_player4_analog_dpad_mode: 1,
  rewind_granularity: 4,
  rgui_menu_color_theme: 1,
  run_ahead_frames: 1,
  video_gpu_screenshot: true,
  video_viewport_bias_y: 0.1,
}

export function useEmulator() {
  const rom: Rom = useRom()
  const {
    core: playbackCore,
    currentUser,
    state,
  } = useLoaderData<{ core?: CoreName; currentUser?: { id: string }; state?: State | null }>()
  const { preference } = usePreference()
  const {
    activeEmulator,
    direct,
    emulatorGamepadMapping,
    mountedPbp: pbpPreparation,
    startFailure,
    setActiveEmulator,
    setStartFailure,
  } = useEmulatorSession()
  const [launched, setLaunched] = useEmulatorLaunched()
  const isDemo = useIsDemo()
  const { revalidate } = useRevalidator()
  const [isFullscreen, setIsFullscreen] = useIsFullscreen()
  const [, setOverlayPending] = useIsGameOverlayPendingAtom()
  const [, setOverlayVisible] = useShowGameOverlayContent()
  const [launchButton] = useLaunchButton()
  const [, setSpatialNavigationPaused] = useSpatialNavigationPaused()
  const signal = direct?.controller.signal

  const romUrl = isDemo ? getDemoFileURL(rom.platform, rom.fileName) : getFileUrl(rom.fileId)
  const core = activeEmulator?.core ?? playbackCore ?? preference.emulator.platform[rom.platform].core
  const romId = activeEmulator?.romId ?? rom.id
  const playlist = activeEmulator ? activeEmulator.playlistPlayback?.playlist : rom.mountedSource?.playlist
  // Resolve the choice before preparing a core: preparation can download the snapshot.
  const resumeState = !supportsSaveStates(core) ? undefined : direct
    ? direct.startFresh ? undefined : getCompatibleSnapshot(rom, currentUser?.id, core, state)
    : state?.core === core && isCompatiblePlaylistState(playlist, state.playlist) ? state : undefined

  const platformShader = preference.emulator.platform[rom.platform].shader
  const shader =
    platformShader === 'inherit' ? preference.emulator.shader : (platformShader ?? preference.emulator.shader)

  const romObject = useMemo(
    () => ({ fileContent: romUrl, fileName: rom.fileName.split('/').at(-1) || rom.fileName }),
    [rom, romUrl],
  )
  const { bioses } = preference.emulator.platform[rom.platform]
  const platformSource = useMemo(() => getPlatformSource(rom, core, bioses), [rom, core, bioses])
  const playbackOptions: NostalgistOption = useMemo(
    () => ({
      bios: core === 'puae' || platformSource
        ? []
        : bioses.map(({ fileId, fileName }) => ({ fileContent: getFileUrl(fileId), fileName })),
      core,
      ...(core === 'puae' && { onLaunch: startPuae }),
      retroarchConfig: {
        ...defaultRetroarchConfig,
        ...preference.input.keyboardMapping,
        ...emulatorGamepadMapping,
        // this might be a bug of retroarch's emscripten build, y plus and y minus are swapped
        input_player1_l_y_minus: preference.input.keyboardMapping.input_player1_l_y_plus,
        input_player1_l_y_plus: preference.input.keyboardMapping.input_player1_l_y_minus,
        rewind_buffer_size: ['mupen64plus_next', 'pcsx_rearmed'].includes(core) ? 100 : 20,
        rewind_enable: preference.emulator.platform[rom.platform].rewindEnabled,
        run_ahead_enabled: !['mupen64plus_next', 'pcsx_rearmed'].includes(core),
        video_smooth: preference.emulator.videoSmooth,
        // The portal owns the optional screen lock and handles browser permission failures.
        ...(direct && { suspend_screensaver_enable: false }),
        ...(core === 'mupen64plus_next' && n64InputBindings(preference.emulator.core[core])),
        ...(core === 'puae' && {
          rewind_enable: false,
          run_ahead_enabled: false,
          system_directory: '/home/web_user/retroarch/userdata/system',
        }),
      },
      retroarchCoreConfig:
        core === 'puae' ? getPuaePreference(preference, rom.platform) : preference.emulator.core[core],
      rom: romObject,
      shader,
      signal,
      state: !playlist && resumeState?.fileId ? getFileUrl(resumeState.fileId) : undefined,
    }),
    [romObject, bioses, core, preference, emulatorGamepadMapping, shader, direct, signal, playlist, resumeState?.fileId, rom.platform, platformSource],
  )
  const options = activeEmulator?.options ?? playbackOptions
  const accountId = currentUser?.id
  const cartridge =
    !isDemo && accountId && isInGameSaveCandidate(rom.platform, rom.fileName, core) ? romObject : undefined
  const mountedPbp = !isDemo && core === 'pcsx_rearmed' ? pbpPreparation : undefined
  const puae =
    core === 'puae'
      ? {
          accountId,
          bioses,
          mountedPath: rom.mountedSource?.path,
          revision: rom.mountedSource?.revision,
          rom: romObject,
        }
      : undefined
  const canPrepare =
    !signal?.aborted && !rom.mountedSource?.unsupportedReason && !platformSource?.blocked &&
    (!activeEmulator || (!direct && activeEmulator.mountedPbp === mountedPbp))

  const {
    data: prepared,
    error,
    isValidating,
    mutate: prepare,
  } = useSWRImmutable(
    canPrepare ? {
      cartridge, options, pbp: mountedPbp?.source, platformSource, playlist, puae, romId,
      ...(platformSource && { accountId }),
    } : null,
    async (key) => {
      const boot = key.puae
        ? await preparePuaeMedia(key.options, key.puae, key.playlist ?? false)
        : key.platformSource ? await preparePlatformMedia(key.options, key.platformSource) : undefined
      signal?.throwIfAborted()
      const preparedOptions = boot?.options ?? key.options
      if (key.playlist) {
        const result = await prepareMountedPlaylist(preparedOptions, key.romId, key.playlist)
        direct?.own(result)
        return { ...result, digest: undefined }
      }
      if (key.pbp) {
        if (key.pbp !== mountedPbp?.source) {
          throw new DOMException('Mounted PlayStation PBP changed before preparation', 'AbortError')
        }
        const emulator = await mountedPbp.prepare(key.options, romObject.fileName)
        direct?.own({ emulator })
        return { digest: undefined, emulator, playlistPlayback: undefined }
      }
      const result = await prepareDirectGame(key.puae ? withPuaeControls(preparedOptions) : preparedOptions, key.cartridge)
      if (boot?.mount) {
        try {
          boot.mount(result.emulator.getEmscriptenFS())
        } catch (error) {
          result.emulator.exit()
          throw error
        }
      }
      direct?.own(result)
      return result
    },
    { shouldRetryOnError: (error) => !direct && !platformSource && !(error instanceof PuaeBootError) },
  )

  const emulator = activeEmulator?.emulator ?? prepared?.emulator
  const playlistPlayback = activeEmulator?.playlistPlayback ?? prepared?.playlistPlayback
  // Classic starts the machine only after the launch animation finishes.
  const recordAfterStart = !direct && Boolean(playlistPlayback || platformSource)
  const isPreparing = !rom || isValidating
  const inGameSave = activeEmulator?.inGameSave

  async function launch({ withState }: { withState?: boolean } = {}) {
    if (
      !emulator ||
      activeEmulator ||
      signal?.aborted ||
      isPreparing ||
      platformSource?.blocked ||
      rom.mountedSource?.unsupportedReason ||
      (withState && !resumeState)
    ) {
      return
    }

    if (!withState && !playlistPlayback && !direct?.startFresh) {
      emulator.getEmulator().on('beforeLaunch', () => {
        // Nostalgist stages the latest state even when Start, not Continue, was selected.
        const path: unknown = Reflect.get(emulator.getEmulator(), 'stateFilePath')
        if (typeof path !== 'string') {
          return
        }
        try {
          emulator.getEmscriptenFS().unlink(`${path}.auto`)
        } catch {}
      })
    }

    const canvas = emulator.getCanvas()
    canvas.setAttribute('tabindex', '-1')
    canvas.dataset.snFocusStyle = JSON.stringify({ display: 'none' })
    focus(canvas)

    const resumePlaylistState =
      withState && resumeState?.playlist
        ? { state: resumeState.playlist, url: getFileUrl(resumeState.fileId) }
        : undefined
    setStartFailure()
    const session: PreparedEmulator = {
      core,
      emulator,
      inGameSave:
        prepared?.digest && accountId
          ? {
              accountId,
              controller: direct?.controller ?? new AbortController(),
              digest: prepared.digest,
              revision: rom.mountedSource?.revision,
              state: { phase: 'loading' },
            }
          : undefined,
      mountedPbp,
      options,
      playlistPlayback,
      resumePlaylistState,
      romId,
    }
    setActiveEmulator(session)
    if (direct) {
      // There is no Classic launch-button animation to start the prepared core.
      await start(session)
      signal?.throwIfAborted()
      if (emulator.getStatus() !== 'running') throw new Error('Emulator did not start')
    }
    setLaunched(true)

    if (!isDemo && !recordAfterStart) {
      await parseResponse(client.launch_records.$post({ form: { core, rom: romId } }, { init: { signal } }))
    }
  }

  async function start(session = activeEmulator) {
    if (!session || !emulator || !rom || emulator.getStatus() !== 'initial' || signal?.aborted) {
      return
    }
    const { inGameSave, resumePlaylistState } = session
    if (inGameSave && preference.emulator.fullscreen && !document.fullscreenElement) {
      // The save request can outlast the launch gesture required for fullscreen.
      await toggleFullscreen()
    }
    const [saveError, version] = inGameSave
      ? await attemptAsync(() => preloadInGameSave(emulator, inGameSave, romId))
      : []
    if (inGameSave?.controller.signal.aborted) {
      return
    }
    // Some cores probe camera access on startup. Keep that optional API hidden only during launch.
    const media = navigator.mediaDevices
    const camera = media && Object.getOwnPropertyDescriptor(media, 'getUserMedia')
    const hidden = media && Reflect.defineProperty(media, 'getUserMedia', { configurable: true, value: undefined })
    const restoreGamepads = core === 'mupen64plus_next' ? enableN64PadStartup() : undefined
    try {
      await (playlistPlayback ? playlistPlayback.start(resumePlaylistState) : emulator.start())
      if (platformSource && !direct && emulator.getStatus() !== 'running') {
        throw new Error('Emulator did not start')
      }
    } catch (error) {
      if (direct || (!playlistPlayback && !platformSource)) {
        throw error
      }
      setStartFailure(playlistPlayback ? 'playlist' : 'platform')
      await exit({ discard: Boolean(platformSource) })
      return
    } finally {
      restoreGamepads?.()
      if (hidden) {
        if (camera) {
          Reflect.defineProperty(media, 'getUserMedia', camera)
        } else {
          Reflect.deleteProperty(media, 'getUserMedia')
        }
      }
    }
    signal?.throwIfAborted()
    if (inGameSave) {
      const [ramError, ram] = attempt(() => readCartridgeRam(emulator))
      if (ramError || (ram && saveError)) {
        setInGameSaveState({ phase: 'unavailable' }, inGameSave)
      } else if (ram) {
        setInGameSaveState({ phase: version ? 'loaded' : 'ready', version: version ?? null }, inGameSave)
      } else {
        setInGameSaveState({ phase: 'unsupported' }, inGameSave)
      }
    }
    const canvas = emulator.getCanvas()
    if (canvas) {
      canvas.style.opacity = '1'
      const cssVars = getGlobalCSSVars(preference)
      if (cssVars['--game-saturate'] !== '100%') {
        canvas.style.filter = `saturate(var(--game-saturate))`
      }
      focus('canvas')
    }

    if (preference.emulator.fullscreen && !inGameSave) {
      await toggleFullscreen()
    }
    signal?.throwIfAborted()
    onCancel(noop)

    // ad-hoc patch for mupen64plus_next
    if (core === 'mupen64plus_next') {
      await delay(0)
      signal?.throwIfAborted()
      emulator.sendCommand('PAUSE_TOGGLE')
      await delay(0)
      signal?.throwIfAborted()
      emulator.sendCommand('PAUSE_TOGGLE')
    }
    if (!isDemo && recordAfterStart) {
      await parseResponse(client.launch_records.$post({ form: { core, rom: romId } }))
    }
  }

  async function exit({ discard = false, reloadAfterExit = false } = {}) {
    if (direct) {
      if (!signal?.aborted) direct.onExit()
      return
    }
    const status = emulator?.getStatus() || ''
    if (
      discard || ['paused', 'running'].includes(status) ||
      (status === 'initial' && (activeEmulator?.playlistPlayback || inGameSave))
    ) {
      inGameSave?.controller.abort()
      playlistPlayback?.close()
      const promises: Promise<unknown>[] = []
      if (discard && emulator) {
        // A failed core can still be initial or already terminated. Never reuse it on Retry.
        const canvas = emulator.getCanvas()
        if (status !== 'terminated') attempt(() => emulator.exit())
        canvas.remove()
        setOverlayVisible(false)
        setOverlayPending(false)
        promises.push(prepare(undefined, { revalidate: false }))
      } else {
        emulator?.exit()
      }
      setLaunched(false)
      if (document.fullscreenElement) {
        promises.push(document.exitFullscreen())
      }

      await attemptAsync(() => Promise.all(promises))
      setSpatialNavigationPaused(false)
      setIsFullscreen(false)
      offCancel()
      if (!discard) {
        focus(launchButton)
        await attemptAsync(prepare)
      }
      setActiveEmulator(null)
      if (reloadAfterExit) {
        await revalidate()
      }
    }
  }

  function setInGameSaveState(state: InGameSaveState, session = inGameSave) {
    setActiveEmulator((current) =>
      current?.inGameSave && current.inGameSave.controller === session?.controller
        ? { ...current, inGameSave: { ...current.inGameSave, state } }
        : current,
    )
  }

  async function syncCartridgeSave() {
    if (
      !inGameSave ||
      emulator?.getStatus() !== 'paused' ||
      !('version' in inGameSave.state) ||
      inGameSave.state.phase === 'syncing'
    ) {
      return
    }
    const { version } = inGameSave.state
    setInGameSaveState({ phase: 'syncing', version })
    const [, state] = await attemptAsync(() => syncInGameSave(emulator, inGameSave, { romId, version }))
    if (!inGameSave.controller.signal.aborted) {
      setInGameSaveState(state ?? { phase: 'failed', version })
    }
  }

  async function toggleFullscreen() {
    try {
      if (document.fullscreenElement) {
        await document.exitFullscreen()
        setIsFullscreen(false)
      } else {
        await document.body.requestFullscreen()
        if (signal?.aborted) {
          await document.exitFullscreen()
          return
        }
        setIsFullscreen(true)
      }
    } catch {}

    if (emulator) {
      focus(emulator.getCanvas())
    }
  }

  useEffect(() => {
    const abortController = new AbortController()
    document.body.addEventListener(
      'fullscreenchange',
      () => {
        setIsFullscreen(document.fullscreenElement === document.body)
      },
      { signal: abortController.signal },
    )
    return () => {
      abortController.abort()
    }
  })

  return {
    core,
    emulator,
    error,
    exit,
    inGameSave: inGameSave?.state,
    isFullscreen,
    isPreparing,
    launch,
    launched,
    playlist,
    playlistPlayback,
    startFailure,
    prepare,
    resumeState,
    romId,
    setLaunched,
    setStartFailure,
    start,
    syncCartridgeSave,
    toggleFullscreen,
  }
}
