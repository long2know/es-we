import { Spinner } from '@fluentui/react-components'
import { attemptAsync } from 'es-toolkit'
import { lazy, Suspense } from 'react'
import { useTranslation } from 'react-i18next'
import { type GameView, useBrowseMode } from './browse-state.ts'
import { BrowseToggle } from './browse-toggle.tsx'
import { useEsdeGamepad } from './use-esde-gamepad.ts'

const SystemCarousel = lazy(async () => {
  const [, module] = await attemptAsync(() => import('./system-carousel.tsx'))
  return { default: module?.SystemCarousel ?? BrowseFallback }
})

const EsdeGameList = lazy(async () => {
  const [, module] = await attemptAsync(() => import('./game-list.tsx'))
  return { default: module?.EsdeGameList ?? BrowseFallback }
})

function BrowseFallback({ loading }: Readonly<{ loading?: boolean }>) {
  const { t } = useTranslation()
  const { switchTo } = useBrowseMode()
  useEsdeGamepad(true, (action) => {
    if (action === 'back' || action === 'confirm') {
      switchTo('classic')
    }
  })

  return (
    <main className='flex min-h-dvh flex-col items-center justify-center gap-4'>
      {loading ? <Spinner /> : <p role='alert'>{t('error.unexpected')}</p>}
      <BrowseToggle autoFocus />
    </main>
  )
}

export function BrowsePage({ view }: Readonly<{ view: GameView | 'system' }>) {
  return (
    <Suspense fallback={<BrowseFallback loading />}>
      {view === 'system' ? <SystemCarousel /> : <EsdeGameList view={view} />}
    </Suspense>
  )
}
