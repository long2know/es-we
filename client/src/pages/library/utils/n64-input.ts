import type { Nostalgist } from 'nostalgist'

// rwebpad accepts 64 axes. Use secondary axis bindings for the touch buttons
// so they neither depend on physical button assignments nor fire pad hotkeys.
const buttonAxes = {
  a: 48,
  b: 49,
  z: 50,
  l: 51,
  r: 52,
  start: 53,
  up: 54,
  down: 55,
  left: 56,
  right: 57,
}
export type N64TouchButton = keyof typeof buttonAxes | 'c-up' | 'c-down' | 'c-left' | 'c-right'

export function n64InputBindings(options?: Record<string, string>) {
  const independent = options?.['mupen64plus-alt-map'] === 'True'
  return {
    input_player1_analog_dpad_mode: 0,
    input_player1_l_x_minus_axis: '-0',
    input_player1_l_x_plus_axis: '+0',
    input_player1_l_y_minus_axis: '-1',
    input_player1_l_y_plus_axis: '+1',
    input_player1_r_x_minus_axis: '-2',
    input_player1_r_x_plus_axis: '+2',
    input_player1_r_y_minus_axis: '-3',
    input_player1_r_y_plus_axis: '+3',
    input_player1_b_axis: `+${buttonAxes.a}`,
    input_player1_y_axis: `+${buttonAxes.b}`,
    input_player1_l2_axis: `+${buttonAxes.z}`,
    [independent ? 'input_player1_select_axis' : 'input_player1_l_axis']: `+${buttonAxes.l}`,
    [independent ? 'input_player1_r2_axis' : 'input_player1_r_axis']: `+${buttonAxes.r}`,
    input_player1_start_axis: `+${buttonAxes.start}`,
    input_player1_up_axis: `+${buttonAxes.up}`,
    input_player1_down_axis: `+${buttonAxes.down}`,
    input_player1_left_axis: `+${buttonAxes.left}`,
    input_player1_right_axis: `+${buttonAxes.right}`,
  }
}

// Emscripten only registers rwebpad's callbacks if sampling succeeds at
// startup. On HTTP phone origins the Gamepad API may be entirely absent.
export function enableN64PadStartup() {
  if (typeof navigator.getGamepads === 'function') {
    return
  }
  const original = Object.getOwnPropertyDescriptor(navigator, 'getGamepads')
  if (Reflect.defineProperty(navigator, 'getGamepads', { configurable: true, value: () => [] })) {
    return () => {
      if (original) {
        Reflect.defineProperty(navigator, 'getGamepads', original)
      } else {
        Reflect.deleteProperty(navigator, 'getGamepads')
      }
    }
  }
}

interface WebPadEvents {
  eventHandlers: { eventTypeString: string; eventListenerFunc: EventListener }[]
  lastGamepadState: readonly (Gamepad | null)[]
}

type WebPad = Pick<Gamepad, 'axes' | 'buttons' | 'connected' | 'id' | 'index' | 'mapping' | 'timestamp'> & {
  vibrationActuator?: Gamepad['vibrationActuator']
}

function connect(emulator: Nostalgist, axes: number[], reset: () => void) {
  const events: WebPadEvents = emulator.getEmulator().getEmscripten().JSEvents
  const connected = events.eventHandlers.find((handler) => handler.eventTypeString === 'gamepadconnected')
  const disconnected = events.eventHandlers.find((handler) => handler.eventTypeString === 'gamepaddisconnected')
  if (!connected || !disconnected) {
    return
  }
  const index = emulator.getEmulatorOptions().retroarchConfig.input_player1_joypad_index ?? 0
  const pad: WebPad = {
    axes,
    buttons: [],
    connected: true,
    id: 'ES-WE Touch',
    index,
    mapping: '',
    timestamp: performance.now(),
  }
  let hardware: WebPadEvents['lastGamepadState'] = navigator.getGamepads?.() ?? []
  let virtual = !hardware[index]?.connected

  function sample() {
    const physical = hardware[index]
    if (physical?.connected && !axes.some(Boolean)) {
      return hardware
    }
    const pads: (WebPad | null)[] = hardware.slice()
    if (physical?.connected) {
      const combined = axes.slice()
      for (const [i, value] of physical.axes.entries()) {
        if ((i < 2 && (axes[0] || axes[1])) || (i >= 2 && i < 4 && (axes[2] || axes[3]))) {
          continue
        }
        combined[i] ||= value
      }
      pads[index] = {
        ...pad,
        axes: combined,
        buttons: physical.buttons,
        id: physical.id,
        mapping: physical.mapping,
        timestamp: physical.timestamp,
        vibrationActuator: physical.vibrationActuator,
      }
    } else {
      pads[index] = pad
    }
    return pads
  }

  // Emscripten 3.1.74 samples into this instance-local property before
  // rwebpad reads each live port. Never publish a virtual pad to the page.
  let current = sample()
  Object.defineProperty(events, 'lastGamepadState', {
    configurable: true,
    get: () => current,
    set(pads: WebPadEvents['lastGamepadState']) {
      hardware = pads
      current = sample()
    },
  })
  if (virtual) {
    connected.eventListenerFunc(Object.assign(new Event('gamepadconnected'), { gamepad: pad }))
  }

  function hotplug(event: GamepadEvent) {
    if (event.gamepad.index === index) {
      virtual = false
      reset()
    }
  }

  // Release our slot before the native event reaches RetroArch or the UI.
  const controller = new AbortController()
  const options = { capture: true, signal: controller.signal }
  globalThis.addEventListener('gamepadconnected', hotplug, options)
  globalThis.addEventListener('gamepaddisconnected', hotplug, options)
  return () => {
    controller.abort()
    Object.defineProperty(events, 'lastGamepadState', { configurable: true, value: hardware, writable: true })
    if (virtual && emulator.getStatus() !== 'terminated') {
      const event = Object.assign(new Event('gamepaddisconnected'), { gamepad: { ...pad, connected: false } })
      disconnected.eventListenerFunc(event)
    }
  }
}

function axis(value: number) {
  return Number.isFinite(value) ? Math.max(-1, Math.min(1, value)) : 0
}

export function createN64Touch(emulator?: Nostalgist) {
  const axes = Array<number>(64).fill(0)
  const held = new Set<string>()
  let disconnect: (() => void) | undefined

  function reset() {
    axes.fill(0)
    held.clear()
    disconnect?.()
    disconnect = undefined
  }

  function sync() {
    if (emulator?.getStatus() !== 'running') {
      reset()
    } else if (axes[0] || axes[1] || held.size) {
      disconnect ??= connect(emulator, axes, reset)
    }
  }

  function setStick(x: number, y: number) {
    axes[0] = axis(x)
    axes[1] = axis(y)
    sync()
  }

  function setButton(name: N64TouchButton, pressed: boolean) {
    if (pressed) {
      held.add(name)
    } else {
      held.delete(name)
    }
    axes[2] = Number(held.has('c-right')) - Number(held.has('c-left'))
    axes[3] = Number(held.has('c-down')) - Number(held.has('c-up'))
    for (const [button, index] of Object.entries(buttonAxes)) {
      axes[index] = Number(held.has(button))
    }
    sync()
  }

  return { reset, setButton, setStick }
}
