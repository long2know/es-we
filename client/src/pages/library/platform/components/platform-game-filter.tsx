import { IconButton, TextField } from '#@/ui/index.ts'
import { clsx } from 'clsx'
import { useEffect, useEffectEvent, useId, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { NavigationType, useLoaderData, useLocation, useNavigate, useNavigation, useNavigationType } from 'react-router'
import type { loader } from '#@/pages/routes/library-platform.tsx'
import {
  normalizePlatformGameFilter,
  platformGameFilterMaxLength,
  platformGameFilterParam,
} from '#@/utils/isomorphic/platform-game-filter.ts'
import { useIsApple } from '../../hooks/use-is-apple.ts'
import { PlatformGameOptions, type PlatformOption } from './platform-game-options.tsx'

function getFilter(search: string) {
  return normalizePlatformGameFilter(new URLSearchParams(search).get(platformGameFilterParam))
}

export function PlatformGameFilter() {
  const { t } = useTranslation()
  const { favorite, gameFilter, gameInitial, gameSort } = useLoaderData<typeof loader>()
  const isApple = useIsApple()
  const input = useRef<HTMLInputElement>(null)
  const timer = useRef<ReturnType<typeof setTimeout>>(undefined)
  const editId = useId()
  const location = useLocation()
  const navigation = useNavigation()
  const navigationType = useNavigationType()
  const navigate = useNavigate()
  const [draft, setDraft] = useState(gameFilter)
  const [composing, setComposing] = useState(false)
  const [previousLocation, setPreviousLocation] = useState(location)
  const pending = navigation.location?.state?.platformGameFilter === editId ? navigation.location : undefined
  const target = pending ?? location
  const search = new URLSearchParams(target.search)

  if (previousLocation.key !== location.key) {
    setPreviousLocation(location)
    // Restore history entries without overwriting newer typing when a filter request finishes.
    if (
      navigationType === NavigationType.Pop ||
      (location.state?.platformGameFilter !== editId && getFilter(previousLocation.search) !== gameFilter)
    ) {
      setDraft(gameFilter)
    }
  }

  async function applyFilter(value: string, option?: { name: PlatformOption; value: string }) {
    // Compose rapid changes on this shelf, but never supersede navigation away from it.
    if (navigation.location && !pending) return
    const filter = normalizePlatformGameFilter(value)
    const params = new URLSearchParams(search)
    if (filter !== getFilter(target.search)) {
      if (filter) params.set(platformGameFilterParam, filter)
      else params.delete(platformGameFilterParam)
    } else if (!option) {
      return
    }
    if (option) {
      if (option.value) params.set(option.name, option.value)
      else params.delete(option.name)
    }
    params.delete('page')
    await navigate(
      { hash: target.hash, search: params.toString() },
      { preventScrollReset: true, replace: !option, state: { platformGameFilter: editId } },
    )
  }

  function changeOption(name: PlatformOption, value: string) {
    clearTimeout(timer.current)
    void applyFilter(composing ? gameFilter : draft, { name, value })
  }

  const applyDebouncedFilter = useEffectEvent(applyFilter)
  useEffect(() => {
    if (!composing && navigation.state === 'idle' && normalizePlatformGameFilter(draft) !== gameFilter) {
      const timeout = setTimeout(async () => {
        await applyDebouncedFilter(draft)
      }, 250)
      timer.current = timeout
      return () => clearTimeout(timeout)
    }
  }, [composing, draft, gameFilter, navigation.state])

  async function clearFilter() {
    clearTimeout(timer.current)
    input.current?.focus()
    setDraft('')
    await applyFilter('')
  }

  const handleKeyDown = useEffectEvent(async (event: KeyboardEvent) => {
    const isComposing = composing || event.isComposing
    if (!isComposing && (isApple ? event.metaKey : event.ctrlKey) && event.key.toLowerCase() === 'k') {
      return
    }
    event.stopPropagation()
    if (event.key === 'Escape' && !isComposing) {
      event.preventDefault()
      await clearFilter()
    }
  })

  useEffect(() => {
    // React delegates events to the document, where spatial and global navigation also listen.
    const abortController = new AbortController()
    input.current?.addEventListener('keydown', handleKeyDown, { signal: abortController.signal })
    return () => abortController.abort()
  }, [])

  const label = t('platformFilter.label')

  return (
    <div
      className={clsx(
        'grid grid-cols-[minmax(0,1fr)_auto_auto] items-end gap-2 lg:flex lg:flex-wrap lg:px-4',
        'min-[34rem]:grid-cols-[minmax(0,1.2fr)_minmax(0,1fr)_minmax(0,1.2fr)_auto_auto]',
      )}
    >
      <label className='sr-only' htmlFor='platform-game-search'>
        {label}
      </label>
      <TextField.Root
        autoComplete='off'
        className='col-span-full w-full max-sm:landscape:px-2! min-[34rem]:col-span-1 lg:max-w-72 lg:flex-[1_1_12rem]'
        data-1p-ignore='true'
        data-form-type='other'
        data-lpignore='true'
        id='platform-game-search'
        inputMode='search'
        maxLength={platformGameFilterMaxLength}
        name='platform-game-search'
        onChange={(event) => {
          clearTimeout(timer.current)
          setDraft(event.currentTarget.value)
        }}
        onCompositionEnd={(event) => {
          setDraft(event.currentTarget.value)
          setComposing(false)
        }}
        onCompositionStart={() => {
          clearTimeout(timer.current)
          setComposing(true)
        }}
        placeholder={label}
        ref={input}
        size='3'
        spellCheck={false}
        type='search'
        value={draft}
      >
        <TextField.Slot className='max-sm:landscape:hidden!'>
          <span aria-hidden className='icon-[mdi--magnify] size-4' />
        </TextField.Slot>
        {draft ? (
          <TextField.Slot>
            <IconButton
              aria-label={t('platformFilter.clear')}
              className='max-lg:size-9!'
              data-sn-enabled
              onClick={clearFilter}
              size='1'
              type='button'
              variant='ghost'
            >
              <span aria-hidden className='icon-[mdi--close] size-4' />
            </IconButton>
          </TextField.Slot>
        ) : null}
      </TextField.Root>
      <PlatformGameOptions
        change={changeOption}
        descending={search.get('direction') === 'desc'}
        favorite={pending ? search.get('favorite') === '1' : Boolean(favorite)}
        initial={pending ? (search.get('initial') ?? '').toUpperCase() : gameInitial}
        sort={pending ? search.get('sort') || 'name' : gameSort}
      />
    </div>
  )
}
