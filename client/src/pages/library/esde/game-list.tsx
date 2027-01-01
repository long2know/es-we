import { Heart20Filled, Warning20Regular } from '@fluentui/react-icons'
import { useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, Navigate, useLoaderData, useLocation, useNavigate, useNavigation } from 'react-router'
import { platformMap } from '#@/constants/platform.ts'
import type { loader } from '#@/pages/routes/library-platform.tsx'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { useMountedLibrary } from '../hooks/use-mounted-library.ts'
import { getRomUrl } from '../utils/rom.ts'
import { BrowseArtwork } from './browse-artwork.tsx'
import { BrowseLayout } from './browse-layout.tsx'
import { useBrowsePosition } from './browse-position.ts'
import { useBrowseKey, type GameView } from './browse-state.ts'
import { requestGameLaunch, useGameListReturn } from './game-launch.ts'
import { GamePreview } from './game-preview.tsx'

export function EsdeGameList({ view }: Readonly<{ view: GameView }>) {
  const { t } = useTranslation()
  const { favorite, gameFilter, pagination, platform, roms } = useLoaderData<typeof loader>()
  const { position, remember } = useBrowsePosition()
  const account = useBrowseKey()
  const restore = useGameListReturn(account, view)
  const list = useRef<HTMLDivElement>(null)
  const activating = useRef(false)
  const navigate = useNavigate()
  const navigation = useNavigation()
  const { hideEmpty } = useMountedLibrary()
  const { key, search, state } = useLocation()
  const previous = roms.findIndex(({ id }) => id === (restore?.romId ?? position.games[platform]?.id))
  const index = previous >= 0 ? previous : state?.esdeFromEnd ? roms.length - 1 : 0
  const selected = roms[index]
  const offset = (pagination.current - 1) * pagination.size
  const title = [t(platformMap[platform].displayNameI18nKey), favorite && t('nav.favorites'), gameFilter]
    .filter(Boolean)
    .join(' · ')

  if (!roms.length && pagination.current > 1 && pagination.current > pagination.pages) {
    const params = new URLSearchParams(search)
    params.delete('page')
    return <Navigate replace to={{ search: params.toString() }} />
  }

  function select(id: string) {
    if (!activating.current && navigation.state === 'idle') {
      remember(platform, id, favorite || gameFilter ? 1 : pagination.current)
    }
  }

  async function activate(romId: string) {
    const rom = roms.find(({ id }) => id === romId)
    if (!rom || !account || !list.current || activating.current || navigation.state !== 'idle') return

    select(romId)
    activating.current = true
    const { scrollLeft: left, scrollTop: top } = list.current
    try {
      await navigate(getRomUrl(rom), {
        state: requestGameLaunch({ account, from: key, left, romId, top, view }),
      })
    } finally {
      activating.current = false
    }
  }

  return (
    <BrowseLayout
      current={selected ? offset + index + 1 : 0}
      game={{ activate, restore: previous >= 0 ? restore : undefined }}
      pagination={pagination}
      platform={platform}
      rom={selected}
      title={title}
      total={pagination.total}
      view={view}
    >
      {selected ? (
        <div className='esde-list' ref={list}>
          {roms.map((rom, i) => {
            const active = i === index
            const name = rom.gameName || getRomGoodcodes(rom).rom || rom.fileName
            const unavailable = rom.mountedSource && (!rom.mountedSource.available || rom.mountedSource.unsupportedReason)
            return (
              <Link
                aria-current={active}
                className='esde-choice esde-game'
                data-rom-id={rom.id}
                data-testid='esde-game'
                key={rom.id}
                onClick={(event) => {
                  if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return
                  event.preventDefault()
                  void activate(rom.id)
                }}
                onFocus={() => select(rom.id)}
                onPointerMove={(event) => {
                  if (event.pointerType === 'mouse' && !active && navigation.state === 'idle') {
                    event.currentTarget.focus({ preventScroll: true })
                  }
                }}
                tabIndex={active ? 0 : -1}
                title={name}
                to={getRomUrl(rom)}
              >
                {view === 'grid' ? (
                  <div className='esde-cover'><BrowseArtwork rom={rom} /></div>
                ) : (
                  <span aria-hidden className='esde-number'>{offset + i + 1}</span>
                )}
                <span className='esde-game-name'>{name}</span>
                {rom.isFavorite ? <Heart20Filled aria-label={t('nav.favorites')} role='img' /> : null}
                {unavailable ? <Warning20Regular aria-label={t('esde.browse.unavailable', 'Unavailable')} role='img' /> : null}
              </Link>
            )
          })}
        </div>
      ) : (
        <p className='esde-empty' role='status'>
          {hideEmpty ? null : gameFilter ? t('platformFilter.noMatches') : t('esde.browse.emptyGames', 'No games here yet.')}
        </p>
      )}
      {selected && (view === 'detailed' || view === 'video') ? (
        <GamePreview key={selected.id} rom={selected} video={view === 'video'} />
      ) : null}
    </BrowseLayout>
  )
}
