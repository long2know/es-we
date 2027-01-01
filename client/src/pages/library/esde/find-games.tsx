import { Heart20Filled, Heart20Regular, Search20Regular } from '@fluentui/react-icons'
import { useEffect, useRef, useState, type ReactNode, type SubmitEvent } from 'react'
import { useTranslation } from 'react-i18next'
import type { RomsPagination } from '#@/api/models.ts'
import { platformMap, type PlatformName } from '#@/constants/platform.ts'
import { Button, Dialog, TextField } from '#@/ui/index.ts'
import { normalizePlatformGameFilter, platformGameFilterMaxLength } from '#@/utils/isomorphic/platform-game-filter.ts'
import type { GameInput } from './use-browse-input.ts'
import { useDialogGamepad } from './use-dialog-gamepad.ts'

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
  const [page, setPage] = useState(String(pagination.current))
  const pageInput = useRef<HTMLInputElement>(null)
  const form = useRef<HTMLFormElement>(null)
  const filter = normalizePlatformGameFilter(draft)
  const changed = filter !== game.filter || favorite !== game.favorite
  const { current, pages, total } = pagination

  // Fluent focuses the first control. A deferred autoFocus would steal the next gamepad move.
  useEffect(() => {
    if (field === 'page') pageInput.current?.focus()
  }, [field])

  function apply(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault()
    if (changed) game.search(filter, favorite)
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

  const dialogId = useDialogGamepad(true, close, (action) => {
    if (action === 'find' || (action === 'confirm' && document.activeElement instanceof HTMLInputElement)) {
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
    const horizontal = document.activeElement === pageInput.current && (action === 'left' || action === 'right')
    if (!step && !horizontal) return false
    changePage(step || (action === 'left' ? -1 : 1))
    return true
  })

  return (
    <Dialog.Root onOpenChange={(open) => { if (!open) close() }} open>
      <Dialog.Content
        className='esde-find-dialog'
        data-esde-dialog={dialogId}
        data-testid='esde-find-dialog'
        onKeyDown={(event) => {
          if (event.repeat && (event.key === 'Escape' || event.key === 'Enter')) event.preventDefault()
          if (changed || event.nativeEvent.isComposing || event.ctrlKey || event.metaKey || event.altKey) return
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
        <form className='grid gap-4' onSubmit={apply} ref={form}>
          <div className='flex flex-wrap items-end gap-3'>
            <label className='grid min-w-0 flex-[1_1_14rem] gap-1 font-medium'>
              {t('esde.browse.allPages')}
              <TextField.Root
                autoComplete='off'
                data-testid='esde-find-input'
                enterKeyHint='search'
                inputMode='search'
                maxLength={platformGameFilterMaxLength}
                onChange={(event) => setDraft(event.currentTarget.value)}
                placeholder={t('platformFilter.label')}
                size='3'
                spellCheck={false}
                type='search'
                value={draft}
              >
                <TextField.Slot><Search20Regular aria-hidden /></TextField.Slot>
              </TextField.Root>
            </label>
            <Button
              aria-pressed={favorite}
              data-testid='esde-find-favorites'
              icon={favorite ? <Heart20Filled aria-hidden /> : <Heart20Regular aria-hidden />}
              onClick={() => setFavorite(!favorite)}
              variant={favorite ? 'soft' : 'outline'}
            >
              {t('esde.browse.favorites')}
            </Button>
          </div>
          {pages > 1 ? (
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
          {total > 1 ? (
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
              disabled={!game.filter && !game.favorite && !changed}
              onClick={() => {
                if (game.filter || game.favorite) game.search()
                close()
              }}
              variant='ghost'
            >
              {t('esde.browse.clear')}
            </Button>
            <Button onClick={close} variant='outline'>{t('common.cancel')}</Button>
            <Button data-testid='esde-find-apply' type='submit'>{t('esde.browse.apply')}</Button>
          </div>
        </form>
      </Dialog.Content>
    </Dialog.Root>
  )
}
