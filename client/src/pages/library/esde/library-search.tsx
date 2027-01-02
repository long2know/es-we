import { Select, Spinner } from '@fluentui/react-components'
import {
  ChevronLeft20Regular,
  ChevronRight20Regular,
  Dismiss20Regular,
  Heart20Filled,
  Keyboard20Regular,
  Play20Filled,
  Warning20Regular,
} from '@fluentui/react-icons'
import { useEffect, useRef, useState, type KeyboardEvent, type ReactNode } from 'react'
import { useTranslation } from 'react-i18next'
import { useLocation, useNavigate, useNavigation } from 'react-router'
import type { LaunchRecord, SearchRom } from '#@/api/models.ts'
import { platformMap, platforms } from '#@/constants/platform.ts'
import { Button, Dialog, TextField } from '#@/ui/index.ts'
import { getRomGoodcodes } from '#@/utils/client/library.ts'
import { platformGameFilterMaxLength } from '#@/utils/isomorphic/platform-game-filter.ts'
import { usePreference } from '../hooks/use-preference.ts'
import { getRomUrl } from '../utils/rom.ts'
import { useBrowseKey } from './browse-state.ts'
import { requestGameLaunch, type SearchPosition } from './game-launch.ts'
import { moveSearchKey, SearchKeyboard } from './search-keyboard.tsx'
import { useDialogGamepad } from './use-dialog-gamepad.ts'
import { isDirection, type BrowseAction } from './use-esde-gamepad.ts'
import { useGameReadinessSummaries } from './use-game-readiness.ts'
import { useLibraryResults, type LibraryQuery } from './use-library-results.ts'
import './library-search.css'

interface LibrarySearchProps {
  close: () => void
  hint: (action: 'confirm' | 'previousPage' | 'nextPage') => ReactNode
  onLaunch: (position: SearchPosition) => void
  restore?: SearchPosition
}

type Game = LaunchRecord | SearchRom
type FocusTarget = 'first' | 'last' | SearchPosition

const directions: Record<string, BrowseAction> = {
  ArrowDown: 'down',
  ArrowLeft: 'left',
  ArrowRight: 'right',
  ArrowUp: 'up',
  End: 'last',
  Home: 'first',
  PageDown: 'nextPage',
  PageUp: 'previousPage',
}

function gameTitle(game: Game) {
  return game.gameName || getRomGoodcodes(game).rom || game.fileName
}

function resultButtons(list: HTMLElement) {
  return Array.from(list.querySelectorAll<HTMLButtonElement>('button[data-rom-id]'))
}

function focusResult(button: HTMLButtonElement, list: HTMLElement, top?: number) {
  button.focus({ preventScroll: true })
  if (top !== undefined) {
    list.scrollTop = top
    const frame = list.getBoundingClientRect()
    const row = button.getBoundingClientRect()
    if (row.bottom > frame.top && row.top < frame.bottom) return
  }
  button.scrollIntoView({ block: 'nearest' })
}

export function LibrarySearch({ close, hint, onLaunch, restore }: Readonly<LibrarySearchProps>) {
  const { t } = useTranslation()
  const account = useBrowseKey()
  const { key } = useLocation()
  const navigate = useNavigate()
  const navigation = useNavigation()
  const { preference } = usePreference()
  const enabled = preference.ui.platforms
  const restored = restore?.platform && !enabled.includes(restore.platform) ? undefined : restore
  const [request, setRequest] = useState<LibraryQuery>({
    page: restored?.page ?? 1, platform: restored?.platform, text: restore?.query ?? '',
  })
  const [selected, setSelected] = useState(restored?.romId)
  const [composing, setComposing] = useState(false)
  const [picking, setPicking] = useState(false)
  const recentIds = restored?.platform === request.platform ? restored?.recentIds : undefined
  const { failed, loading, pagination, query, rows } = useLibraryResults(request, enabled, composing || picking, recentIds)
  const readiness = useGameReadinessSummaries(rows)
  const currentIndex = Math.max(0, rows.findIndex((rom) => rom.id === selected))
  const current = rows[currentIndex]
  const currentStatus = readiness[currentIndex]
  const prompt = request.platform
    ? t('esde.search.system', { system: t(platformMap[request.platform].displayNameI18nKey) })
    : t('esde.search.allSystems')
  const input = useRef<HTMLInputElement>(null)
  const clear = useRef<HTMLButtonElement>(null)
  const keyboard = useRef<HTMLButtonElement>(null)
  const grid = useRef<HTMLDivElement>(null)
  const list = useRef<HTMLDivElement>(null)
  const retry = useRef<HTMLButtonElement>(null)
  const pendingFocus = useRef<FocusTarget | undefined>(restored)
  const activating = useRef(false)

  useEffect(() => {
    const target = pendingFocus.current
    if (loading || !target || !list.current) return
    if (failed) {
      retry.current?.focus()
      return
    }
    pendingFocus.current = undefined
    const buttons = resultButtons(list.current)
    const saved = typeof target === 'object' ? target : undefined
    const button = buttons.find((item) => item.dataset.romId === saved?.romId) ?? buttons.at(target === 'last' ? -1 : 0)
    if (button) {
      focusResult(button, list.current, saved?.top)
    } else input.current?.focus()
  }, [failed, loading, request])

  function change(text: string, system: string = request.platform ?? '') {
    pendingFocus.current = undefined
    setSelected(undefined)
    const platform = enabled.find((name) => name === system)
    setRequest({ page: 1, platform, text: text.slice(0, platformGameFilterMaxLength), typing: true })
  }

  function loadPage(page: number, target: FocusTarget = 'first') {
    pendingFocus.current = target
    setSelected(undefined)
    list.current?.focus({ preventScroll: true })
    setRequest({ page, platform: request.platform, text: request.text })
  }

  function toggleKeyboard() {
    pendingFocus.current = undefined
    if (picking) input.current?.focus({ preventScroll: true })
    setPicking(!picking)
  }

  function back() {
    if (picking) toggleKeyboard()
    else close()
  }

  async function play(rom: Game) {
    if (
      !account || !list.current || loading || failed || activating.current || navigation.state !== 'idle' ||
      input.current?.value !== request.text
    ) return
    activating.current = true
    const position: SearchPosition = {
      account,
      from: key,
      page: request.page,
      platform: request.platform,
      query: request.text,
      recentIds: query ? undefined : rows.map((row) => row.id),
      romId: rom.id,
      title: gameTitle(rom),
      top: list.current.scrollTop,
      view: 'system',
    }
    // Also retain the cursor locally if Back interrupts the game loader before it commits.
    onLaunch(position)
    try {
      await navigate(getRomUrl(rom), { state: requestGameLaunch(position) })
    } finally {
      activating.current = false
    }
  }

  function move(step: number) {
    if (loading) {
      pendingFocus.current = step > 0 ? 'first' : 'last'
      return
    }
    if (!list.current) return
    const buttons = resultButtons(list.current)
    if (!buttons.length) {
      const recovery = retry.current ?? (request.text ? clear.current : keyboard.current)
      const target = document.activeElement === recovery ? input.current : recovery
      target?.focus()
      return
    }
    const index = buttons.findIndex((button) => button === document.activeElement)
    const next = index < 0 ? (step > 0 ? 0 : buttons.length - 1) : index + step
    if (buttons[next]) focusResult(buttons[next], list.current)
    else input.current?.focus()
  }

  function navigateResults(action: BrowseAction) {
    if (picking && grid.current && isDirection(action)) {
      moveSearchKey(grid.current, action)
    } else if (action === 'up' || action === 'down') {
      move(action === 'up' ? -1 : 1)
    } else if (action === 'previousPage' || action === 'nextPage') {
      const page = request.page + (action === 'nextPage' ? 1 : -1)
      if (pagination && page >= 1 && page <= pagination.pages) loadPage(page)
    } else if ((action === 'first' || action === 'last') && list.current) {
      const page = action === 'first' ? 1 : pagination?.pages || 1
      if (page !== request.page) loadPage(page, action)
      else {
        const button = resultButtons(list.current).at(action === 'first' ? 0 : -1)
        if (button) focusResult(button, list.current)
      }
    } else {
      return false
    }
    return true
  }

  const dialogId = useDialogGamepad(true, back, (action) => {
    if (composing) return true
    if (document.activeElement instanceof HTMLSelectElement && (action === 'up' || action === 'confirm')) {
      input.current?.focus()
      return true
    }
    if (action === 'find' || (action === 'confirm' && document.activeElement === input.current)) {
      toggleKeyboard()
      return true
    }
    return navigateResults(action)
  })

  function handleKey(event: KeyboardEvent) {
    if (composing || event.nativeEvent.isComposing) {
      if (event.key === 'Escape') event.preventDefault()
      return
    }
    if (event.altKey || event.ctrlKey || event.metaKey || event.target instanceof HTMLSelectElement) return
    const editing = event.target === input.current
    if (event.repeat && (event.key === 'Enter' || event.key === 'Escape' || (!editing && event.key === ' '))) {
      event.preventDefault()
    } else if (editing && event.key === 'Enter') {
      event.preventDefault()
      if (current) void play(current)
    } else if (!editing && event.key === 'Backspace') {
      event.preventDefault()
      if (!event.repeat) back()
    } else if (!editing && event.key === '/') {
      event.preventDefault()
      input.current?.focus()
      input.current?.select()
    } else if (editing && ['Home', 'End', 'ArrowLeft', 'ArrowRight'].includes(event.key)) {
      return
    } else if (directions[event.key] && navigateResults(directions[event.key])) {
      event.preventDefault()
    }
  }

  return (
    <Dialog.Root onOpenChange={(open) => { if (!open) back() }} open>
      <Dialog.Content
        className='esde-find-dialog esde-search-dialog'
        data-esde-dialog={dialogId}
        data-testid='esde-search-dialog'
        onKeyDown={handleKey}
        width='42rem'
      >
        <div className='flex items-center justify-between gap-2'>
          <Dialog.Title className='mb-0! pr-0!'>{t('esde.browse.find')}</Dialog.Title>
          <span className='text-sm font-medium tabular-nums' data-testid='esde-search-status' role='status'>
            {picking ? t('common.keyboard') : query ? t('esde.search.results') : t('common.recent')}
            {!loading && !failed ? ` · ${pagination?.total ?? rows.length}` : null}
          </span>
        </div>
        <div className='esde-search-controls'>
          <TextField.Root
            aria-label={prompt}
            autoComplete='off'
            data-testid='esde-search-input'
            enterKeyHint='search'
            inputMode='search'
            maxLength={platformGameFilterMaxLength}
            onChange={(event) => change(event.currentTarget.value)}
            onCompositionEnd={(event) => {
              change(event.currentTarget.value)
              setComposing(false)
            }}
            onCompositionStart={() => setComposing(true)}
            onFocus={() => setPicking(false)}
            placeholder={prompt}
            ref={input}
            size='3'
            spellCheck={false}
            type='search'
            value={request.text}
          />
          <Select
            aria-label={t('common.system')}
            className='esde-search-system'
            data-testid='esde-search-system'
            onChange={(_, { value }) => change(request.text, value)}
            onFocus={() => setPicking(false)}
            size='large'
            value={request.platform ?? ''}
          >
            <option value=''>{t('esde.tools.allSystems')}</option>
            {platforms.filter(({ name }) => enabled.includes(name)).map(({ name, displayNameI18nKey }) => (
              <option key={name} value={name}>{t(displayNameI18nKey)}</option>
            ))}
          </Select>
          <Button
            aria-label={t('esde.search.clear')}
            data-testid='esde-search-clear'
            disabled={!request.text}
            icon={<Dismiss20Regular aria-hidden />}
            onClick={() => {
              change('')
              input.current?.focus()
            }}
            ref={clear}
            title={t('esde.search.clear')}
            variant='ghost'
          />
          <Button
            aria-label={t('common.keyboard')}
            aria-pressed={picking}
            data-testid='esde-search-keyboard'
            icon={<Keyboard20Regular aria-hidden />}
            onClick={toggleKeyboard}
            ref={keyboard}
            title={t('common.keyboard')}
            variant={picking ? 'solid' : 'soft'}
          />
        </div>
        {picking ? (
          <SearchKeyboard change={change} done={toggleKeyboard} grid={grid} text={request.text} />
        ) : (
          <div aria-busy={loading} className='esde-search-results' data-testid='esde-search-results' ref={list} tabIndex={-1}>
            {loading ? (
              <Spinner label={t('esde.search.searching')} size='small' />
            ) : failed ? (
              <div className='grid justify-items-center gap-3'>
                <p data-testid='esde-search-error' role='alert'>{t('esde.search.failed')}</p>
                <Button
                  data-testid='esde-search-retry'
                  onClick={() => loadPage(request.page, pendingFocus.current)}
                  ref={retry}
                >
                  {t('common.retry')}
                </Button>
              </div>
            ) : rows.length === 0 ? (
              <p data-testid='esde-search-empty' role='status'>{t(query ? 'esde.search.empty' : 'esde.search.noRecent')}</p>
            ) : rows.map((rom, index) => {
              const title = gameTitle(rom)
              const platform = t(platformMap[rom.platform].displayNameI18nKey)
              const { action, canResume, summary } = readiness[index]
              return (
                <button
                  aria-current={rom === current}
                  aria-label={`${title} · ${platform} · ${summary || action}`}
                  className='esde-search-result'
                  data-platform={rom.platform}
                  data-rom-id={rom.id}
                  data-testid='esde-search-result'
                  key={rom.id}
                  onClick={() => void play(rom)}
                  onFocus={() => setSelected(rom.id)}
                  tabIndex={rom === current ? 0 : -1}
                  title={rom.fileName}
                  type='button'
                >
                  <span className='grid min-w-0 gap-0.5'>
                    <strong className='truncate'>{title}</strong>
                    <span className='truncate text-sm'>{platform}</span>
                    {summary ? (
                      <span className='esde-search-warning truncate text-sm' data-testid='esde-search-readiness' title={summary}>
                        {summary}
                      </span>
                    ) : null}
                  </span>
                  {rom.isFavorite ? <Heart20Filled aria-label={t('nav.favorites')} role='img' /> : null}
                  {summary ? <Warning20Regular aria-hidden className='esde-search-warning' /> : canResume ? (
                    <strong aria-hidden className='esde-search-resume' data-testid='esde-search-resume'>{action}</strong>
                  ) : <Play20Filled aria-hidden />}
                </button>
              )
            })}
          </div>
        )}
        <div className='esde-search-footer'>
          {!picking && pagination && pagination.pages > 0 ? (
            <nav aria-label={t('esde.browse.pages')}>
              <Button
                aria-label={t('esde.browse.previousPage')}
                data-testid='esde-search-previous'
                disabled={pagination.current <= 1}
                onClick={() => loadPage(pagination.current - 1)}
                variant='soft'
              >
                <ChevronLeft20Regular aria-hidden />
                {hint('previousPage')}
              </Button>
              <span data-testid='esde-search-page'>{pagination.current} / {pagination.pages}</span>
              <Button
                aria-label={t('esde.browse.nextPage')}
                data-testid='esde-search-next'
                disabled={pagination.current >= pagination.pages}
                onClick={() => loadPage(pagination.current + 1)}
                variant='soft'
              >
                {hint('nextPage')}
                <ChevronRight20Regular aria-hidden />
              </Button>
            </nav>
          ) : null}
          {currentStatus?.blocked ? (
            <span className='esde-search-play esde-search-warning' data-testid='esde-search-footer-readiness' title={currentStatus.summary}>
              <Warning20Regular aria-hidden />
              <span className='truncate'>{currentStatus.summary}</span>
            </span>
          ) : currentStatus ? <span className='esde-search-play'>{hint('confirm')} {currentStatus.action}</span> : null}
          <Button data-testid='esde-search-back' onClick={back} variant='outline'>{t('common.back')}</Button>
        </div>
      </Dialog.Content>
    </Dialog.Root>
  )
}
