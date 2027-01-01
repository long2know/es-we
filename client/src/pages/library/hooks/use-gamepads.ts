import { useSyncExternalStore } from 'react'

function subscribe(callback: () => void) {
  const abortController = new AbortController()
  globalThis.addEventListener('gamepadconnected', callback, { signal: abortController.signal })
  globalThis.addEventListener('gamepaddisconnected', callback, { signal: abortController.signal })
  return () => abortController.abort()
}

const identities = ['id', 'index', 'connected'] as const
function isSameGamepad(gamepad1: Gamepad | null, gamepad2: Gamepad | null) {
  if (gamepad1 === gamepad2 || (!gamepad1 && !gamepad2)) {
    return true
  }
  if (gamepad1 && gamepad2) {
    return identities.every((identity) => gamepad1[identity] === gamepad2[identity])
  }
  return false
}

function isSameGamepads(gamepads1: (Gamepad | null)[], gamepads2?: (Gamepad | null)[]) {
  if (gamepads1?.length !== gamepads2?.length) {
    return false
  }
  if (gamepads1 && gamepads2) {
    for (const [i, gamepad1] of gamepads1.entries()) {
      if (!isSameGamepad(gamepad1, gamepads2[i])) {
        return false
      }
    }
    return true
  }
  return false
}

let snapshot: (Gamepad | null)[]
function getSnapshot() {
  try {
    const gamepads = navigator.getGamepads?.()
    if (!isSameGamepads(gamepads, snapshot)) {
      snapshot = gamepads
    }
    return snapshot
  } catch {
    return null
  }
}

export function useGamepads() {
  const gamepads = useSyncExternalStore(subscribe, getSnapshot, () => null)
  const gamepad = gamepads?.find((pad) => pad && pad.connected !== false)
  const connected = Boolean(gamepad)
  return { connected, gamepad, gamepads }
}
