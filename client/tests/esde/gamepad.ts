import type { Page } from '@playwright/test'
import type { Preference } from '../../src/api/models.ts'

export const nintendoPad = { confirm: 1, back: 0 } as const

export const remappedPad = {
  'Synthetic controller': {
    $fast_forward: 'Select + R2',
    $pause: 'L1 + R1',
    $rewind: 'Select + L2',
    input_player1_a_btn: '3',
    input_player1_b_btn: '2',
    input_player1_x_btn: '1',
    input_player1_y_btn: '0',
    input_player1_l1_btn: '4',
    input_player1_r1_btn: '5',
    input_player1_l2_btn: '6',
    input_player1_r2_btn: '7',
    input_player1_l3_btn: '8',
    input_player1_r3_btn: '11',
    input_player1_select_btn: '10',
    input_player1_start_btn: '9',
    input_player1_up_btn: '12',
    input_player1_down_btn: '13',
    input_player1_left_btn: '14',
    input_player1_right_btn: '15',
  },
} satisfies Preference['input']['gamepadMappings']

export function installPad() {
  const pad = {
    axes: [0, 0, 0, 0], connected: true, id: 'Synthetic controller', index: 0, mapping: 'standard', timestamp: 0,
    buttons: Array.from({ length: 17 }, () => ({ pressed: false, touched: false, value: 0 })),
  }
  Object.defineProperty(navigator, 'getGamepads', { configurable: true, value: () => [pad, null, null, null] })
}

export async function pressPad(page: Page, button: number, state: 'tap' | 'down' | 'up' = 'tap') {
  await page.evaluate(async ({ index, state }) => {
    const pad = navigator.getGamepads()[0]!
    for (const pressed of state === 'tap' ? [true, false] : [state === 'down']) {
      Object.assign(pad.buttons[index], { pressed, touched: pressed, value: Number(pressed) })
      Object.assign(pad, { timestamp: performance.now() })
      // Poll once per edge. Holding across two slow frames can trigger directional repeat.
      if (state === 'tap') await new Promise<number>(resolve => requestAnimationFrame(resolve))
    }
  }, { index: button, state })
}
