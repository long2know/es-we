import {
  ArrowLeft20Regular, ChevronDoubleLeft20Regular, ChevronDoubleRight20Regular, ChevronLeft20Regular,
  ChevronRight20Regular, ImageMultiple20Regular, Search20Regular, Settings20Regular, Warning16Regular,
} from '@fluentui/react-icons'
import { type KeyboardEvent, type ReactNode, useState } from 'react'
import { useTranslation } from 'react-i18next'
import type { Rom, RomsPagination } from '#@/api/models.ts'
import { metadata } from '#@/constants/metadata.ts'
import type { PlatformName } from '#@/constants/platform.ts'
import { Logo } from '#@/pages/components/logo.tsx'
import { Button } from '#@/ui/index.ts'
import { useSettingsDialogOpen } from '../atoms.ts'
import { SettingsDialog } from '../components/library-layout/layout-menu/settings-dialog/settings-dialog.tsx'
import { MountedScanStatus } from '../components/library-layout/mounted-scan-status.tsx'
import { PendingMask } from '../components/pending-mask.tsx'
import { useGamepads } from '../hooks/use-gamepads.ts'
import { useKeyboardMapping } from '../hooks/use-keyboard-mapping.ts'
import { getFileUrl } from '../utils/file.ts'
import { getKeyNameFromCode } from '../utils/keyboard.ts'
import type { GameView } from './browse-state.ts'
import { BrowseToggle } from './browse-toggle.tsx'
import { FindGames } from './find-games.tsx'
import type { SearchPosition } from './game-launch.ts'
import { LibrarySearch } from './library-search.tsx'
import { MediaViewer, OpenMediaContext } from './media-viewer.tsx'
import { PlayerScreen } from './player-screen.tsx'
import { getLocalMedia } from './preview-media.tsx'
import { EsdeTheme, ThemeButton, ThemeLayers } from './theme.tsx'
import { EsdeTools } from './tools.tsx'
import { useBrowseInput, type GameInput } from './use-browse-input.ts'
import { useGameReadiness } from './use-game-readiness.ts'
import './browse.css'

const keys = {
  back: 'Esc', confirm: 'Enter', details: 'I', find: '/', first: 'Home', last: 'End',
  menu: 'M', nextPage: 'PgDn', previousPage: 'PgUp', view: 'V',
}
const nintendo = ['B', 'A', 'Y', 'X', 'L', 'R', 'ZL', 'ZR', 'Select', 'Start', 'L3', 'R3', '↑', '↓', '←', '→']
const xbox = ['A', 'B', 'X', 'Y', 'LB', 'RB', 'LT', 'RT', 'Select', 'Start', 'L3', 'R3', '↑', '↓', '←', '→']
const faces = ['icon-[mdi--gamepad-circle-down]', 'icon-[mdi--gamepad-circle-right]', 'icon-[mdi--gamepad-circle-left]', 'icon-[mdi--gamepad-circle-up]']

interface BrowseLayoutProps {
  children: ReactNode
  current: number
  game?: GameInput
  pagination?: RomsPagination
  platform?: PlatformName
  rom?: Rom
  searchReturn?: SearchPosition
  systemAction?: ReactNode
  title: string
  total: number
  view: 'system' | GameView
}

export function BrowseLayout({
  children, current, game, pagination, platform, rom, searchReturn, systemAction, title, total, view,
}: Readonly<BrowseLayoutProps>) {
  const { t } = useTranslation()
  const { gamepad } = useGamepads()
  const keyboard = useKeyboardMapping()
  const [keyboardUsed, setKeyboardUsed] = useState(false)
  const [settingsOpen, setSettingsOpen] = useSettingsDialogOpen()
  const [viewer, setViewer] = useState<{ id: string; start: number }>()
  const { blocked, summary } = useGameReadiness(rom)
  const media = rom ? getLocalMedia(rom) : []
  const mediaKey = !Object.values(keyboard).includes('g') && media.length > 0
  const carousel = view === 'system'
  const { back, buttons, cancelKey, changePage, changeView, confirmButtonStyle, find, move, opening, root, setFind } = useBrowseInput(
    view, carousel ? platform : rom?.id, pagination, game, searchReturn,
  )
  const labels = {
    basic: t('esde.browse.basic', 'Basic'),
    detailed: t('esde.browse.detailed', 'Detailed'),
    grid: t('esde.browse.grid', 'Grid'),
    video: t('esde.browse.video', 'Video'),
  }

  function openMedia(src?: string) {
    if (!rom || !media.length || find || opening || settingsOpen || game?.inspecting) return
    const start = src ? media.findIndex(({ fileId }) => getFileUrl(fileId) === src) : 0
    setViewer({ id: rom.id, start: Math.max(0, start) })
  }

  function handleKey(event: KeyboardEvent<HTMLElement>) {
    if (!(event.target instanceof HTMLElement) || !event.currentTarget.contains(event.target)) return
    if (!keyboardUsed) setKeyboardUsed(true)
    if (event.defaultPrevented || event.metaKey || event.ctrlKey || event.altKey || event.nativeEvent.isComposing) return
    if (mediaKey && (getKeyNameFromCode(event.code) ?? event.key.toLowerCase()) === 'g') {
      event.preventDefault()
      if (!event.repeat) openMedia()
    }
  }

  function hint(action: keyof typeof keys) {
    const index = buttons.find(([, name]) => action === name)?.[0]
    if (index === undefined || !gamepad?.buttons[index]) return <kbd>{keys[action]}</kbd>
    const label = (confirmButtonStyle === 'xbox' ? xbox : nintendo)[index] ?? `#${index}`
    return (
      <kbd data-button={index}>
        {faces[index] ? <i aria-hidden className={faces[index]} /> : null}
        {label}
      </kbd>
    )
  }

  return (
    <>
      <title>{`${title} - ${metadata.title}`}</title>
      <EsdeTheme rom={rom} system={platform ?? ''} view={view}>
        <main
          className='esde-browse'
          data-shortcuts={Boolean(gamepad || keyboardUsed) || undefined}
          data-view={view}
          inert={Boolean(opening)}
          onKeyDown={handleKey}
          ref={root}
        >
          <header className='esde-header'>
            <div className='esde-heading'>
              {carousel ? (
                <Logo alt='' height={40} width={40} />
              ) : (
                <Button aria-label={t('common.back')} onClick={back} variant='ghost'>
                  <ArrowLeft20Regular aria-hidden />
                </Button>
              )}
              <div className='esde-heading-copy'>
                <h1 title={title}>{title}</h1>
                {rom && summary ? (
                  <div className='esde-readiness' data-blocked={blocked} data-testid='esde-readiness' role='status' title={summary}>
                    {blocked ? <Warning16Regular aria-hidden /> : null}
                    <span>{summary}</span>
                  </div>
                ) : null}
              </div>
            </div>
            <div aria-label={t('common.menu')} className='esde-actions' role='toolbar'>
              <EsdeTools platform={platform} rom={rom} />
              <ThemeButton />
              <Button
                aria-label={t('nav.settings')}
                data-testid='esde-settings'
                onClick={() => setSettingsOpen(true)}
                title={t('nav.settings')}
                variant='ghost'
              >
                <Settings20Regular aria-hidden />
              </Button>
              <Button
                aria-haspopup='dialog'
                aria-keyshortcuts='/'
                aria-label={t('esde.browse.find')}
                className='esde-find'
                data-filtered={Boolean(game?.favorite || game?.filter || game?.initial) || undefined}
                data-testid='esde-find'
                icon={<Search20Regular aria-hidden />}
                onClick={() => setFind('filter')}
                variant='soft'
              >
                <span>{t('esde.browse.find')}</span>
                {hint('find')}
              </Button>
              {media.length ? (
                <Button
                  aria-haspopup='dialog'
                  aria-keyshortcuts={mediaKey ? 'G' : undefined}
                  aria-label={t('game.media.media')}
                  className='esde-media'
                  data-testid='esde-media'
                  icon={<ImageMultiple20Regular aria-hidden />}
                  onClick={({ currentTarget }) => {
                    currentTarget.focus({ preventScroll: true })
                    openMedia()
                  }}
                  title={t('esde.browse.viewMedia')}
                  variant='soft'
                >
                  <span>{t('game.media.media')}</span>
                  {mediaKey && !gamepad ? <kbd>G</kbd> : null}
                </Button>
              ) : null}
              <span className='esde-exit'>
                <BrowseToggle />
              </span>
              {systemAction}
            </div>
          </header>

          <MountedScanStatus />
          <section
            aria-label={title}
            className='esde-stage'
            data-testid={carousel ? 'esde-carousel' : 'esde-gamelist'}
            data-view={view}
          >
            <OpenMediaContext value={media.length ? openMedia : undefined}>
              {children}
            </OpenMediaContext>
            <ThemeLayers />
          </section>

          <footer className='esde-footer'>
            <div className='esde-step'>
              <Button
                aria-label={t('esde.browse.previous', 'Previous')}
                disabled={total < 2}
                onClick={() => move('left')}
                variant='ghost'
              >
                <ChevronLeft20Regular aria-hidden />
              </Button>
              <span>{current} / {total}</span>
              <Button
                aria-label={t('esde.browse.next', 'Next')}
                disabled={total < 2}
                onClick={() => move('right')}
                variant='ghost'
              >
                <ChevronRight20Regular aria-hidden />
              </Button>
            </div>
            <div className='esde-hints'>
              <span>{hint('confirm')} {t(blocked ? 'esde.browse.unavailable' : rom ? 'esde.browse.play' : 'common.confirm')}</span>
              <span>{hint('back')} {t('common.back')}</span>
              <span>{hint('menu')} {t('common.menu')}</span>
              {rom ? <span>{hint('details')} {t('esde.browse.details')}</span> : null}
            </div>
            {pagination && pagination.pages > 1 ? (
              <nav aria-label={t('esde.browse.pages', 'Pages')} className='esde-step'>
                <Button
                  aria-label={t('esde.browse.previousPage', 'Previous page')}
                  disabled={pagination.current <= 1}
                  onClick={() => changePage(-1)}
                  variant='ghost'
                >
                  {hint('previousPage')}
                  <ChevronDoubleLeft20Regular aria-hidden className='esde-touch-only' />
                </Button>
                <Button
                  aria-haspopup='dialog'
                  aria-label={`${t('esde.browse.goToPage')} · ${pagination.current} / ${pagination.pages}`}
                  onClick={() => setFind('page')}
                  title={t('esde.browse.goToPage')}
                  variant='soft'
                >
                  {pagination.current} / {pagination.pages}
                </Button>
                <Button
                  aria-label={t('esde.browse.nextPage', 'Next page')}
                  disabled={pagination.current >= pagination.pages}
                  onClick={() => changePage(1)}
                  variant='ghost'
                >
                  {hint('nextPage')}
                  <ChevronDoubleRight20Regular aria-hidden className='esde-touch-only' />
                </Button>
              </nav>
            ) : null}
            {!carousel ? (
              <Button
                aria-keyshortcuts='V'
                data-testid='esde-view'
                data-view={view}
                onClick={changeView}
                title={t('esde.browse.view', 'Change view')}
                variant='soft'
              >
                {hint('view')}
                {labels[view]}
              </Button>
            ) : null}
          </footer>
        </main>
      </EsdeTheme>
      {viewer && rom && viewer.id === rom.id && media.length ? (
        <MediaViewer close={() => setViewer(undefined)} items={media} rom={rom} start={viewer.start} />
      ) : null}
      {find && carousel && !opening ? (
        <LibrarySearch
          close={() => setFind(undefined)}
          hint={hint}
          onLaunch={setFind}
          restore={typeof find === 'object' ? find : undefined}
        />
      ) : null}
      {typeof find === 'string' && game && pagination && platform ? (
        <FindGames close={() => setFind(undefined)} field={find} game={game} hint={hint} pagination={pagination} platform={platform} />
      ) : null}
      <SettingsDialog esde onOpenChange={setSettingsOpen} open={settingsOpen} />
      {opening ? (
        <PlayerScreen
          back={back}
          cancelKey={cancelKey}
          name={opening.view === 'system' ? opening.title : rom?.gameName || rom?.fileName}
          romId={opening.romId}
        />
      ) : (
        <PendingMask />
      )}
    </>
  )
}
