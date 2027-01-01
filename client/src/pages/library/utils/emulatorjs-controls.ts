import { delay } from 'es-toolkit'
import type { Nostalgist } from 'nostalgist'
import { isCoreName, supportsSaveStates } from '#@/constants/core.ts'
import { getKeyNameFromCode } from './keyboard.ts'

type Options = Parameters<typeof Nostalgist.prepare>[0]
const buttons = ['b', 'y', 'select', 'start', 'up', 'down', 'left', 'right', 'a', 'x', 'l', 'r', 'l2', 'r2', 'l3', 'r3']

function getHooks(emulator: Nostalgist) {
  const module = emulator.getEmscriptenModule()
  if (!('cwrap' in module) || typeof module.cwrap !== 'function') {
    throw new Error('EmulatorJS controls are unavailable')
  }
  return {
    fastForward: module.cwrap('toggle_fastforward', null, ['number']),
    frame: module.cwrap('get_current_frame_count', 'number', []),
    input: module.cwrap('simulate_input', null, ['number', 'number', 'number']),
    keyboard: module.cwrap('ejs_set_keyboard_enabled', null, ['number']),
    load: module.cwrap('load_state', 'number', ['string', 'number']),
    reset: module.cwrap('system_restart', null, []),
    run: module.cwrap('toggleMainLoop', null, ['number']),
    save: module.cwrap('save_state_info', 'string', []),
    screenshot: module.cwrap('cmd_take_screenshot', null, []),
  }
}

type Hooks = ReturnType<typeof getHooks>

// The EJS input driver listens to canvas mouse/touch events, but does not poll
// Gamepad devices. Combine independent input sources before updating its pad.
function installInput(emulator: Nostalgist, hooks: Hooks, signal: AbortSignal) {
  const canvas = emulator.getCanvas()
  const core = emulator.getEmulator()
  const { retroarchConfig: config, core: { name } } = emulator.getEmulatorOptions()
  const keys = new Map<string, number>()
  const hardware = buttons.map((button, index) => {
    const binding = `input_player1_${button === 'l' || button === 'r' ? `${button}1` : button}`
    const key = config[binding]
    if (key) keys.set(key, index)
    return Number(config[`${binding}_btn`])
  })
  const keyboard = new Set<number>()
  const touch = new Set<number>()
  const active = new Int16Array(24)
  let frame: number
  let fastForward: ReturnType<typeof setTimeout> | undefined

  function input(index: number, value: number) {
    if (active[index] === value) return
    active[index] = value
    hooks.input(0, index, value)
  }

  function sync() {
    if (signal.aborted || emulator.getStatus() !== 'running') return
    const pad = document.hasFocus() ? navigator.getGamepads?.()[config.input_player1_joypad_index ?? 0] : null
    const x = pad?.axes[0] ?? 0
    const y = pad?.axes[1] ?? 0
    for (const [index, button] of hardware.entries()) {
      const stick = (index === 4 && y < -0.5) || (index === 5 && y > 0.5) ||
        (index === 6 && x < -0.5) || (index === 7 && x > 0.5)
      input(index, Number(stick || keyboard.has(index) || touch.has(index) || Boolean(pad?.buttons[button]?.pressed)))
    }
    if (name === 'desmume2015') {
      // EJS indexes 20..23 are the positive and negative halves of the right stick.
      for (const axis of [2, 3]) {
        const value = Math.round((pad?.axes[axis] ?? 0) * 0x7fff)
        input(16 + axis * 2, Math.max(value, 0))
        input(17 + axis * 2, Math.max(-value, 0))
      }
    }
  }

  function poll() {
    sync()
    frame = requestAnimationFrame(poll)
  }

  function key(event: KeyboardEvent) {
    const index = keys.get(getKeyNameFromCode(event.code) ?? '')
    if (index === undefined) return
    event.preventDefault()
    event.stopImmediatePropagation()
    if (event.type === 'keydown') keyboard.add(index)
    else keyboard.delete(index)
    sync()
  }

  function normalSpeed() {
    clearTimeout(fastForward)
    if (fastForward !== undefined) hooks.fastForward(0)
    fastForward = undefined
  }

  function release() {
    keyboard.clear()
    touch.clear()
    normalSpeed()
    for (const index of active.keys()) input(index, 0)
  }

  core.pressDown = function pressDown(button) {
    if (emulator.getStatus() !== 'running') return
    touch.add(buttons.indexOf(button))
    sync()
  }
  core.pressUp = function pressUp(button) {
    touch.delete(buttons.indexOf(button))
    sync()
  }
  const send = core.sendCommand.bind(core)
  core.sendCommand = function sendCommand(command) {
    if (command === 'FAST_FORWARD_HOLD') {
      if (fastForward === undefined) hooks.fastForward(1)
      clearTimeout(fastForward)
      fastForward = setTimeout(normalSpeed, 100)
    } else if (command !== 'REWIND') {
      send(command)
    }
  }
  Object.assign(emulator.getEmscriptenModule(), {
    _cmd_reset() {
      release()
      hooks.reset()
    },
    _cmd_toggle_pause() {
      const resume = emulator.getStatus() === 'paused'
      if (!resume) release()
      hooks.keyboard(Number(resume))
      hooks.run(Number(resume))
    },
  })
  hooks.keyboard(1)
  canvas.addEventListener('keydown', key, { capture: true, signal })
  canvas.addEventListener('keyup', key, { capture: true, signal })
  if (name === 'desmume2015') {
    canvas.style.touchAction = 'none'
    canvas.style.cursor = 'crosshair'
    canvas.addEventListener('pointerdown', (event) => canvas.setPointerCapture(event.pointerId), { signal })
  }
  globalThis.addEventListener('blur', release, { signal })
  frame = requestAnimationFrame(poll)
  signal.addEventListener('abort', () => {
    cancelAnimationFrame(frame)
    release()
  }, { once: true })
}

interface StateStatus {
  loaded?: boolean
}

function installSnapshots(emulator: Nostalgist, hooks: Hooks, signal: AbortSignal, status: StateStatus) {
  const core = emulator.getEmulator()
  const module = emulator.getEmscriptenModule()
  const fs = emulator.getEmscriptenFS()
  const canSave = supportsSaveStatesForEmulator(emulator)
  const thumbnail = '/screenshot.png'
  const snapshot = '/game.state'
  let busy = false

  async function waitFor(done: () => boolean) {
    const deadline = performance.now() + 10_000
    while (!done()) {
      signal.throwIfAborted()
      if (performance.now() > deadline) throw new Error('EmulatorJS snapshot timed out')
      await delay(20)
    }
    signal.throwIfAborted()
  }

  core.screenshot = async function screenshot() {
    signal.throwIfAborted()
    if (fs.analyzePath(thumbnail).exists) fs.unlink(thumbnail)
    hooks.screenshot()
    if (emulator.getStatus() === 'paused') {
      // The EJS frame callback dispatches screenshots before its pause check.
      hooks.run(1)
      hooks.run(0)
    }
    await waitFor(() => fs.analyzePath(thumbnail).exists)
    const image = new Blob([fs.readFile(thumbnail)], { type: 'image/png' })
    fs.unlink(thumbnail)
    return image
  }
  core.saveState = async function saveState() {
    signal.throwIfAborted()
    if (!canSave || busy || hooks.frame() < 2) throw new Error('EmulatorJS is not ready to save')
    // File-based SAVE_STATE is disabled in EJS; copy before its next serialization.
    const result: string = hooks.save()
    const [size, offset, success] = result.split('|').map(Number)
    if (
      success !== 1 || !Number.isSafeInteger(size) || !Number.isSafeInteger(offset) || size <= 0 || offset <= 0 ||
      !('HEAPU8' in module) || !(module.HEAPU8 instanceof Uint8Array) || offset + size > module.HEAPU8.length
    ) throw new Error('EmulatorJS could not serialize the running machine')
    const state = new Blob([module.HEAPU8.slice(offset, offset + size)], { type: 'application/octet-stream' })
    busy = true
    try {
      return { state, thumbnail: await core.screenshot() }
    } finally {
      busy = false
    }
  }
  core.loadState = async function loadState(file) {
    const bytes = await file.getUint8Array()
    signal.throwIfAborted()
    if (!canSave || busy || !bytes.length) throw new Error('EmulatorJS is not ready to load')
    const paused = emulator.getStatus() === 'paused'
    fs.writeFile(snapshot, bytes)
    status.loaded = undefined
    busy = true
    try {
      hooks.load(snapshot, 0)
      if (paused) hooks.run(1)
      await waitFor(() => status.loaded !== undefined)
      if (!status.loaded) throw new Error('EmulatorJS could not load the state')
    } finally {
      busy = false
      if (!signal.aborted) {
        if (paused) hooks.run(0)
        fs.unlink(snapshot)
      }
    }
  }
}

function supportsSaveStatesForEmulator(emulator: Nostalgist) {
  const { name } = emulator.getEmulatorOptions().core
  return isCoreName(name) && supportsSaveStates(name)
}

export function withEmulatorJsControls(options: Options): Options {
  const status: StateStatus = {}
  let failed = false
  return {
    ...options,
    respondToGlobalEvents: false,
    retroarchConfig: {
      ...options.retroarchConfig,
      log_verbosity: true,
      screenshot_directory: '/',
      video_gpu_screenshot: false,
    },
    onLog(log) {
      options.onLog?.(log)
      const { message } = log
      if (message.startsWith('[Content]: Failed to load content')) failed = true
      // The pinned task callback logs Loading before deserializing and any
      // failure synchronously afterwards; load_state itself merely queues it.
      if (message.startsWith('[State]: Loading state "/game.state"')) status.loaded = true
      if (message.startsWith('[State]: Failed to load')) status.loaded = false
    },
    onLaunch(emulator) {
      if (failed) throw new Error('EmulatorJS could not load the game')
      const hooks = getHooks(emulator)
      const core = emulator.getEmulator()
      const close = core.exit.bind(core)
      const lifecycle = new AbortController()
      core.exit = function exit(code) {
        lifecycle.abort()
        close(code)
      }
      installSnapshots(emulator, hooks, lifecycle.signal, status)
      installInput(emulator, hooks, lifecycle.signal)
      return options.onLaunch?.(emulator)
    },
  }
}
