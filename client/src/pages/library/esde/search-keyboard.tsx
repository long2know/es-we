import { Backspace20Regular, Checkmark20Regular, Dismiss20Regular, Spacebar20Regular } from '@fluentui/react-icons'
import { useEffect, type RefObject } from 'react'
import { useTranslation } from 'react-i18next'
import type { BrowseAction } from './use-esde-gamepad.ts'

interface SearchKeyboardProps {
  change: (text: string) => void
  done: () => void
  grid: RefObject<HTMLDivElement | null>
  text: string
}

const arrows: Record<string, BrowseAction> = {
  ArrowDown: 'down',
  ArrowLeft: 'left',
  ArrowRight: 'right',
  ArrowUp: 'up',
}

export function moveSearchKey(grid: HTMLDivElement, action: BrowseAction) {
  const keys = Array.from(grid.querySelectorAll('button'))
  const index = keys.findIndex((key) => key === document.activeElement)
  const columns = keys.findIndex((key) => key.offsetTop !== keys[0].offsetTop)
  const step = action === 'up' || action === 'left' ? -1 : 1
  const distance = action === 'up' || action === 'down' ? columns : 1
  keys.at(index < 0 ? 0 : (index + step * distance) % keys.length)?.focus()
}

export function SearchKeyboard({ change, done, grid, text }: Readonly<SearchKeyboardProps>) {
  const { t } = useTranslation()
  const keys = [
    ...Array.from('ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789', (letter) => ({
      id: letter, label: letter, content: letter, press: () => change(text + letter),
    })),
    { id: 'space', label: t('esde.search.space'), content: <Spacebar20Regular />, press: () => change(`${text} `) },
    {
      id: 'delete', label: t('esde.search.delete'), content: <Backspace20Regular />,
      press: () => change(Array.from(text).slice(0, -1).join('')),
    },
    { id: 'clear', label: t('esde.search.clear'), content: <Dismiss20Regular />, press: () => change('') },
    { id: 'done', label: t('common.done'), content: <Checkmark20Regular />, press: done },
  ]

  useEffect(() => {
    grid.current?.querySelector('button')?.focus()
  }, [grid])

  return (
    <div
      aria-label={t('common.keyboard')}
      className='esde-search-keys'
      data-testid='esde-search-keys'
      onKeyDown={(event) => {
        if (event.altKey || event.ctrlKey || event.metaKey || event.nativeEvent.isComposing || !arrows[event.key]) return
        event.preventDefault()
        event.stopPropagation()
        moveSearchKey(event.currentTarget, arrows[event.key])
      }}
      ref={grid}
      role='group'
    >
      {keys.map(({ content, id, label, press }, index) => (
        <button
          aria-label={label}
          data-key={id}
          data-testid='esde-search-key'
          key={id}
          onClick={press}
          tabIndex={index === 0 ? 0 : -1}
          title={label}
          type='button'
        >
          {content}
        </button>
      ))}
    </div>
  )
}
