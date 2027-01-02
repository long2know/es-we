import { clsx } from 'clsx'
import { Trans, useTranslation } from 'react-i18next'
import { useLoaderData } from 'react-router'
import { platformMap } from '#@/constants/platform.ts'
import type { loader } from '#@/pages/routes/library-platform.tsx'
import { DeviceInfo } from '../components/device-info/device-info.tsx'
import { GameListMain } from '../components/game-list-main.tsx'
import LibraryLayout from '../components/library-layout/library-layout.tsx'
import { PageStats } from '../components/page-stats.tsx'
import { BrowsePage } from '../esde/browse-page.tsx'
import { useBrowseMode } from '../esde/browse-state.ts'
import { useIsDemo } from '../hooks/use-demo.ts'
import { useViewport } from '../hooks/use-viewport.ts'
import { PlatformBackground } from './components/platform-background.tsx'
import { PlatformGameFilter } from './components/platform-game-filter.tsx'
import { UploadButton } from './components/upload-button.tsx'

export default function PlatformPage() {
  const { t } = useTranslation()
  const { favorite, gameFilter, gameInitial, gameSort, pagination, platform, roms } = useLoaderData<typeof loader>()
  const gameLabel = t('common.game', { count: pagination.total })
  const isDemo = useIsDemo()
  const { isNotLargeScreen: compact } = useViewport()
  const { view } = useBrowseMode()

  if (!platformMap[platform]) {
    return <>{t('error.notFoundCode')}</>
  }

  if (view) {
    return <BrowsePage view={view} />
  }

  if (!gameFilter && !gameInitial && gameSort !== 'title' && pagination.current > 1 && roms.length === 0) {
    return <>{t('error.notFoundCode')}</>
  }

  return (
    <LibraryLayout browse>
      <PlatformBackground />

      <div className='relative'>
        <GameListMain compact={compact} filter={isDemo ? undefined : <PlatformGameFilter key={platform} />}>
          <div
            className={clsx(
              'flex w-full justify-between',
              (compact || platformMap[platform].info) && 'flex-col',
              compact && 'landscape:flex-row landscape:flex-wrap landscape:items-center landscape:gap-x-3 landscape:gap-y-1',
            )}
          >
            <DeviceInfo compact={compact} key={platform} platform={platform} />

            {isDemo ? undefined : (
              <PageStats compact={compact} suffix={<UploadButton platform={platform} />}>
                <span className='icon-[mdi--bar-chart] text-(--color-text)' />
                <Trans
                  components={{
                    1: <span className='font-semibold text-(--accent-11) lg:text-(--accent-9)' />,
                  }}
                  i18nKey={favorite ? 'stats.platformFavoriteGames' : 'stats.platformGames'}
                  values={{
                    game: gameLabel,
                    gameCount: pagination.total,
                    platform: t(platformMap[platform].displayNameI18nKey),
                  }}
                />
              </PageStats>
            )}
          </div>
        </GameListMain>
      </div>
    </LibraryLayout>
  )
}
