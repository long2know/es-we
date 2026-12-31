import {
  type FluentIcon,
  Folder20Regular,
  Heart20Regular,
  History20Regular,
  Home20Regular,
  Library20Regular,
} from '@fluentui/react-icons'
import { sortBy } from 'es-toolkit'
import { useTranslation } from 'react-i18next'
import { generatePath, useLocation, useMatch } from 'react-router'
import { getPlatformSortKey, platformMap, type PlatformName } from '#@/constants/platform.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { routes } from '#@/pages/routes.ts'
import { getPlatformIcon } from '#@/utils/client/library.ts'
import { useIsDemo } from './use-demo.ts'
import { usePlatform } from './use-platform.ts'
import { usePreference } from './use-preference.ts'

export interface NavigationLink {
  icon?: FluentIcon
  iconUrl: string
  name: string
  text: string
  to: string
}

const demoPlatforms: PlatformName[] = ['gba', 'gbc', 'genesis', 'nes', 'snes']
export function useNavigationLinks() {
  const { t } = useTranslation()
  const { currentUser } = useGlobalLoaderData()
  const { preference } = usePreference()
  const platform = usePlatform()
  const location = useLocation()
  const collectionMatch = useMatch(routes.libraryCollection)
  const isDemo = useIsDemo()
  const platforms = isDemo ? demoPlatforms : preference.ui.platforms

  const platformLinks = platforms.map((platform) => ({
    icon: undefined,
    iconUrl: getPlatformIcon(platform),
    name: platform,
    text: t(platformMap[platform].displayNameI18nKey),
    to: getPlatformLink(platform),
  }))

  const sortedPlatformLinks = sortBy(platformLinks, [({ name }) => getPlatformSortKey(name)])

  const groups: { links: NavigationLink[]; title: string }[] = [
    {
      links: isDemo
        ? [
            {
              icon: Home20Regular,
              iconUrl: '',
              name: 'home',
              text: t('common.games'),
              to: generatePath(routes.demoHome),
            },
          ]
        : [
            {
              icon: Home20Regular,
              iconUrl: '',
              name: 'home',
              text: t('nav.home'),
              to: generatePath(routes.libraryHome),
            },
            {
              icon: Library20Regular,
              iconUrl: '',
              name: 'library',
              text: t('common.games'),
              to: generatePath(routes.libraryRoms),
            },
            {
              icon: Heart20Regular,
              iconUrl: '',
              name: 'favorites',
              text: t('nav.favorites'),
              to: generatePath(routes.libraryFavorites),
            },
            ...(currentUser
              ? [
                  {
                    icon: Folder20Regular,
                    iconUrl: '',
                    name: 'collections',
                    text: t('nav.collections'),
                    to: routes.libraryCollections,
                  },
                ]
              : []),
            {
              icon: History20Regular,
              iconUrl: '',
              name: 'history',
              text: t('nav.history'),
              to: generatePath(routes.libraryHistory),
            },
          ],
      title: '',
    },
    { links: sortedPlatformLinks, title: t('common.platform_other') },
  ]

  function isActive(link: string) {
    return (
      location.pathname === link ||
      getPlatformLink(platform?.name) === link ||
      (link === routes.libraryCollections && Boolean(collectionMatch))
    )
  }

  function getPlatformLink(platform?: string) {
    if (!platform) {
      return ''
    }
    return generatePath(isDemo ? routes.demoPlatform : routes.libraryPlatform, { platform })
  }

  return { groups, isActive }
}
