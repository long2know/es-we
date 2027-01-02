import { useEffectEvent, useLayoutEffect, useMemo } from 'react'
import { useEmulatorLaunched } from '../atoms.ts'
import { useInputMapping } from '../hooks/use-input-mapping.ts'

function getButtons({ confirmButton, cancelButton, gamepad }: ReturnType<typeof useInputMapping>) {
  const bindings = [
    [confirmButton, 'confirm'],
    [cancelButton, 'back'],
    [gamepad.input_player1_x_btn, 'details'],
    [gamepad.input_player1_y_btn, 'view'],
    [gamepad.input_player1_select_btn, 'find'],
    [gamepad.input_player1_start_btn, 'menu'],
    [gamepad.input_player1_l1_btn, 'previousPage'],
    [gamepad.input_player1_r1_btn, 'nextPage'],
    [gamepad.input_player1_l2_btn, 'first'],
    [gamepad.input_player1_r2_btn, 'last'],
    [gamepad.input_player1_up_btn, 'up'],
    [gamepad.input_player1_down_btn, 'down'],
    [gamepad.input_player1_left_btn, 'left'],
    [gamepad.input_player1_right_btn, 'right'],
  ] as const
  return bindings.flatMap(([value, action]) =>
    typeof value === 'string' && /^(?:0|[1-9]\d*)$/u.test(value) ? [[Number(value), action] as const] : [],
  )
}

export type BrowseButtons = Readonly<ReturnType<typeof getButtons>>
export type BrowseAction = BrowseButtons[number][1]

export function isDirection(action: BrowseAction) {
  return action === 'up' || action === 'down' || action === 'left' || action === 'right'
}

function readGamepad(buttons: BrowseButtons) {
  const pressed = new Set<BrowseAction>()
  try {
    for (const pad of navigator.getGamepads()) {
      if (!pad || pad.connected === false) {
        continue
      }
      for (const [index, action] of buttons) {
        if (pad.buttons[index]?.pressed) {
          pressed.add(action)
        }
      }
      const [x = 0, y = 0] = pad.axes
      if (Math.max(Math.abs(x), Math.abs(y)) > 0.55) {
        if (Math.abs(x) > Math.abs(y)) {
          pressed.add(x > 0 ? 'right' : 'left')
        } else {
          pressed.add(y > 0 ? 'down' : 'up')
        }
      }
    }
  } catch {
    // Gamepad access can be disabled by the embedding page's permissions policy.
  }
  return pressed
}

export function useEsdeGamepad(enabled: boolean, onAction: (action: BrowseAction) => void) {
  const input = useInputMapping()
  const buttons = useMemo(() => getButtons(input), [input])
  useMappedGamepad(enabled ? buttons : undefined, onAction)
  return { buttons, input }
}

export function useMappedGamepad(buttons: BrowseButtons | undefined, onAction: (action: BrowseAction) => void) {
  const [launched] = useEmulatorLaunched()
  const dispatch = useEffectEvent(onAction)

  useLayoutEffect(() => {
    if (!buttons || launched || !navigator.getGamepads) return

    // A button held through a route change or modal transition is not a new press.
    const bindings = buttons
    let previous = readGamepad(bindings)
    let repeating: BrowseAction | undefined
    let repeatAt = Infinity
    let frame: number
    function poll(now: number) {
      frame = requestAnimationFrame(poll)
      const pressed = readGamepad(bindings)
      const action = pressed.size && Array.from(pressed).find((button) => !previous.has(button))
      if (document.hidden) {
        repeating = undefined
      } else if (action) {
        repeating = isDirection(action) ? action : undefined
        repeatAt = Infinity
        dispatch(action)
      } else if (repeating && pressed.has(repeating)) {
        // Confirm a hold on a second sample: even a tap can span a stalled frame.
        if (repeatAt === Infinity) repeatAt = now + 400
        if (now >= repeatAt) {
          repeatAt = now + 115
          dispatch(repeating)
        }
      }
      previous = pressed
    }
    frame = requestAnimationFrame(poll)
    return () => cancelAnimationFrame(frame)
  }, [buttons, launched])
}
