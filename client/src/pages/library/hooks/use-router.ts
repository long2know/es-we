import { useLocation, useMatch, useNavigate, useNavigation } from 'react-router'
import { router } from '#@/pages/root.tsx'
import { routes } from '#@/pages/routes.ts'
import { platformGameFilterParam } from '#@/utils/isomorphic/platform-game-filter.ts'
import { useSpatialNavigationPaused } from '../atoms.ts'

export function useRouter() {
  const { state } = useNavigation()
  const navigate = useNavigate()
  const location = useLocation()
  const platformPage = useMatch(routes.libraryPlatform)
  const [, setSpatialNavigationPaused] = useSpatialNavigationPaused()

  const isNavigating = state === 'loading'

  async function reload() {
    // A favorite save can finish after the player has already chosen a different shelf or filter.
    if (platformPage && (router.state.location.key !== location.key || router.state.navigation.state !== 'idle')) {
      await router.revalidate()
      return
    }
    const params = new URLSearchParams(location.search)
    const hasPlatformFilter = Boolean(
      platformPage && (params.get(platformGameFilterParam) || params.get('initial') || params.get('sort') === 'title'),
    )
    if (hasPlatformFilter && params.get('favorite') === '1') {
      params.delete('page')
    }
    await navigate(
      { pathname: location.pathname, search: hasPlatformFilter ? params.toString() : '', hash: hasPlatformFilter ? location.hash : '' },
      { preventScrollReset: hasPlatformFilter, replace: true },
    )
    setSpatialNavigationPaused(false)
  }

  return { isNavigating, reload }
}
