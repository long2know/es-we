import { Field, Select } from '@fluentui/react-components'
import { Heart20Filled, Heart20Regular, Keyboard20Regular, Search20Regular } from '@fluentui/react-icons'
import { useEffect, useRef, useState, type ReactNode, type SubmitEvent } from 'react'
import { useTranslation } from 'react-i18next'
import type { RomsPagination } from '#@/api/models.ts'
import { platformMap, type PlatformName } from '#@/constants/platform.ts'
import { Button, Dialog, TextField } from '#@/ui/index.ts'
import { normalizePlatformGameFilter, platformGameFilterMaxLength } from '#@/utils/isomorphic/platform-game-filter.ts'
import { moveSearchKey, SearchKeyboard } from './search-keyboard.tsx'
import type { GameInput } from './use-browse-input.ts'
import { useDialogGamepad } from './use-dialog-gamepad.ts'
import { isDirection } from './use-esde-gamepad.ts'

interface FindGamesProps {
  close: () => void
  field: 'filter' | 'page'
  game: GameInput
  hint: (action: 'first' | 'last' | 'previousPage' | 'nextPage') => ReactNode
  pagination: RomsPagination
  platform: PlatformName
}

export function FindGames({ close, field, game, hint, pagination, platform }: Readonly<FindGamesProps>) {
  const { t } = useTranslation()
  const [draft, setDraft] = useState(game.filter)
  const [favorite, setFavorite] = useState(game.favorite)
  const [initial, setInitial] = useState(game.initial)
  const [sort, setSort] = useState(game.sort)
  const [page, setPage] = useState(String(pagination.current))
  const [picking, setPicking] = useState(false)
  const composing = useRef(false)
  const input = useRef<HTMLInputElement>(null)
  const grid = useRef<HTMLDivElement>(null)
  const favorites = useRef<HTMLButtonElement>(null)
  const pageInput = useRef<HTMLInputElement>(null)
  const form = useRef<HTMLFormElement>(null)
  const filter = normalizePlatformGameFilter(draft)
  const filtered = Boolean(game.filter || game.favorite || game.initial)
  const changed = filter !== game.filter || favorite !== game.favorite || initial !== game.initial || sort !== game.sort
  const { current, pages, total } = pagination

  // Fluent focuses the first control. A deferred autoFocus would steal the next gamepad move.
  useEffect(() => {
    if (field === 'page') pageInput.current?.focus()
  }, [field])

  function apply(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault()
    if (picking || composing.current) return
    if (changed) game.search({ filter, favorite, initial, sort })
    else if (Number(page) !== current) game.goToPage(Number(page))
    close()
  }

  function jump(last: boolean) {
    game.goToPage(last ? pages : 1, last)
    close()
  }

  function changePage(step: number) {
    const next = (Number(page) || current) + step
    setPage(String(Math.min(pages, Math.max(1, next))))
    pageInput.current?.focus()
  }

  function toggleKeyboard() {
    if (picking) input.current?.focus()
    setPicking(!picking)
  }

  function back() {
    if (picking) toggleKeyboard()
    else close()
  }

  const dialogId = useDialogGamepad(true, back, (action) => {
    if (composing.current) return true
    const active = document.activeElement
    if (picking) {
      if (action === 'find') toggleKeyboard()
      else if (grid.current && isDirection(action)) moveSearchKey(grid.current, action)
      return action !== 'confirm'
    }
    if (active === input.current && action === 'confirm' && !draft && !changed) {
      toggleKeyboard()
      return true
    }
    if ((active === input.current && action === 'down') || (active === favorites.current && action === 'up')) {
      (action === 'down' ? favorites : input).current?.focus()
      return true
    }
    if (action === 'find' || (action === 'confirm' && (active instanceof HTMLInputElement || active instanceof HTMLSelectElement))) {
      form.current?.requestSubmit()
      return true
    }
    if (changed || total < 2) return false
    if (action === 'first' || action === 'last') {
      jump(action === 'last')
      return true
    }
    if (!pageInput.current) return false
    const step = action === 'previousPage' ? -10 : action === 'nextPage' ? 10 : 0
    const horizontal = active === pageInput.current && (action === 'left' || action === 'right')
    if (!step && !horizontal) return false
    changePage(step || (action === 'left' ? -1 : 1))
    return true
  })

  return (
    <Dialog.Root onOpenChange={(open) => { if (!open) back() }} open>
      <Dialog.Content
        className='esde-find-dialog'
        data-esde-dialog={dialogId}
        data-testid='esde-find-dialog'
        onKeyDown={(event) => {
          if (composing.current || event.nativeEvent.isComposing) {
            if (event.key === 'Escape') event.preventDefault()
            return
          }
          if (event.ctrlKey || event.metaKey || event.altKey || event.target instanceof HTMLSelectElement) return
          if (event.repeat && (event.key === 'Escape' || event.key === 'Enter' || (picking && event.key === ' '))) event.preventDefault()
          if (picking && event.key === 'Backspace') {
            event.preventDefault()
            if (!event.repeat) back()
          }
          if (picking || changed) return
          if (pages > 1 && (event.key === 'PageUp' || event.key === 'PageDown')) {
            event.preventDefault()
            changePage(event.key === 'PageUp' ? -10 : 10)
          } else if (event.target === pageInput.current && (event.key === 'ArrowLeft' || event.key === 'ArrowRight')) {
            event.preventDefault()
            changePage(event.key === 'ArrowLeft' ? -1 : 1)
          } else if (total > 1 && !(event.target instanceof HTMLInputElement) && (event.key === 'Home' || event.key === 'End')) {
            event.preventDefault()
            jump(event.key === 'End')
          }
        }}
        width='34rem'
      >
        <Dialog.Title>{t('esde.browse.find')} · {t(platformMap[platform].displayNameI18nKey)}</Dialog.Title>
        <form className='grid grid-cols-1 gap-4' onSubmit={apply} ref={form}>
          <div className='flex flex-wrap items-end gap-3'>
            <label className='grid min-w-0 flex-[1_1_11rem] gap-1 font-medium'>
              {t('esde.browse.allPages')}
              <TextField.Root
                autoComplete='off'
                data-testid='esde-find-input'
                enterKeyHint='search'
                inputMode='search'
                maxLength={platformGameFilterMaxLength}
                onChange={(event) => setDraft(event.currentTarget.value)}
                onCompositionEnd={() => { composing.current = false }}
                onCompositionStart={() => { composing.current = true }}
                onFocus={() => setPicking(false)}
                placeholder={t('platformFilter.label')}
                ref={input}
                size='3'
                spellCheck={false}
                type='search'
                value={draft}
              >
                <TextField.Slot><Search20Regular aria-hidden /></TextField.Slot>
              </TextField.Root>
            </label>
            <Button
              aria-label={t('common.keyboard')}
              aria-pressed={picking}
              data-testid='esde-find-keyboard'
              icon={<Keyboard20Regular aria-hidden />}
              onClick={toggleKeyboard}
              title={t('common.keyboard')}
              variant={picking ? 'solid' : 'soft'}
            />
            <Button
              aria-pressed={favorite}
              data-testid='esde-find-favorites'
              icon={favorite ? <Heart20Filled aria-hidden /> : <Heart20Regular aria-hidden />}
              onClick={() => setFavorite(!favorite)}
              ref={favorites}
              variant={favorite ? 'soft' : 'outline'}
            >
              {t('esde.browse.favorites')}
            </Button>
          </div>
          {picking ? (
            <SearchKeyboard
              change={(text) => setDraft(text.slice(0, platformGameFilterMaxLength))}
              done={toggleKeyboard}
              grid={grid}
              text={draft}
            />
          ) : null}
          {!picking && pages > 1 ? (
            <div className='flex flex-wrap items-center gap-2'>
              <label className='flex flex-wrap items-center gap-2 font-medium'>
                {t('esde.browse.goToPage')}
                <TextField.Root
                  className='w-24'
                  data-testid='esde-find-page'
                  disabled={changed}
                  inputMode='numeric'
                  max={pages}
                  min={1}
                  onChange={(event) => setPage(event.currentTarget.value)}
                  onFocus={(event) => event.currentTarget.select()}
                  ref={pageInput}
                  required
                  size='3'
                  step={1}
                  type='number'
                  value={changed ? '1' : page}
                />
                / {pages}
              </label>
              <span aria-hidden className='ms-auto flex items-center gap-1 text-sm'>
                ← → ±1 · {hint('previousPage')} {hint('nextPage')} ±10
              </span>
            </div>
          ) : null}
          {!picking ? (
            <div className='grid grid-cols-2 items-end gap-3'>
              <Field className='min-w-0' label={t('esde.browse.initial')}>
                <Select data-testid='esde-find-initial' onChange={(_, { value }) => setInitial(value)} size='large' value={initial}>
                  <option value=''>{t('esde.browse.anyInitial')}</option>
                  {Array.from('ABCDEFGHIJKLMNOPQRSTUVWXYZ', (letter) => (
                    <option key={letter} value={letter}>{letter}</option>
                  ))}
                  <option value='#'># · {t('esde.browse.otherInitials')}</option>
                </Select>
              </Field>
              <Field className='min-w-0' label={t('common.sortBy')}>
                <Select data-testid='esde-find-sort' onChange={(_, { value }) => setSort(value)} size='large' value={sort}>
                  <option value='name'>{t('esde.browse.fileName')}</option>
                  <option value='title'>{t('esde.browse.gameTitle')}</option>
                  <option value='added'>{t('common.dateAdded')}</option>
                  <option value='released'>{t('common.released')}</option>
                </Select>
              </Field>
            </div>
          ) : null}
          {!picking && total > 1 ? (
            <div className='flex flex-wrap gap-2'>
              <Button className='flex-1' disabled={changed} onClick={() => jump(false)} variant='outline'>
                {hint('first')} {t('esde.browse.firstGame')}
              </Button>
              <Button className='flex-1' disabled={changed} onClick={() => jump(true)} variant='outline'>
                {hint('last')} {t('esde.browse.lastGame')}
              </Button>
            </div>
          ) : null}
          <div className='flex flex-wrap justify-end gap-2 border-t border-(--gray-5) pt-3'>
            <Button
              className='me-auto'
              data-testid='esde-find-clear'
              disabled={!filtered && !filter && !favorite && !initial}
              onClick={() => {
                if (filtered) game.search()
                close()
              }}
              variant='ghost'
            >
              {t('esde.browse.clear')}
            </Button>
            <Button onClick={back} variant='outline'>{t(picking ? 'common.back' : 'common.cancel')}</Button>
            {picking ? null : <Button data-testid='esde-find-apply' type='submit'>{t('esde.browse.apply')}</Button>}
          </div>
        </form>
      </Dialog.Content>
    </Dialog.Root>
  )
}
