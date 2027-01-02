import { Heart20Filled, Info20Regular, Warning20Regular } from '@fluentui/react-icons'
import { useMemo, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, Navigate, useLoaderData, useLocation, useNavigate, useNavigation } from 'react-router'
import { platformMap } from '#@/constants/platform.ts'
import type { loader } from '#@/pages/routes/library-platform.tsx'
import { Button } from '#@/ui/index.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { platformGameFilterParam } from '#@/utils/isomorphic/platform-game-filter.ts'
import { useMountedLibrary } from '../hooks/use-mounted-library.ts'
import { getRomUrl } from '../utils/rom.ts'
import { BrowseArtwork } from './browse-artwork.tsx'
import { BrowseLayout } from './browse-layout.tsx'
import { useBrowsePosition } from './browse-position.ts'
import { useBrowseKey, type GameView } from './browse-state.ts'
import { GameDetails } from './game-details.tsx'
import { requestGameLaunch, useGameListReturn } from './game-launch.ts'
import { GamePreview } from './game-preview.tsx'
import type { GameFilters } from './use-browse-input.ts'
import { useGameReadinessSummaries } from './use-game-readiness.ts'

function cursorSearch(search: string) {
  const params = new URLSearchParams(search)
  for (const name of Array.from(params.keys())) {
    if (![platformGameFilterParam, 'favorite', 'initial', 'sort', 'direction', 'page'].includes(name)) params.delete(name)
  }
  return params.toString()
}

export function EsdeGameList({ view }: Readonly<{ view: GameView }>) {
  const { t } = useTranslation()
  const { favorite, gameFilter, gameInitial, gameSort, pagination, platform, roms } = useLoaderData<typeof loader>()
  const { position, remember } = useBrowsePosition()
  const account = useBrowseKey()
  const restore = useGameListReturn(account, view)
  const list = useRef<HTMLDivElement>(null)
  const [details, setDetails] = useState<{ from: string; id: string }>()
  const activating = useRef(false)
  const navigate = useNavigate()
  const navigation = useNavigation()
  const { data, hideEmpty } = useMountedLibrary()
  const { hash, key, search, state } = useLocation()
  const cursor = useMemo(() => cursorSearch(search), [search])
  const last = position.games[platform]
  const remembered = restore?.romId ?? (last?.search === undefined || last.search === cursor ? last?.id : undefined)
  const previous = roms.findIndex(({ id }) => id === remembered)
  const index = previous >= 0 ? previous : state?.esdeFromEnd ? roms.length - 1 : 0
  const selected = roms[index]
  const readiness = useGameReadinessSummaries(roms)
  const inspecting = details?.from === key && details.id === selected?.id
  const detailsLabel = t('esde.browse.details')
  const filtered = Boolean(favorite || gameFilter || gameInitial)
  const offset = (pagination.current - 1) * pagination.size
  const title = [t(platformMap[platform].displayNameI18nKey), favorite && t('nav.favorites'), gameFilter, gameInitial]
    .filter(Boolean)
    .join(' · ')

  if (!roms.length && pagination.current > 1 && pagination.current > pagination.pages) {
    const params = new URLSearchParams(search)
    params.delete('page')
    return <Navigate replace to={{ hash, search: params.toString() }} />
  }

  function select(id: string) {
    if (!activating.current && navigation.state === 'idle') {
      remember(platform, id, pagination.current, cursor)
    }
  }

  function applyFilters(next?: GameFilters) {
    const params = new URLSearchParams(search)
    if (next?.filter) params.set(platformGameFilterParam, next.filter)
    else params.delete(platformGameFilterParam)
    if (next?.favorite) params.set('favorite', '1')
    else params.delete('favorite')
    if (next?.initial) params.set('initial', next.initial)
    else params.delete('initial')
    if (next && next.sort !== gameSort) params.set('sort', next.sort)
    params.delete('page')
    void navigate({ hash, search: params.toString() }, { preventScrollReset: true })
  }

  function goToPage(page: number, fromEnd = false) {
    if (!Number.isInteger(page) || page < 1 || page > pagination.pages || navigation.state !== 'idle') return
    if (page === pagination.current) {
      const target = roms.at(fromEnd ? -1 : 0)
      if (target) select(target.id)
      return
    }
    const params = new URLSearchParams(search)
    params.set('page', String(page))
    void navigate({ hash, search: params.toString() }, { preventScrollReset: true, state: { esdeFromEnd: fromEnd } })
  }

  function inspect(id: string) {
    if (activating.current || navigation.state !== 'idle') return
    select(id)
    setDetails({ from: key, id })
  }

  async function activate(romId: string, startFresh = false) {
    const rom = roms.find(({ id }) => id === romId)
    if (!rom || !account || !list.current || activating.current || navigation.state !== 'idle') return

    select(romId)
    setDetails(undefined)
    activating.current = true
    const { scrollLeft: left, scrollTop: top } = list.current
    try {
      await navigate(getRomUrl(rom), {
        state: requestGameLaunch({ account, from: key, left, romId, top, view }, startFresh),
      })
    } finally {
      activating.current = false
    }
  }

  return (
    <BrowseLayout
      current={selected ? offset + index + 1 : 0}
      game={{
        activate,
        favorite: Boolean(favorite),
        filter: gameFilter,
        goToPage,
        initial: gameInitial,
        inspect,
        inspecting,
        restore: previous >= 0 ? restore : undefined,
        search: applyFilters,
        sort: gameSort,
      }}
      pagination={pagination}
      platform={platform}
      rom={selected}
      title={title}
      total={pagination.total}
      view={view}
    >
      {selected ? (
        <div className='esde-list' key={cursor} ref={list}>
          {roms.map((rom, i) => {
            const active = i === index
            const name = rom.gameName || getRomGoodcodes(rom).rom || rom.fileName
            const { action, canResume, summary } = readiness[i]
            const description = summary || (canResume ? action : undefined)
            return (
              <div className='esde-row' key={rom.id}>
                <Link
                  aria-current={active}
                  aria-description={description}
                  className='esde-choice esde-game'
                  data-rom-id={rom.id}
                  data-testid='esde-game'
                  onClick={(event) => {
                    if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey || event.altKey || event.shiftKey) return
                    event.preventDefault()
                    void activate(rom.id)
                  }}
                  onFocus={() => select(rom.id)}
                  onPointerMove={(event) => {
                    if (event.pointerType === 'mouse' && !active && !inspecting && navigation.state === 'idle') {
                      event.currentTarget.focus({ preventScroll: true })
                    }
                  }}
                  tabIndex={active ? 0 : -1}
                  title={description ? `${name} · ${description}` : name}
                  to={getRomUrl(rom)}
                >
                  {view === 'grid' ? (
                    <div className='esde-cover'><BrowseArtwork rom={rom} /></div>
                  ) : (
                    <span aria-hidden className='esde-number'>{offset + i + 1}</span>
                  )}
                  <span className='esde-game-name'>{name}</span>
                  {rom.isFavorite ? <Heart20Filled aria-label={t('nav.favorites')} role='img' /> : null}
                  {summary ? (
                    <span aria-hidden className='inline-flex shrink-0' data-testid='esde-game-readiness' title={summary}>
                      <Warning20Regular />
                    </span>
                  ) : canResume ? (
                    <span aria-hidden className='esde-game-resume' data-testid='esde-game-resume'>{action}</span>
                  ) : null}
                </Link>
                <button
                  aria-haspopup='dialog'
                  aria-keyshortcuts='I'
                  aria-label={`${detailsLabel} · ${name}`}
                  className='esde-inspect'
                  data-rom-id={rom.id}
                  data-testid='esde-details'
                  onClick={() => inspect(rom.id)}
                  tabIndex={active ? 0 : -1}
                  title={detailsLabel}
                  type='button'
                >
                  <Info20Regular aria-hidden />
                  {view === 'grid' ? detailsLabel : null}
                </button>
              </div>
            )
          })}
        </div>
      ) : (
        <div className='esde-empty'>
          <p role='status'>
            {hideEmpty && !data?.indexed ? null : filtered ? t('platformFilter.noMatches') : t('esde.browse.emptyGames')}
          </p>
          {filtered ? (
            <Button data-testid='esde-clear' onClick={() => applyFilters()} variant='soft'>
              {t('esde.browse.clear')}
            </Button>
          ) : null}
        </div>
      )}
      {selected && (view === 'detailed' || view === 'video') ? (
        <GamePreview key={selected.id} rom={selected} video={view === 'video'} />
      ) : null}
      {inspecting && selected ? (
        <GameDetails
          close={() => setDetails(undefined)}
          key={`${account}:${selected.id}:${selected.fileId}:${selected.mountedSource?.revision}`}
          launch={(startFresh) => void activate(selected.id, startFresh)}
          rom={selected}
        />
      ) : null}
    </BrowseLayout>
  )
}
