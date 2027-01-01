import { ArrowLeft20Regular, ChevronLeft20Regular, ChevronRight20Regular, Settings20Regular } from '@fluentui/react-icons'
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
import { PlayerScreen } from './player-screen.tsx'
import { EsdeTheme, ThemeButton, ThemeLayers } from './theme.tsx'
import { EsdeTools } from './tools.tsx'
import { useBrowseInput, type GameInput } from './use-browse-input.ts'
import './browse.css'

interface BrowseLayoutProps {
  children: ReactNode
  current: number
  game?: GameInput
  pagination?: RomsPagination
  platform?: PlatformName
  rom?: Rom
  title: string
  total: number
  view: 'system' | GameView
}

export function BrowseLayout({ children, current, game, pagination, platform, rom, title, total, view }: Readonly<BrowseLayoutProps>) {
  const { t } = useTranslation()
  const { connected } = useGamepads()
  const [settingsOpen, setSettingsOpen] = useSettingsDialogOpen()
  const carousel = view === 'system'
  const { back, cancelKey, changePage, changeView, move, opening, root } = useBrowseInput(
    view, carousel ? platform : rom?.id, pagination, game,
  )
  const labels = {
    basic: t('esde.browse.basic', 'Basic'),
    detailed: t('esde.browse.detailed', 'Detailed'),
    grid: t('esde.browse.grid', 'Grid'),
    video: t('esde.browse.video', 'Video'),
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
              <span><kbd>{connected ? 'A' : 'Enter'}</kbd> {t(carousel ? 'common.confirm' : 'emulator.start')}</span>
              <span><kbd>{connected ? 'B' : 'Esc'}</kbd> {t('common.back')}</span>
              <span><kbd>{connected ? 'Start' : 'M'}</kbd> {t('common.menu')}</span>
            </div>
            {pagination && pagination.pages > 1 ? (
              <nav aria-label={t('esde.browse.pages', 'Pages')} className='esde-step'>
                <Button
                  aria-label={t('esde.browse.previousPage', 'Previous page')}
                  disabled={pagination.current <= 1}
                  onClick={() => changePage(-1)}
                  variant='ghost'
                >
                  {connected ? 'LB' : 'PgUp'}
                </Button>
                <span>{pagination.current} / {pagination.pages}</span>
                <Button
                  aria-label={t('esde.browse.nextPage', 'Next page')}
                  disabled={pagination.current >= pagination.pages}
                  onClick={() => changePage(1)}
                  variant='ghost'
                >
                  {connected ? 'RB' : 'PgDn'}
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
                <kbd>{connected ? 'X' : 'V'}</kbd>
                {labels[view]}
              </Button>
            ) : null}
          </footer>
        </main>
      </EsdeTheme>
      <SettingsDialog esde onOpenChange={setSettingsOpen} open={settingsOpen} />
      {opening ? (
        <PlayerScreen back={back} cancelKey={cancelKey} name={rom?.gameName || rom?.fileName} romId={opening.romId} />
      ) : (
        <PendingMask />
      )}
    </>
  )
}
