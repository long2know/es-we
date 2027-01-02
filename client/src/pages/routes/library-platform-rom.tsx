import { useRef } from 'react'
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
  const leaving = useRef(false)
  const retrying = useRef(false)
  if (!launch) return <ErrorPage error={error} />

  function back() {
    if (leaving.current) return
    leaving.current = true
    void navigate(-1)
  }

  async function retry() {
    if (leaving.current || retrying.current || state !== 'idle') return
    retrying.current = true
    try {
      await revalidate()
    } finally {
      retrying.current = false
    }
  }

  return (
    <PlayerScreen
      back={back}
      buttons={launch.controls?.buttons ?? []}
      cancelKey={launch.controls?.cancelKey}
      confirmKey={launch.controls?.confirmKey}
      error={state === 'idle' ? t('error.failedToLoadEmulator') : undefined}
      retry={state === 'idle' ? retry : undefined}
      romId={launch.romId}
    />
  )
}
