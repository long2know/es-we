import type { Nostalgist } from 'nostalgist'
import type { useN64Touch } from '../hooks/use-n64-touch.ts'

const directions = {
  right: ['right'],
  'down-right': ['down', 'right'],
  down: ['down'],
  'down-left': ['down', 'left'],
  left: ['left'],
  'up-left': ['up', 'left'],
  up: ['up'],
  'up-right': ['up', 'right'],
} as const
const sectors = Object.values(directions)
const buttons = [
  'a', 'b', 'x', 'y', 'l', 'r', 'l2', 'r2', 'z', 'select', 'start',
  'c-up', 'c-down', 'c-left', 'c-right', 'fast-forward', 'rewind',
] as const

export type TouchLayout = 'dpad' | 'stick'
export type TouchControl = keyof typeof directions | (typeof buttons)[number]
type Input = (typeof sectors)[number][number] | (typeof buttons)[number]
const bindings = new Map<string, readonly Input[]>(Object.entries(directions))
for (const button of buttons) {
  bindings.set(button, [button])
}

interface Stick {
  id: number
  originX: number
  originY: number
  travel: number
  zone: HTMLElement
}

function placeStick(zone: HTMLElement, event: PointerEvent): Stick {
  const bounds = zone.getBoundingClientRect()
  const radius = Math.min(64, bounds.width / 2, bounds.height / 2)
  const { clientX, clientY, pointerId } = event
  // Clamp the artwork, not the input origin: touching an edge must still start at neutral.
  const left = Math.min(bounds.width - 2 * radius, Math.max(0, clientX - bounds.left - radius))
  const top = Math.min(bounds.height - 2 * radius, Math.max(0, clientY - bounds.top - radius))
  zone.style.setProperty('--stick-size', `${2 * radius}px`)
  zone.style.setProperty('--stick-left', `${left}px`)
  zone.style.setProperty('--stick-top', `${top}px`)
  zone.style.setProperty('--stick-offset', 'translate(0, 0)')
  return { id: pointerId, originX: clientX, originY: clientY, travel: Math.max(1, radius - 16), zone }
}

function moveStick({ originX, originY, travel, zone }: Stick, event: PointerEvent) {
  const dx = event.clientX - originX
  const dy = event.clientY - originY
  const distance = Math.hypot(dx, dy)
  const deadzone = Math.min(8, travel / 2)
  const scale = distance <= deadzone ? 0 : Math.min(1, (distance - deadzone) / (travel - deadzone)) / distance
  const x = dx * scale
  const y = dy * scale
  zone.style.setProperty('--stick-offset', `translate(${x * travel}px, ${y * travel}px)`)
  return { x, y }
}

export function bindTouchInput(
  root: HTMLElement,
  emulator: Nostalgist,
  n64: ReturnType<typeof useN64Touch> | undefined,
  showStick: (visible: boolean) => void,
) {
  const controller = new AbortController()
  const { signal } = controller
  const pointers = new Map<number, { target: HTMLElement; button: HTMLButtonElement | null }>()
  const commands = new Map<Input, number>()
  let pressed = new Set<Input>()
  let stick: Stick | undefined
  let direction: readonly Input[] | undefined

  function send(input: Input, down: boolean) {
    if (input === 'fast-forward' || input === 'rewind') {
      function repeat() {
        if (emulator.getStatus() === 'running') {
          emulator.sendCommand(input === 'rewind' ? 'REWIND' : 'FAST_FORWARD_HOLD')
          commands.set(input, requestAnimationFrame(repeat))
        }
      }
      if (down) {
        repeat()
      } else {
        const frame = commands.get(input)
        if (frame !== undefined) cancelAnimationFrame(frame)
        commands.delete(input)
      }
    } else if (n64) {
      if (input !== 'x' && input !== 'y' && input !== 'select' && input !== 'l2' && input !== 'r2') {
        n64.setButton(input, down)
      }
    } else if (emulator.getStatus() !== 'terminated') {
      if (down) emulator.pressDown(input)
      else emulator.pressUp(input)
    }
  }

  function syncButtons() {
    // A diagonal and another finger may hold the same direction independently.
    const next = new Set<Input>(direction)
    const targets = new Set<HTMLButtonElement>()
    for (const { button } of pointers.values()) {
      if (!button) continue
      targets.add(button)
      for (const input of bindings.get(button.dataset.control ?? '') ?? []) {
        next.add(input)
      }
    }
    for (const button of root.querySelectorAll<HTMLButtonElement>('button[data-control]')) {
      button.toggleAttribute('data-pressed', targets.has(button))
    }
    for (const input of pressed) {
      if (!next.has(input)) send(input, false)
    }
    for (const input of next) {
      if (!pressed.has(input)) send(input, true)
    }
    pressed = next
  }

  function buttonAt(target: Element | null) {
    const button = target?.closest<HTMLButtonElement>('button[data-control]')
    return button && root.contains(button) ? button : null
  }

  function start(event: PointerEvent) {
    if (event.button !== 0 || !(event.target instanceof Element) || emulator.getStatus() !== 'running') return
    const button = buttonAt(event.target)
    const zone = event.target.closest<HTMLElement>('.touch-stick-zone')
    const target = button ?? zone
    if (!target || (zone && stick)) return

    event.preventDefault()
    target.setPointerCapture(event.pointerId)
    pointers.set(event.pointerId, { target, button })
    if (zone) {
      stick = placeStick(zone, event)
      showStick(true)
    } else {
      syncButtons()
    }
  }

  function move(event: PointerEvent) {
    const pointer = pointers.get(event.pointerId)
    if (!pointer) return
    if (!event.buttons) {
      end(event)
    } else if (stick?.id === event.pointerId) {
      const { x, y } = moveStick(stick, event)
      if (n64) {
        n64.setStick(x, y)
      } else {
        const sector = Math.round(Math.atan2(y, x) * 4 / Math.PI)
        const next = x || y ? sectors[(sector + 8) % 8] : undefined
        if (direction !== next) {
          direction = next
          syncButtons()
        }
      }
    } else {
      const button = buttonAt(document.elementFromPoint(event.clientX, event.clientY))
      if (pointer.button !== button) {
        pointer.button = button
        syncButtons()
      }
    }
  }

  function end(event: PointerEvent) {
    if (!pointers.delete(event.pointerId)) return
    if (stick?.id === event.pointerId) {
      stick = undefined
      direction = undefined
      n64?.setStick(0, 0)
      showStick(false)
    }
    syncButtons()
  }

  function reset() {
    for (const [id, { target }] of pointers) {
      if (target.hasPointerCapture(id)) target.releasePointerCapture(id)
    }
    pointers.clear()
    stick = undefined
    direction = undefined
    showStick(false)
    syncButtons()
    n64?.reset()
  }

  root.addEventListener('pointerdown', start, { signal })
  root.addEventListener('pointermove', move, { signal })
  for (const type of ['pointerup', 'pointercancel', 'lostpointercapture'] as const) {
    root.addEventListener(type, end, { signal })
  }
  for (const type of ['blur', 'resize', 'orientationchange', 'pagehide']) {
    window.addEventListener(type, reset, { signal })
  }
  screen.orientation?.addEventListener('change', reset, { signal })
  document.addEventListener('visibilitychange', reset, { signal })
  return () => {
    controller.abort()
    reset()
  }
}
