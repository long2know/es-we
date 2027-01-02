import { DateTime } from 'luxon'
import { type UIEvent, useRef } from 'react'
import { useTranslation } from 'react-i18next'
import { Link, useLoaderData } from 'react-router'
import { isPlatformName, platformMap } from '#@/constants/platform.ts'
import type { loader } from '#@/pages/routes/library-home.tsx'
import { getPlatformDevicePhoto } from '#@/utils/client/library.ts'
import { IndexedSystems } from '../components/indexed-systems.tsx'
import { useMountedLibrary } from '../hooks/use-mounted-library.ts'
import { useNavigationLinks } from '../hooks/use-navigation-links.ts'
import { BrowseLayout } from './browse-layout.tsx'
import { useBrowsePosition } from './browse-position.ts'
import { useBrowseKey } from './browse-state.ts'
import { useSearchReturn } from './game-launch.ts'

function selectCenteredSystem({ currentTarget: rail }: UIEvent<HTMLDivElement>) {
  if (!rail.contains(document.activeElement) && document.activeElement !== document.body) {
    return
  }
  const { x, y, width, height } = rail.getBoundingClientRect()
  let nearest: HTMLElement | undefined
  let distance = Infinity
  for (const option of rail.querySelectorAll<HTMLElement>('.esde-choice')) {
    const box = option.getBoundingClientRect()
    const offset = Math.hypot(box.x + box.width / 2 - (x + width / 2), box.y + box.height / 2 - (y + height / 2))
    if (offset < distance) {
      nearest = option
      distance = offset
    }
  }
  nearest?.focus({ preventScroll: true })
}

export function SystemCarousel() {
  const { t } = useTranslation()
  const { newAddedRoms } = useLoaderData<typeof loader>()
  const { data, hideEmpty } = useMountedLibrary()
  const { groups } = useNavigationLinks()
  const { position, remember } = useBrowsePosition()
  const account = useBrowseKey()
  const searchReturn = useSearchReturn(account)
  const rail = useRef<HTMLDivElement>(null)
  const scrollingByGesture = useRef(false)
  const systems = groups.flatMap(({ links }) =>
    links.flatMap(({ name, text, iconUrl, to }) => isPlatformName(name) ? [{ name, text, iconUrl, to }] : []),
  )
  const index = Math.max(0, systems.findIndex(({ name }) => name === position.system))
  const selected = systems[index]
  const info = selected && platformMap[selected.name].info
  const year = info && DateTime.fromISO(info.releaseDate, { setZone: true }).year
  const counts = new Map(data?.platforms.map(({ platform, indexed }) => [platform, indexed]))
  const indexed = selected && counts.get(selected.name)
  // A settings change updates the enabled systems before the home loader's game list.
  const empty = !newAddedRoms.length && !systems.some(({ name }) => counts.get(name))
  const stats = [
    info?.manufacturer ?? info?.developer,
    year,
    indexed !== undefined && t('mountedLibrary.indexedCount', { count: indexed }),
  ].filter(Boolean)
  const addSystems = (
    <IndexedSystems
      onAdded={(name) => rail.current?.querySelector<HTMLAnchorElement>(`[data-platform="${name}"]`)?.focus()}
      surface='esde'
    />
  )
  const otherSystems = data?.indexed ? t('mountedLibrary.indexedElsewhere', { count: data.indexed }) : null

  function beginGesture() {
    scrollingByGesture.current = true
  }

  function finishScroll(event: UIEvent<HTMLDivElement>) {
    // scrollIntoView also emits scrollend, sometimes after a newer keyboard or pad move.
    if (scrollingByGesture.current) {
      scrollingByGesture.current = false
      selectCenteredSystem(event)
    }
  }

  return (
    <BrowseLayout
      current={selected ? index + 1 : 0}
      key={account}
      platform={selected?.name}
      searchReturn={searchReturn}
      systemAction={selected ? addSystems : undefined}
      title={t('esde.browse.systems', 'Systems')}
      total={systems.length}
      view='system'
    >
      {selected ? (
        <>
          <div
            className='esde-rail'
            onFocusCapture={() => { scrollingByGesture.current = false }}
            onPointerDown={beginGesture}
            onScrollEnd={finishScroll}
            onWheel={beginGesture}
            ref={rail}
          >
            {systems.map(({ name, text, iconUrl, to }, i) => {
              const active = i === index
              const game = position.games[name]
              return (
                <Link
                  aria-current={active}
                  aria-label={text}
                  className='esde-choice esde-system'
                  data-platform={name}
                  data-testid='esde-system'
                  key={name}
                  onClick={() => remember(name)}
                  onFocus={() => remember(name)}
                  tabIndex={active ? 0 : -1}
                  to={{ pathname: to, search: game?.search ?? (game?.page > 1 ? `page=${game.page}` : '') }}
                >
                  <img
                    alt=''
                    loading='lazy'
                    onError={({ currentTarget }) => {
                      if (currentTarget.getAttribute('src') === iconUrl) {
                        currentTarget.hidden = true
                      } else {
                        currentTarget.src = iconUrl
                      }
                    }}
                    src={getPlatformDevicePhoto(name)}
                  />
                  <span data-long={name.length > 6 || undefined}>{name}</span>
                </Link>
              )
            })}
          </div>
          <div aria-live='polite' className='esde-caption'>
            <h2>{selected.text}</h2>
            {stats.length > 0 ? <p>{stats.join('  ·  ')}</p> : null}
            {!hideEmpty && empty ? (
              <p>{otherSystems ?? t('esde.browse.emptyLibrary', 'No games yet. Switch to Classic to manage your library.')}</p>
            ) : null}
          </div>
        </>
      ) : (
        <div className='esde-empty'>
          <p role='status'>{otherSystems ?? t('esde.browse.noSystems', 'Choose systems in Settings to get started.')}</p>
          {addSystems}
        </div>
      )}
    </BrowseLayout>
  )
}
