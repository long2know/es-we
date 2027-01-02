import { useEffectEvent, useLayoutEffect, useRef, useState } from 'react'
import { useLocation, useNavigate, useNavigation } from 'react-router'
import type { RomsPagination } from '#@/api/models.ts'
import { routes } from '#@/pages/routes.ts'
import { useEmulatorLaunched, useSettingsDialogOpen, useSpatialNavigationPaused } from '../atoms.ts'
import { getKeyNameFromCode } from '../utils/keyboard.ts'
import { gameViews, useBrowseMode, type GameView } from './browse-state.ts'
import { cancelGameLaunch, getOpeningGame, type SearchPosition, useLaunchControls } from './game-launch.ts'
import { isDirection, useEsdeGamepad, type BrowseAction } from './use-esde-gamepad.ts'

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
  '/': 'find',
}

function hasOverlay() {
  return document.querySelector('dialog[open], [role="dialog"], [role="alertdialog"], [role="menu"], [role="listbox"]')
}

function revealChoice(element: HTMLElement, carousel: boolean) {
  const alignment = carousel ? 'center' : 'nearest'
  const row = element.closest('.esde-row') ?? element
  row.scrollIntoView({ block: alignment, inline: alignment })
}

function showChoice(element: HTMLElement | null | undefined, carousel: boolean) {
  if (element) {
    element.focus({ preventScroll: true })
    revealChoice(element, carousel)
  }
}

export interface GameFilters {
  favorite: boolean
  filter: string
  initial: string
  sort: string
}

export interface GameInput extends GameFilters {
  activate: (romId: string) => void
  goToPage: (page: number, fromEnd?: boolean) => void
  inspect: (romId: string) => void
  inspecting: boolean
  restore?: { left: number; top: number }
  search: (filters?: GameFilters) => void
}

export function useBrowseInput(
  view: GameView | 'system',
  selection?: string,
  pagination?: RomsPagination,
  game?: GameInput,
  searchReturn?: SearchPosition,
) {
  const root = useRef<HTMLElement>(null)
  const { switchTo } = useBrowseMode()
  const [find, setFind] = useState<'filter' | 'page' | SearchPosition | undefined>(searchReturn)
  const detailsScroll = useRef<GameInput['restore']>(undefined)
  const location = useLocation()
  const navigate = useNavigate()
  const navigation = useNavigation()
  const opening = getOpeningGame(navigation.location?.state?.esdePlay)
  const [launched] = useEmulatorLaunched()
  const [paused] = useSpatialNavigationPaused()
  const [settingsOpen] = useSettingsDialogOpen()
  const carousel = view === 'system'
  const inspecting = game?.inspecting
  const blocked = launched || paused || settingsOpen || inspecting || Boolean(find) || navigation.state !== 'idle'

  function selected() {
    return root.current?.querySelector<HTMLAnchorElement>('.esde-choice[aria-current="true"]')
  }

  function recovery() {
    return root.current?.querySelector<HTMLButtonElement>('.esde-empty button')
      ?? root.current?.querySelector<HTMLButtonElement>('.esde-find, .esde-exit button')
  }

  useLayoutEffect(() => {
    if (find) return
    const choice = selected()
    const scroller = choice?.closest<HTMLElement>('.esde-list, .esde-rail')
    if (inspecting && scroller) {
      detailsScroll.current = { left: scroller.scrollLeft, top: scroller.scrollTop }
      return
    }
    const restore = game?.restore ?? detailsScroll.current
    detailsScroll.current = undefined
    if (!hasOverlay()) {
      if (choice && scroller && restore) {
        choice.focus({ preventScroll: true })
        scroller.scrollTo({ left: restore.left, top: restore.top, behavior: 'instant' })
      } else if (choice) {
        showChoice(choice, carousel)
      } else {
        recovery()?.focus({ preventScroll: true })
      }
    }
    if (!choice || !scroller) {
      return
    }
    // Rotation, theme changes and grid reflow can move the focused item outside the viewport.
    // Scroll the choice back into view without reclaiming focus from a dialog or toolbar.
    let restoring = Boolean(restore)
    const observer = new ResizeObserver(() => {
      if (!restoring) revealChoice(choice, carousel)
      restoring = false
    })
    observer.observe(scroller)
    observer.observe(choice)
    return () => observer.disconnect()
  }, [carousel, find, inspecting, location.key, selection, view])

  function back() {
    if (opening) {
      // Before the ROM loader commits we are still on the list's history entry.
      cancelGameLaunch()
      void navigate(location, { preventScrollReset: true, replace: true, state: location.state })
    } else if (carousel) {
      switchTo('classic')
    } else if (!selection && game && (game.filter || game.favorite || game.initial)) {
      game.search()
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
    if (!pagination || !game || blocked) {
      return false
    }
    const page = pagination.current + step
    if (page < 1 || page > pagination.pages) {
      return false
    }
    game.goToPage(page, step < 0)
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
      if (game && pagination) {
        const page = action === 'first' ? 1 : pagination.pages
        if (page !== pagination.current) {
          game.goToPage(page, action === 'last')
          return
        }
      }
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
    if (next < 0 || next >= items.length) {
      if (changePage(step)) return
      if (game && pagination && pagination.pages > 1) {
        game.goToPage(step < 0 ? pagination.pages : 1, step < 0)
        return
      }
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
    if (repeat && !isDirection(action)) {
      return true
    }
    const menu = root.current?.querySelector('.esde-actions')
    const inMenu = menu?.contains(active)
    if (action === 'confirm') {
      const target = active instanceof HTMLElement && active.matches('a, button') ? active : selected() ?? recovery()
      if (game && target instanceof HTMLAnchorElement && target.dataset.romId) {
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
    } else if (action === 'find') {
      setFind('filter')
    } else if (action === 'details') {
      const id = (active instanceof HTMLElement ? active.dataset.romId : undefined) ?? selection
      if (game && id) game.inspect(id)
    } else if (action === 'view') {
      changeView()
    } else if (action === 'previousPage' || action === 'nextPage') {
      changePage(action === 'previousPage' ? -1 : 1)
    } else if (action === 'first' || action === 'last') {
      move(action)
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

  const { buttons, input } = useEsdeGamepad(!blocked, handle)
  useLaunchControls(buttons, input)
  const { cancelKey, confirmButtonStyle, confirmKey, keyboard } = input

  const handleKey = useEffectEvent((event: KeyboardEvent) => {
    if (event.defaultPrevented || event.isComposing || event.metaKey || event.altKey || event.ctrlKey) {
      return
    }
    const mapped: Record<string, BrowseAction> = {
      i: 'details',
      m: 'menu',
      v: 'view',
      [keyboard.input_player1_l1]: 'previousPage',
      [keyboard.input_player1_r1]: 'nextPage',
      [keyboard.input_player1_l2]: 'first',
      [keyboard.input_player1_r2]: 'last',
      [keyboard.input_player1_select]: 'find',
      [keyboard.input_player1_start]: 'menu',
      [keyboard.input_player1_x]: 'details',
      [keyboard.input_player1_y]: 'view',
      [keyboard.input_player1_down]: 'down',
      [keyboard.input_player1_left]: 'left',
      [keyboard.input_player1_right]: 'right',
      [keyboard.input_player1_up]: 'up',
      [cancelKey ?? '']: 'back',
      [confirmKey ?? '']: 'confirm',
    } as const
    const name = getKeyNameFromCode(event.code)
    const action = keys[event.key] ?? mapped[name ?? event.key.toLowerCase()]
    if (action && handle(action, event.repeat)) {
      event.preventDefault()
    }
  })

  useLayoutEffect(() => {
    const controller = new AbortController()
    document.addEventListener('keydown', handleKey, { signal: controller.signal })
    return () => controller.abort()
  }, [])

  return { back, buttons, cancelKey, changePage, changeView, confirmButtonStyle, find, move, opening, root, setFind }
}
