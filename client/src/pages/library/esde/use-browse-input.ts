import { useEffectEvent, useLayoutEffect, useRef } from 'react'
import { useLocation, useNavigate, useNavigation } from 'react-router'
import type { RomsPagination } from '#@/api/models.ts'
import { routes } from '#@/pages/routes.ts'
import { useEmulatorLaunched, useSettingsDialogOpen, useSpatialNavigationPaused } from '../atoms.ts'
import { useInputMapping } from '../hooks/use-input-mapping.ts'
import { getKeyNameFromCode } from '../utils/keyboard.ts'
import { gameViews, useBrowseMode, type GameView } from './browse-state.ts'
import { cancelGameLaunch, getOpeningGame } from './game-launch.ts'
import { useEsdeGamepad, type BrowseAction } from './use-esde-gamepad.ts'

const keys: Record<string, BrowseAction> = {
  ArrowDown: 'down',
  ArrowLeft: 'left',
  ArrowRight: 'right',
  ArrowUp: 'up',
  Backspace: 'back',
  End: 'last',
  Enter: 'confirm',
  Escape: 'back',
  Home: 'first',
  PageDown: 'nextPage',
  PageUp: 'previousPage',
  ' ': 'confirm',
  m: 'menu',
  v: 'view',
}

function hasOverlay() {
  return document.querySelector('dialog[open], [role="dialog"], [role="alertdialog"], [role="menu"], [role="listbox"]')
}

function revealChoice(element: HTMLElement, carousel: boolean) {
  const alignment = carousel ? 'center' : 'nearest'
  element.scrollIntoView({ block: alignment, inline: alignment })
}

function showChoice(element: HTMLElement | null | undefined, carousel: boolean) {
  if (element) {
    element.focus({ preventScroll: true })
    revealChoice(element, carousel)
  }
}

export interface GameInput {
  activate: (romId: string) => void
  restore?: { left: number; top: number }
}

export function useBrowseInput(view: GameView | 'system', selection?: string, pagination?: RomsPagination, game?: GameInput) {
  const root = useRef<HTMLElement>(null)
  const { switchTo } = useBrowseMode()
  const { keyboard, confirmKey, cancelKey } = useInputMapping()
  const location = useLocation()
  const navigate = useNavigate()
  const navigation = useNavigation()
  const opening = game && getOpeningGame(navigation.location?.state?.esdePlay)
  const [launched] = useEmulatorLaunched()
  const [paused] = useSpatialNavigationPaused()
  const [settingsOpen] = useSettingsDialogOpen()
  const carousel = view === 'system'
  const blocked = launched || paused || settingsOpen || navigation.state !== 'idle'

  function selected() {
    return root.current?.querySelector<HTMLAnchorElement>('.esde-choice[aria-current="true"]')
  }

  useLayoutEffect(() => {
    const choice = selected()
    const restore = game?.restore
    if (!hasOverlay()) {
      if (choice?.parentElement && restore) {
        choice.focus({ preventScroll: true })
        choice.parentElement.scrollTo({ left: restore.left, top: restore.top, behavior: 'instant' })
      } else if (choice) {
        showChoice(choice, carousel)
      } else {
        root.current?.querySelector<HTMLButtonElement>('.esde-exit button')?.focus({ preventScroll: true })
      }
    }
    if (!choice?.parentElement) {
      return
    }
    // Rotation, theme changes and grid reflow can move the focused item outside the viewport.
    // Scroll the choice back into view without reclaiming focus from a dialog or toolbar.
    let restoring = Boolean(restore)
    const observer = new ResizeObserver(() => {
      if (!restoring) revealChoice(choice, carousel)
      restoring = false
    })
    observer.observe(choice.parentElement)
    observer.observe(choice)
    return () => observer.disconnect()
  }, [carousel, location.key, selection, view])

  function back() {
    if (opening) {
      // Before the ROM loader commits we are still on the list's history entry.
      cancelGameLaunch()
      void navigate(location, { preventScrollReset: true, replace: true, state: location.state })
    } else if (carousel) {
      switchTo('classic')
    } else {
      void navigate(routes.libraryHome)
    }
  }

  function changeView() {
    if (view !== 'system') {
      switchTo(gameViews[(gameViews.indexOf(view) + 1) % gameViews.length])
    }
  }

  function changePage(step: number) {
    if (!pagination || blocked) {
      return false
    }
    const page = pagination.current + step
    if (page < 1 || page > pagination.pages) {
      return false
    }
    const params = new URLSearchParams(location.search)
    params.set('page', String(page))
    void navigate({ search: params.toString() }, { preventScrollReset: true, state: { esdeFromEnd: step < 0 } })
    return true
  }

  function move(action: BrowseAction) {
    const items = Array.from(root.current?.querySelectorAll<HTMLElement>('.esde-choice') ?? [])
    // Focus is synchronous; another input can arrive before React commits aria-current.
    const focused = items.findIndex((item) => item === document.activeElement)
    const current = focused >= 0 ? focused : items.findIndex((item) => item.ariaCurrent === 'true')
    if (current < 0 || blocked) {
      return
    }
    const step = action === 'left' || action === 'up' ? -1 : 1
    let next = current + step
    if (action === 'first' || action === 'last') {
      next = action === 'first' ? 0 : items.length - 1
    } else if (view === 'grid' && (action === 'up' || action === 'down')) {
      // Follow the actual grid, including responsive and imported theme column sizes.
      const columns = items.findIndex((item) => item.offsetTop !== items[0].offsetTop)
      if (columns > 0) {
        next = current + step * columns
        if (next >= items.length && current - (current % columns) + columns < items.length) {
          next = items.length - 1
        }
      }
    }
    if ((next < 0 || next >= items.length) && changePage(step)) {
      return
    }
    showChoice(items.at(next % items.length), carousel)
  }

  function handle(action: BrowseAction, repeat = false) {
    const active = document.activeElement
    if (
      blocked ||
      hasOverlay() ||
      (active instanceof HTMLElement && active.isContentEditable) ||
      active?.closest('input, textarea, select, [role="textbox"]') ||
      (active !== document.body && !root.current?.contains(active))
    ) {
      return false
    }
    if (repeat && ['back', 'confirm', 'view', 'menu'].includes(action)) {
      return true
    }
    const menu = root.current?.querySelector('.esde-actions')
    const inMenu = menu?.contains(active)
    if (action === 'confirm') {
      const target = active instanceof HTMLElement && active.matches('a, button') ? active : selected()
      if (game && target?.dataset.romId) {
        game.activate(target.dataset.romId)
      } else {
        target?.click()
      }
    } else if (action === 'back') {
      if (inMenu && selected()) {
        showChoice(selected(), carousel)
      } else {
        back()
      }
    } else if (action === 'view') {
      changeView()
    } else if (action === 'previousPage' || action === 'nextPage') {
      changePage(action === 'previousPage' ? -1 : 1)
    } else if (action === 'menu' || inMenu) {
      const controls = Array.from(menu?.querySelectorAll<HTMLElement>('button:enabled, a[href]') ?? [])
      const current = controls.findIndex((control) => control === active)
      const step = action === 'left' || action === 'up' ? -1 : 1
      if (action === 'menu' && inMenu && selected()) {
        showChoice(selected(), carousel)
      } else {
        controls.at(current < 0 ? 0 : (current + step) % controls.length)?.focus()
      }
    } else {
      move(action)
    }
    return true
  }

  useEsdeGamepad(!blocked, handle)

  const handleKey = useEffectEvent((event: KeyboardEvent) => {
    if (event.defaultPrevented || event.isComposing || event.metaKey || event.altKey || event.ctrlKey) {
      return
    }
    const mapped: Record<string, BrowseAction> = {
      [keyboard.input_player1_down]: 'down',
      [keyboard.input_player1_left]: 'left',
      [keyboard.input_player1_right]: 'right',
      [keyboard.input_player1_up]: 'up',
      [cancelKey ?? '']: 'back',
      [confirmKey ?? '']: 'confirm',
    } as const
    const name = getKeyNameFromCode(event.code)
    const action = keys[event.key] ?? keys[event.key.toLowerCase()] ?? (name && mapped[name])
    if (action && handle(action, event.repeat)) {
      event.preventDefault()
    }
  })

  useLayoutEffect(() => {
    const controller = new AbortController()
    document.addEventListener('keydown', handleKey, { signal: controller.signal })
    return () => controller.abort()
  }, [])

  return { back, cancelKey, changePage, changeView, move, opening, root }
}
