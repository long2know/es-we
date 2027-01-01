import type { Page } from '@playwright/test'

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
