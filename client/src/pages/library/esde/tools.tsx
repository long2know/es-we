import { Spinner } from '@fluentui/react-components'
import { Dismiss20Regular, Toolbox20Regular } from '@fluentui/react-icons'
import { lazy, Suspense, useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useLoaderData } from 'react-router'
import type { Rom } from '#@/api/models.ts'
import type { PlatformName } from '#@/constants/platform.ts'
import { Button, Dialog } from '#@/ui/index.ts'
import type { LibraryLoaderData } from '#@/utils/client/loader-data.ts'
import { useSpatialNavigationPaused } from '../atoms.ts'
import { useMountedLibrary } from '../hooks/use-mounted-library.ts'
import { useDialogGamepad } from './use-dialog-gamepad.ts'

const ToolsPanel = lazy(async () => {
  const { ToolsPanel } = await import('./tools-panel.tsx')
  return { default: ToolsPanel }
})

export interface EsdeToolsProps {
  platform?: PlatformName
  rom?: Rom
}

export function EsdeTools({ platform, rom }: Readonly<EsdeToolsProps>) {
  const { t } = useTranslation()
  const { currentUser, canRestoreMountedGames } = useLoaderData<LibraryLoaderData>()
  const { enabled, data } = useMountedLibrary()
  const [paused, setPaused] = useSpatialNavigationPaused()
  const wasPaused = useRef(false)
  const [open, setOpen] = useState(false)
  const allowed = enabled && canRestoreMountedGames && Boolean(currentUser)
  const dialogId = useDialogGamepad(allowed && open, () => setOpen(false))
  const title = t('esde.tools.title', 'ES-DE tools')

  useEffect(() => {
    // Tools can be opened inside the classic Settings dialog, which owns its own pause.
    if (allowed && open && !wasPaused.current) {
      setPaused(true)
      return () => setPaused(false)
    }
  }, [allowed, open, setPaused])

  function changeOpen(next: boolean) {
    if (next && !open) {
      wasPaused.current = paused
    }
    setOpen(next)
  }

  if (!allowed || !currentUser) {
    return null
  }

  return (
    <Dialog.Root onOpenChange={changeOpen} open={open}>
      <Dialog.Trigger>
        <Button
          aria-label={title}
          data-sn-enabled
          data-testid='esde-tools'
          icon={<Toolbox20Regular aria-hidden />}
          title={title}
          variant='soft'
        >
          <span className={platform || rom ? 'hidden sm:inline' : undefined}>{title}</span>
        </Button>
      </Dialog.Trigger>
      <Dialog.Content
        className='flex! flex-col'
        data-esde-dialog={dialogId}
        onBlurCapture={({ currentTarget, relatedTarget }) => {
          if (!relatedTarget) {
            // A disabled or removed submit button can leave keyboard focus on the document.
            requestAnimationFrame(() => {
              if (currentTarget.isConnected && document.activeElement === document.body) {
                currentTarget.querySelector<HTMLElement>('[role="tabpanel"]')?.focus({ preventScroll: true })
              }
            })
          }
        }}
        width='52rem'
      >
        <div className='mb-3 flex items-center justify-between gap-2'>
          <Dialog.Title className='mb-0!'>{title}</Dialog.Title>
          <Dialog.Close>
            <Button
              aria-label={t('esde.tools.close', 'Close')}
              data-testid='esde-tools-close'
              icon={<Dismiss20Regular aria-hidden />}
              variant='ghost'
            />
          </Dialog.Close>
        </div>
        {open ? (
          <Suspense fallback={<Spinner label={t('esde.tools.loading', 'Loading ES-DE settings…')} size='small' />}>
            <ToolsPanel
              key={`${currentUser.id}:${rom?.id ?? ''}`}
              networkAllowed={data?.networkAllowed !== false}
              platform={platform}
              rom={rom}
              userId={currentUser.id}
            />
          </Suspense>
        ) : null}
      </Dialog.Content>
    </Dialog.Root>
  )
}
