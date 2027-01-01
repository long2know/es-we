import { useTranslation } from 'react-i18next'
import { useNavigate, useRevalidator, useRouteError } from 'react-router'
import type { Rom, RomPlayback } from '#@/api/models.ts'
import { loadPageData, type LibraryLoaderData } from '#@/utils/client/loader-data.ts'
import { ErrorPage } from '../components/error-page.tsx'
import { usePendingGameLaunch } from '../library/esde/game-launch.ts'
import { PlayerScreen } from '../library/esde/player-screen.tsx'

export const loader = loadPageData<LibraryLoaderData & RomPlayback & { rom: Rom }>
export { default as Component } from '../library/platform/rom/page.tsx'

export function ErrorBoundary() {
  const error = useRouteError()
  const { t } = useTranslation()
  const launch = usePendingGameLaunch()
  const navigate = useNavigate()
  const { revalidate, state } = useRevalidator()
  if (!launch) return <ErrorPage error={error} />
  return (
    <PlayerScreen
      back={() => void navigate(-1)}
      error={state === 'idle' ? t('error.failedToLoadEmulator') : undefined}
      retry={state === 'idle' ? revalidate : undefined}
      romId={launch.romId}
    />
  )
}
