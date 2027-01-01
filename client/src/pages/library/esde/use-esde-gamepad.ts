import { useEffect, useEffectEvent } from 'react'
import { useEmulatorLaunched } from '../atoms.ts'

const buttons = [
  [0, 'confirm'],
  [1, 'back'],
  [2, 'view'],
  [9, 'menu'],
  [4, 'previousPage'],
  [5, 'nextPage'],
  [12, 'up'],
  [13, 'down'],
  [14, 'left'],
  [15, 'right'],
] as const

export type BrowseAction = (typeof buttons)[number][1] | 'first' | 'last'

function readGamepad(): BrowseAction | undefined {
  try {
    for (const pad of navigator.getGamepads()) {
      if (!pad || pad.connected === false) {
        continue
      }
      for (const [index, action] of buttons) {
        if (pad.buttons[index]?.pressed) {
          return action
        }
      }
      const [x = 0, y = 0] = pad.axes
      if (Math.max(Math.abs(x), Math.abs(y)) > 0.55) {
        if (Math.abs(x) > Math.abs(y)) {
          return x > 0 ? 'right' : 'left'
        }
        return y > 0 ? 'down' : 'up'
      }
    }
  } catch {
    // Gamepad access can be disabled by the embedding page's permissions policy.
    return
  }
}

export function useEsdeGamepad(enabled: boolean, onAction: (action: BrowseAction) => void) {
  const [launched] = useEmulatorLaunched()
  const dispatch = useEffectEvent(onAction)

  useEffect(() => {
    if (!enabled || launched || !navigator.getGamepads) {
      return
    }

    // A button held through a route change or modal transition is not a new press.
    let previous = readGamepad()
    let repeatAt = Infinity
    let frame: number
    function poll(now: number) {
      const action = readGamepad()
      const repeat = action === 'up' || action === 'down' || action === 'left' || action === 'right'
      if (action && (action !== previous || (repeat && now >= repeatAt))) {
        repeatAt = now + (action === previous ? 115 : 420)
        if (!document.hidden) {
          dispatch(action)
        }
      }
      previous = action
      frame = requestAnimationFrame(poll)
    }
    frame = requestAnimationFrame(poll)
    return () => cancelAnimationFrame(frame)
  }, [enabled, launched])
}
