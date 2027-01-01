import { ArrowLeft20Regular, ChevronLeft20Regular, ChevronRight20Regular, Search20Regular, Settings20Regular } from '@fluentui/react-icons'
import type { ReactNode } from 'react'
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
import type { GameView } from './browse-state.ts'
import { BrowseToggle } from './browse-toggle.tsx'
import { FindGames } from './find-games.tsx'
import type { SearchPosition } from './game-launch.ts'
import { LibrarySearch } from './library-search.tsx'
import { PlayerScreen } from './player-screen.tsx'
import { EsdeTheme, ThemeButton, ThemeLayers } from './theme.tsx'
import { EsdeTools } from './tools.tsx'
import { useBrowseInput, type GameInput } from './use-browse-input.ts'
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
  title: string
  total: number
  view: 'system' | GameView
}

export function BrowseLayout({
  children, current, game, pagination, platform, rom, searchReturn, title, total, view,
}: Readonly<BrowseLayoutProps>) {
  const { t } = useTranslation()
  const { gamepad } = useGamepads()
  const [settingsOpen, setSettingsOpen] = useSettingsDialogOpen()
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
        <main className='esde-browse' data-view={view} inert={Boolean(opening)} ref={root}>
          <header className='esde-header'>
            <div className='esde-heading'>
              {carousel ? (
                <Logo alt='' height={40} width={40} />
              ) : (
                <Button aria-label={t('common.back')} onClick={back} variant='ghost'>
                  <ArrowLeft20Regular aria-hidden />
                </Button>
              )}
              <h1 title={title}>{title}</h1>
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
                data-filtered={Boolean(game?.favorite || game?.filter) || undefined}
                data-testid='esde-find'
                icon={<Search20Regular aria-hidden />}
                onClick={() => setFind('filter')}
                variant='soft'
              >
                {t('esde.browse.find')}
                {hint('find')}
              </Button>
              <span className='esde-exit'>
                <BrowseToggle />
              </span>
            </div>
          </header>

          <MountedScanStatus />
          <section
            aria-label={title}
            className='esde-stage'
            data-testid={carousel ? 'esde-carousel' : 'esde-gamelist'}
            data-view={view}
          >
            {children}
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
              <span>{hint('confirm')} {t(rom ? 'esde.browse.play' : 'common.confirm')}</span>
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
