import { Spinner } from '@fluentui/react-components'
import { createBrowserRouter, useRouteError } from 'react-router'
import { getBasePath } from '#@/utils/isomorphic/base-url.ts'
import { AppLayout } from './components/app-layout.tsx'
import { ErrorPage } from './components/error-page.tsx'
import { routes } from './routes.ts'

function ErrorBoundary() {
  return <ErrorPage error={useRouteError()} />
}

function LoadingPage() {
  return <Spinner className='min-h-dvh' size='large' />
}

const libraryRoms = () => import('./routes/library-roms.tsx')
const platform = () => import('./routes/library-platform.tsx')
const platformRom = () => import('./routes/library-platform-rom.tsx')

export const router = createBrowserRouter(
  [
    {
      Component: AppLayout,
      ErrorBoundary,
      HydrateFallback: LoadingPage,
      children: [
        { path: routes.demoHome, lazy: libraryRoms },
        { path: routes.demoPlatform, lazy: platform },
        { path: routes.demoPlatformRom, lazy: platformRom },
        { path: `${routes.libraryCollection}?`, lazy: () => import('./routes/library-collections.tsx') },
        { path: routes.libraryFavorites, lazy: () => import('./routes/library-favorites.tsx') },
        { path: routes.libraryRoms, lazy: libraryRoms },
        { path: routes.home, lazy: () => import('./routes/home.tsx') },
        { path: routes.libraryHistory, lazy: () => import('./routes/library-history.tsx') },
        { path: routes.libraryHome, lazy: () => import('./routes/library-home.tsx') },
        { path: routes.libraryPlatform, lazy: platform },
        { path: routes.libraryPlatformRom, lazy: platformRom },
        { path: routes.login, lazy: () => import('./routes/login.tsx') },
      ],
    },
  ],
  { basename: getBasePath() },
)
