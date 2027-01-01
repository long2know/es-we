import { attemptAsync } from 'es-toolkit'
import { useId } from 'react'
import { isDirection, useEsdeGamepad, type BrowseAction } from './use-esde-gamepad.ts'

const comboKeys: Partial<Record<BrowseAction, string>> = {
  back: 'Escape',
  confirm: 'Enter',
  down: 'ArrowDown',
  left: 'ArrowUp',
  right: 'ArrowDown',
  up: 'ArrowUp',
}

function changeOption(select: HTMLSelectElement, step: number) {
  const options = Array.from(select.options).filter((option) => !option.disabled)
  const current = options.findIndex((option) => option.selected)
  const next = options.at((current + step) % options.length)
  if (next && !next.selected) {
    next.selected = true
    select.dispatchEvent(new Event('change', { bubbles: true }))
  }
}

export function useDialogGamepad(open: boolean, onBack: () => void, onAction?: (action: BrowseAction) => boolean) {
  const id = useId()

  useEsdeGamepad(open, (action) => {
    const active = document.activeElement
    const selector = '[role="dialog"], [role="alertdialog"]'
    const dialog = active === document.body
      ? Array.from(document.querySelectorAll<HTMLElement>(selector)).at(-1)
      : active?.closest<HTMLElement>(selector)
    if (dialog?.dataset.esdeDialog !== id || active?.matches('input[inputmode="none"]')) {
      return
    }
    const key = comboKeys[action]
    if (key && active?.matches('[role="combobox"][aria-expanded="true"]')) {
      active.dispatchEvent(new KeyboardEvent('keydown', { bubbles: true, cancelable: true, code: key, key }))
      return
    }
    if (action === 'back') {
      onBack()
      return
    }
    if (onAction?.(action)) return
    if (action === 'confirm') {
      if (active instanceof HTMLVideoElement) {
        if (active.paused) {
          void attemptAsync(() => active.play())
        } else {
          active.pause()
        }
      } else if (active instanceof HTMLElement && active !== dialog && dialog.contains(active)) {
        active.click()
      }
      return
    }
    if (!isDirection(action)) return
    const step = action === 'up' || action === 'left' ? -1 : 1
    const horizontal = action === 'left' || action === 'right'
    if (horizontal && active instanceof HTMLSelectElement) {
      changeOption(active, step)
      return
    }
    // Left/right selects tabs. Down enters the active panel rather than cycling away from it.
    const tabList = horizontal && active?.closest('[role="tablist"]')
    const targets = tabList
      ? tabList.querySelectorAll<HTMLElement>('[role="tab"]')
      : dialog.querySelectorAll<HTMLElement>('button, a[href], input, select, textarea, video[controls], [role="tab"]')
    const controls = Array.from(targets).filter((element) =>
      !element.matches(':disabled, [aria-disabled="true"], input[inputmode="none"]') &&
      (tabList || !element.matches('[role="tab"][aria-selected="false"]')) &&
      element.getClientRects().length,
    )
    const index = controls.findIndex((element) => element === active)
    const next = index < 0 ? 0 : (index + step) % controls.length
    controls.at(next)?.focus()
  })

  return id
}
