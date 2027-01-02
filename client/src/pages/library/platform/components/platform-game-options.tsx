import { Field, Select } from '@fluentui/react-components'
import { Dismiss20Regular, Heart20Filled, Heart20Regular } from '@fluentui/react-icons'
import { useRef, type KeyboardEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { Button, IconButton } from '#@/ui/index.ts'

export type PlatformOption = 'initial' | 'sort' | 'direction' | 'favorite'

interface PlatformGameOptionsProps {
  change: (name: PlatformOption, value: string) => void
  descending: boolean
  favorite: boolean
  initial: string
  sort: string
}

function handleSelectKey(event: KeyboardEvent<HTMLSelectElement>) {
  if (!event.ctrlKey && !event.metaKey) event.stopPropagation()
}

export function PlatformGameOptions({ change, descending, favorite, initial, sort }: Readonly<PlatformGameOptionsProps>) {
  const { t } = useTranslation()
  const letters = useRef<HTMLSelectElement>(null)
  const direction = t(descending ? 'common.descending' : 'common.ascending')
  const directionLabel = `${t('common.sortDirection')} · ${direction}`
  const select = { className: 'max-lg:min-w-0 max-lg:ps-2! max-lg:pe-9!' }
  const label = { className: 'max-lg:landscape:sr-only!' }

  return (
    <>
      <div className='col-span-full flex items-end gap-1.5 max-lg:min-w-0 min-[34rem]:col-span-1'>
        <Field className='grow max-lg:min-w-0 max-lg:grid-cols-1' label={{ ...label, children: t('esde.browse.initial') }}>
          <Select
            data-sn-default={!initial || undefined}
            data-sn-enabled
            data-testid='classic-initial'
            onChange={(_, { value }) => change('initial', value)}
            onKeyDown={handleSelectKey}
            ref={letters}
            select={select}
            size='large'
            value={initial}
          >
            <option value=''>{t('esde.browse.anyInitial')}</option>
            {Array.from('ABCDEFGHIJKLMNOPQRSTUVWXYZ', (letter) => (
              <option key={letter} value={letter}>{letter}</option>
            ))}
            <option value='#'># · {t('esde.browse.otherInitials')}</option>
          </Select>
        </Field>
        {initial ? (
          <IconButton
            className='max-lg:size-10! max-lg:shrink-0!'
            data-sn-default
            data-sn-enabled
            data-testid='classic-clear-initial'
            onClick={() => {
              letters.current?.focus()
              change('initial', '')
            }}
            size='3'
            title={t('esde.browse.anyInitial')}
            variant='soft'
          >
            <Dismiss20Regular aria-hidden />
          </IconButton>
        ) : null}
      </div>
      <Field className='max-lg:min-w-0 max-lg:grid-cols-1' label={{ ...label, children: t('common.sortBy') }}>
        <Select
          data-sn-enabled
          data-testid='classic-sort'
          onChange={(_, { value }) => change('sort', value)}
          onKeyDown={handleSelectKey}
          select={select}
          size='large'
          value={sort}
        >
          <option value='name'>{t('esde.browse.fileName')}</option>
          <option value='title'>{t('esde.browse.gameTitle')}</option>
          <option value='added'>{t('common.dateAdded')}</option>
          <option value='released'>{t('common.released')}</option>
        </Select>
      </Field>
      <Button
        aria-label={directionLabel}
        className='max-lg:size-10! max-lg:p-0!'
        data-sn-enabled
        data-testid='classic-direction'
        onClick={() => change('direction', descending ? 'asc' : 'desc')}
        size='3'
        title={directionLabel}
        variant='soft'
      >
        <span aria-hidden className={descending ? 'icon-[mdi--sort-descending]' : 'icon-[mdi--sort-ascending]'} />
        <span className='hidden lg:inline'>{direction}</span>
      </Button>
      <Button
        aria-label={t('nav.favorites')}
        aria-pressed={favorite}
        className='max-lg:size-10! max-lg:p-0!'
        data-sn-enabled
        data-testid='classic-favorites'
        icon={favorite ? <Heart20Filled aria-hidden /> : <Heart20Regular aria-hidden />}
        onClick={() => change('favorite', favorite ? '' : '1')}
        size='3'
        title={t('nav.favorites')}
        variant={favorite ? 'solid' : 'soft'}
      >
        <span className='hidden lg:inline'>{t('nav.favorites')}</span>
      </Button>
    </>
  )
}
