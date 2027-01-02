import { ChevronLeft24Regular, ChevronRight24Regular, Dismiss24Regular } from '@fluentui/react-icons'
import { createContext, type KeyboardEvent, useCallback, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { Button, Dialog } from '#@/ui/index.ts'
import { useMediaFailures } from '../hooks/use-media-failures.ts'
import { getFileUrl } from '../utils/file.ts'
import { useGameMetadata } from './game-metadata.ts'
import type { getLocalMedia } from './preview-media.tsx'
import { useDialogGamepad } from './use-dialog-gamepad.ts'
import './media-viewer.css'

export const OpenMediaContext = createContext<((src?: string) => void) | undefined>(undefined)

interface MediaViewerProps {
  close: () => void
  items: ReturnType<typeof getLocalMedia>
  rom: Rom
  start: number
}

export function MediaViewer({ close, items, rom, start }: Readonly<MediaViewerProps>) {
  const { t } = useTranslation()
  const { title } = useGameMetadata(rom)
  const { failed, fail } = useMediaFailures()
  const [position, setPosition] = useState(start)
  const exit = useRef<HTMLButtonElement>(null)
  const touch = useRef<{ clientX: number; clientY: number } | undefined>(undefined)
  const index = Math.min(position, items.length - 1)
  const { fileId, kind } = items[index]
  const src = getFileUrl(fileId)
  const label = {
    screenshots: t('esde.tools.screenshots'),
    miximages: t('esde.tools.miximages'),
    covers: t('game.media.boxArt'),
    '3dboxes': t('esde.tools.boxes'),
    marquees: t('esde.tools.marquees'),
    videos: t('esde.browse.video'),
  }[kind]

  function show(next: number) {
    if (document.activeElement instanceof HTMLVideoElement) exit.current?.focus()
    setPosition((next + items.length) % items.length)
  }

  const dialogId = useDialogGamepad(true, close, (action) => {
    if (action === 'left' || action === 'previousPage') show(index - 1)
    else if (action === 'right' || action === 'nextPage') show(index + 1)
    else if (action === 'first') show(0)
    else if (action === 'last') show(items.length - 1)
    else return false
    return true
  })

  function handleKey(event: KeyboardEvent) {
    if (event.altKey || event.ctrlKey || event.metaKey || event.nativeEvent.isComposing) return
    if (event.key === 'Backspace' || event.key.toLowerCase() === 'g') {
      if (!event.repeat) close()
    } else if (event.key === 'ArrowLeft' || event.key === 'PageUp') show(index - 1)
    else if (event.key === 'ArrowRight' || event.key === 'PageDown') show(index + 1)
    else if (event.key === 'Home') show(0)
    else if (event.key === 'End') show(items.length - 1)
    else if (!event.repeat || !['Enter', ' ', 'Escape'].includes(event.key)) return
    event.preventDefault()
  }

  const videoRef = useCallback((video: HTMLVideoElement | null) => {
    if (!video) return
    video.src = src
    return () => {
      video.pause()
      video.removeAttribute('src')
      video.load()
    }
  }, [src])

  const mediaProps = {
    'data-kind': kind,
    'data-testid': 'esde-media-item',
    onError: () => fail(src),
  }

  return (
    <Dialog.Root onOpenChange={(open) => { if (!open) close() }} open>
      <Dialog.Content
        aria-label={`${t('game.media.media')} · ${title}`}
        className='esde-media-dialog'
        data-esde-dialog={dialogId}
        data-testid='esde-media-dialog'
        maxWidth='100vw'
        onKeyDown={handleKey}
        width='100vw'
      >
        <div className='esde-media-stage'>
          {failed(src) ? (
            <p role='status'>{t('esde.browse.mediaFailed')}</p>
          ) : kind === 'videos' ? (
            <video
              {...mediaProps}
              aria-label={`${title} · ${label}`}
              autoPlay
              controls
              key={src}
              loop
              muted
              playsInline
              ref={videoRef}
            />
          ) : (
            <img
              {...mediaProps}
              alt={`${title} · ${label}`}
              draggable={false}
              key={src}
              onTouchEnd={({ changedTouches }) => {
                const start = touch.current
                touch.current = undefined
                if (!start) return
                const dx = changedTouches[0].clientX - start.clientX
                const dy = changedTouches[0].clientY - start.clientY
                if (Math.abs(dx) > Math.max(48, 1.5 * Math.abs(dy))) show(index + (dx < 0 ? 1 : -1))
              }}
              onTouchStart={({ touches }) => { touch.current = touches.length === 1 ? touches[0] : undefined }}
              src={src}
            />
          )}
        </div>
        <div className='esde-media-controls'>
          <div className='esde-media-caption'>
            <Dialog.Title title={title}>{title}</Dialog.Title>
            <div aria-atomic='true' role='status'>{label} · {index + 1} / {items.length}</div>
          </div>
          {items.length > 1 ? (
            <>
              <Button
                aria-keyshortcuts='ArrowLeft'
                aria-label={t('esde.browse.previous')}
                data-testid='esde-media-previous'
                icon={<ChevronLeft24Regular aria-hidden />}
                onClick={() => show(index - 1)}
                variant='ghost'
              />
              <Button
                aria-keyshortcuts='ArrowRight'
                aria-label={t('esde.browse.next')}
                data-testid='esde-media-next'
                icon={<ChevronRight24Regular aria-hidden />}
                onClick={() => show(index + 1)}
                variant='ghost'
              />
            </>
          ) : null}
          <Button
            aria-keyshortcuts='Escape'
            aria-label={t('common.close')}
            data-testid='esde-media-close'
            data-ui-autofocus
            icon={<Dismiss24Regular aria-hidden />}
            onClick={close}
            ref={exit}
            variant='ghost'
          />
        </div>
      </Dialog.Content>
    </Dialog.Root>
  )
}
