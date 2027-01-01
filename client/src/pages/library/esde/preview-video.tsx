import { attemptAsync } from 'es-toolkit'
import { type ReactNode, useCallback, useLayoutEffect, useRef, useState } from 'react'
import { useLocation, useNavigation } from 'react-router'
import { useEmulatorLaunched, useSettingsDialogOpen, useSpatialNavigationPaused } from '../atoms.ts'
import { useMediaFailures } from '../hooks/use-media-failures.ts'
import { getFileUrl } from '../utils/file.ts'
import { useBrowseMode } from './browse-state.ts'

interface PreviewVideoProps {
  fallback: ReactNode
  marquee?: string
  src: string
}

export function PreviewVideo({ fallback, marquee, src }: Readonly<PreviewVideoProps>) {
  const { key } = useLocation()
  const navigation = useNavigation()
  const { view } = useBrowseMode()
  const [launched] = useEmulatorLaunched()
  const [paused] = useSpatialNavigationPaused()
  const [settings] = useSettingsDialogOpen()
  const blocked = launched || paused || settings || navigation.state !== 'idle' || (view !== 'detailed' && view !== 'video')
  const [phase, setPhase] = useState<'waiting' | 'loading' | 'playing' | 'failed'>('waiting')
  const { fail, failed, pending } = useMediaFailures()
  const marqueeUrl = marquee && getFileUrl(marquee)
  const pendingClip = pending(src)
  const retry = useRef(false)

  useLayoutEffect(() => {
    if (phase === 'waiting' || phase === 'playing') {
      retry.current = pendingClip
    } else if (phase === 'failed' && retry.current && !pendingClip) {
      retry.current = false
      setPhase('loading')
    }
  }, [pendingClip, phase])

  useLayoutEffect(() => {
    setPhase('waiting')
    if (blocked) return
    const controller = new AbortController()
    const { signal } = controller
    let timer: number | undefined
    let active = false
    let leaving = false

    function update() {
      const visible = !leaving && !document.hidden && document.visibilityState === 'visible' &&
        !document.querySelector('dialog[open], [role="dialog"], [role="alertdialog"]')
      if (visible === active) return
      active = visible
      if (visible) {
        timer = window.setTimeout(() => setPhase('loading'), 1000)
      } else {
        clearTimeout(timer)
        setPhase('waiting')
      }
    }

    // Fluent also portals dialogs (notably the theme picker) outside the browsing tree.
    const dialogs = new MutationObserver(update)
    dialogs.observe(document.body, { childList: true, subtree: true, attributeFilter: ['open'] })
    document.addEventListener('visibilitychange', update, { signal })
    window.addEventListener('pagehide', () => {
      leaving = true
      update()
    }, { signal })
    window.addEventListener('pageshow', () => {
      leaving = false
      update()
    }, { signal })
    update()
    return () => {
      controller.abort()
      dialogs.disconnect()
      clearTimeout(timer)
    }
  }, [blocked, key, view])

  const start = useCallback((element: HTMLVideoElement | null) => {
    if (!element) return
    let disposed = false
    element.src = src
    async function play(video: HTMLVideoElement) {
      const [error] = await attemptAsync(() => video.play())
      if (!disposed) setPhase(error || !video.videoWidth ? 'failed' : 'playing')
    }
    void play(element)
    return () => {
      disposed = true
      element.pause()
      element.removeAttribute('src')
      element.load()
    }
  }, [src])

  if (blocked || phase === 'waiting') return null
  if (phase === 'failed') return fallback

  return (
    <>
      <video
        aria-hidden
        autoPlay
        className='esde-video'
        data-playing={phase === 'playing' || undefined}
        loop
        muted
        onError={() => setPhase('failed')}
        playsInline
        ref={start}
      />
      {marqueeUrl && phase === 'playing' && !failed(marqueeUrl) ? (
        <img
          alt=''
          className='esde-marquee'
          onError={() => fail(marqueeUrl)}
          src={marqueeUrl}
        />
      ) : null}
    </>
  )
}
