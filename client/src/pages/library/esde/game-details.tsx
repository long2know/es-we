import { Spinner } from '@fluentui/react-components'
import { Heart20Filled, Play20Filled } from '@fluentui/react-icons'
import { useId, useRef, type KeyboardEvent } from 'react'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { cores, isCoreName, supportsSaveStates } from '#@/constants/core.ts'
import { isExtendedPlatform, platformMap } from '#@/constants/platform.ts'
import { Button, Dialog } from '#@/ui/index.ts'
import { humanizeDate } from '#@/utils/isomorphic/misc.ts'
import { useSettingsDialogOpen } from '../atoms.ts'
import { GameReadiness } from '../components/game-buttons/game-readiness.tsx'
import { useLaunchIssue } from '../components/game-buttons/launch-checks.ts'
import { SnapshotHint } from '../components/game-buttons/snapshot-hint.tsx'
import { useDate } from '../hooks/use-date.ts'
import { BrowseArtwork } from './browse-artwork.tsx'
import { useGameMetadata } from './game-metadata.ts'
import { useDetailsPlayback } from './use-details-playback.ts'
import { useDialogGamepad } from './use-dialog-gamepad.ts'
import type { BrowseAction } from './use-esde-gamepad.ts'
import './game-details.css'

interface GameDetailsProps {
  close: () => void
  launch: (startFresh: boolean) => void
  rom: Rom
}

const scrollKeys: Record<string, BrowseAction> = {
  ArrowDown: 'down',
  ArrowUp: 'up',
  End: 'last',
  Home: 'first',
  PageDown: 'nextPage',
  PageUp: 'previousPage',
}

export function GameDetails({ close, launch, rom }: Readonly<GameDetailsProps>) {
  const { t } = useTranslation()
  const { dateFormat } = useDate()
  const playback = useDetailsPlayback(rom)
  const game = playback?.rom ?? rom
  const issue = useLaunchIssue(game)
  const [settingsOpen] = useSettingsDialogOpen()
  const { description, facts, title } = useGameMetadata(game)
  const snapshot = playback?.snapshot
  const saveStatus = useId()
  const content = useRef<HTMLDivElement>(null)

  function scroll(action: BrowseAction) {
    const panel = content.current
    if (!panel) return false
    if (action === 'first' || action === 'last') {
      panel.scrollTop = action === 'first' ? 0 : panel.scrollHeight
    } else if (action === 'up' || action === 'down') {
      panel.scrollTop += (action === 'up' ? -1 : 1) * panel.clientHeight / 3
    } else if (action === 'previousPage' || action === 'nextPage') {
      panel.scrollTop += (action === 'previousPage' ? -1 : 1) * panel.clientHeight * 0.9
    } else {
      return false
    }
    return true
  }

  const dialogId = useDialogGamepad(!settingsOpen, close, (action) => {
    if (action !== 'details') return scroll(action)
    close()
    return true
  })

  function handleKey(event: KeyboardEvent) {
    if (event.altKey || event.ctrlKey || event.metaKey || event.nativeEvent.isComposing) return
    if (event.key === 'Backspace' || event.key.toLowerCase() === 'i') {
      event.preventDefault()
      if (!event.repeat) close()
    } else if (scrollKeys[event.key]) {
      event.preventDefault()
      scroll(scrollKeys[event.key])
    } else if (event.repeat && ['Enter', ' ', 'Escape'].includes(event.key)) {
      event.preventDefault()
    }
  }

  if (settingsOpen) return null

  return (
    <Dialog.Root onOpenChange={(open) => { if (!open) close() }} open>
      <Dialog.Content
        aria-label={`${t('esde.browse.details')} · ${title}`}
        className='esde-info-dialog'
        data-esde-dialog={dialogId}
        data-testid='esde-details-dialog'
        onKeyDown={handleKey}
        width='52rem'
      >
        <div className='flex items-center justify-between gap-3'>
          <Dialog.Title className='mb-0! pr-0!'>{t('esde.browse.details')}</Dialog.Title>
          <span className='text-sm text-(--gray-11)'>↑↓ {t('esde.browse.scroll')}</span>
        </div>
        <div aria-label={title} className='esde-info-content' data-testid='esde-details-content' ref={content} role='region' tabIndex={-1}>
          {issue ? (
            <div className='col-span-full' role='alert'>
              <GameReadiness issue={issue} rom={game} />
            </div>
          ) : null}
          <div className='esde-artwork esde-info-cover'>
            <BrowseArtwork eager rom={game} />
          </div>
          <div className='min-w-0'>
            <p className='mb-1 flex items-center gap-2 text-sm font-medium text-(--accent-11)'>
              {game.isFavorite ? <Heart20Filled aria-label={t('nav.favorites')} role='img' /> : null}
              {t(platformMap[game.platform].displayNameI18nKey)}
            </p>
            <h2 className='esde-title'>{title}</h2>
            <dl className='esde-info-facts'>
              {facts.map(([field, label, value]) => (
                <div key={field}><dt>{label}</dt><dd>{value}</dd></div>
              ))}
              {game.gameRating != null ? <div><dt>{t('esde.browse.rating')}</dt><dd>{game.gameRating}</dd></div> : null}
              {playback?.core ? (
                <div>
                  <dt>{t('common.emulator')}</dt>
                  <dd>{isCoreName(playback.core) ? cores[playback.core].displayName : t('common.unknown')}</dd>
                </div>
              ) : null}
              <div className='col-span-full'><dt>{t('game.rom')}</dt><dd>{game.fileName}</dd></div>
            </dl>
            {isExtendedPlatform(game.platform) ? (
              <p className='mt-3 text-sm'>{t(platformMap[game.platform].info.notesI18nKey)}</p>
            ) : null}
            {description ? <p className='esde-description'>{description}</p> : null}
          </div>
        </div>
        <div className='grid gap-3 border-t border-(--gray-5) pt-3'>
          {issue ? null : playback === undefined ? (
            <Spinner label={t('esde.browse.checkingSave')} size='tiny' />
          ) : playback === null ? (
            <p className='text-sm' role='status'>{t('esde.browse.saveUnavailable')}</p>
          ) : (
            <div className='text-sm' id={saveStatus} role='status'>
              {snapshot ? (
                <>
                  <strong>
                    {t(snapshot.type === 'manual' ? 'esde.browse.manualSnapshot' : 'emulator.autoSave')} ·{' '}
                    {t('common.savedAt')} <time dateTime={snapshot.createdAt}>{humanizeDate(snapshot.createdAt, dateFormat)}</time>
                    {snapshot.playlist ? ` · ${t('emulator.playlistDisc', { number: snapshot.playlist.disc })}` : null}
                  </strong>
                  <p>{t('esde.browse.startFreshHelp')}</p>
                </>
              ) : (
                <strong data-testid='esde-details-no-snapshot'>
                  {t(supportsSaveStates(playback.core) ? 'esde.browse.noSnapshot' : 'esde.browse.snapshotsUnsupported')}
                </strong>
              )}
              {supportsSaveStates(playback.core) ? <p><SnapshotHint /></p> : null}
            </div>
          )}
          <div className='esde-info-actions'>
            {!issue ? (
              <Button
                aria-describedby={playback ? saveStatus : undefined}
                data-testid={snapshot ? 'esde-details-resume' : 'esde-details-play'}
                icon={<Play20Filled aria-hidden />}
                onClick={() => launch(false)}
              >
                {t(snapshot ? 'game.resume' : 'esde.browse.play')}
              </Button>
            ) : null}
            {!issue && snapshot ? (
              <Button aria-describedby={saveStatus} data-testid='esde-details-fresh' onClick={() => launch(true)} variant='outline'>
                {t('esde.browse.startFresh')}
              </Button>
            ) : null}
            <Button data-testid='esde-details-back' onClick={close} variant='soft'>{t('common.back')}</Button>
          </div>
        </div>
      </Dialog.Content>
    </Dialog.Root>
  )
}
