import { randomUUID } from 'node:crypto'
import { expect, test, type Locator, type Page } from '@playwright/test'
import { createControllerCartridge, readController } from './n64.ts'
import { backdrop, createPaletteCartridge } from './nes.ts'

test.use({ hasTouch: true, isMobile: true, viewport: { width: 844, height: 390 } })

test.beforeEach(async ({ baseURL, page }) => {
  if (!baseURL) throw new Error('Set ESWE_TEST_URL to a disposable deployment with registration and uploads enabled')
  const origin = new URL(baseURL).origin
  await page.route(/^https?:\/\//u, route => {
    const url = new URL(route.request().url())
    const core = url.origin === 'https://cdn.jsdelivr.net' && url.pathname.endsWith('_libretro.zip')
    return url.origin === origin || core ? route.continue() : route.abort()
  })
  const form = { username: `touch${randomUUID().slice(0, 8)}`, password: `Play-${randomUUID()}` }
  await expect(await page.request.post('api/v1/auth/register', { form })).toBeOK()
})

async function launch(page: Page, platform: 'n64' | 'nes') {
  const cartridge = platform === 'n64'
    ? { name: 'Controller.z64', buffer: createControllerCartridge() }
    : { name: 'Directions.nes', buffer: createPaletteCartridge('directions') }
  const upload = await page.request.post('api/v1/roms', {
    multipart: { platform, file: { ...cartridge, mimeType: 'application/octet-stream' } },
  })
  await expect(upload).toBeOK()
  const { id } = await upload.json()
  await page.goto(`library/platform/${platform}/rom/${cartridge.name}?rom_id=${id}`)
  const start = page.getByRole('button', { exact: true, name: 'Start' })
  await expect(start).toBeEnabled({ timeout: 90_000 })
  await start.tap()
  await expect(page.locator('canvas#canvas')).toHaveCSS('opacity', '1', { timeout: 90_000 })
  await expect(page.getByTestId('touch-layout')).toHaveAttribute('data-layout', 'stick')
  await expect(page.getByTestId('touch-stick-zone')).toBeVisible()
  await expect(page.getByTestId('touch-stick')).toHaveCount(0)
}

interface Contact {
  id: number
  x: number
  y: number
}

async function center(locator: Locator, id = 1): Promise<Contact> {
  await expect(locator).toBeVisible()
  const box = await locator.boundingBox()
  if (!box) throw new Error(`No touch target for ${locator}`)
  return { id, x: Math.round(box.x + box.width / 2), y: Math.round(box.y + box.height / 2) }
}

function offset(point: Contact, dx: number, dy = 0) {
  return { ...point, x: point.x + dx, y: point.y + dy }
}

async function touchscreen(page: Page) {
  const session = await page.context().newCDPSession(page)
  return function touch(type: 'touchStart' | 'touchMove' | 'touchEnd' | 'touchCancel', point?: Contact) {
    return session.send('Input.dispatchTouchEvent', { type, touchPoints: point ? [point] : [] })
  }
}

test('Mupen64Plus-Next receives proportional phone stick input and independent N64 buttons', async ({ page }) => {
  await launch(page, 'n64')
  const touch = await touchscreen(page)
  const stick = page.getByTestId('touch-stick')
  const zone = page.getByTestId('touch-stick-zone')
  const origin = offset(await center(zone), -32, 18)
  const neutral = { x: 0, y: 0, buttons: 0 }

  async function expectIdle() {
    await expect(stick).toHaveCount(0)
    await expect.poll(() => readController(page)).toEqual(neutral)
  }

  async function tapAnotherFinger(button: Locator) {
    const finger = await center(button, 2)
    await touch('touchStart', finger)
    await touch('touchEnd', finger)
  }

  await test.step('The stick floats under the thumb and distinguishes partial and full travel', async () => {
    await expectIdle()
    await touch('touchStart', origin)
    const anchor = await center(stick)
    expect(Math.hypot(anchor.x - origin.x, anchor.y - origin.y)).toBeLessThan(3)
    await touch('touchMove', offset(origin, 28))
    await expect.poll(async () => (await readController(page)).x).toBeGreaterThan(0)
    const partial = await readController(page)
    expect(partial).toMatchObject({ y: 0, buttons: 0 })
    await touch('touchMove', offset(origin, 80))
    await expect.poll(async () => (await readController(page)).x).toBeGreaterThan(partial.x * 1.5)
  })

  await test.step('A stays pressed through a diagonal drag and independent stick release', async () => {
    const right = await readController(page)
    const a = await center(page.getByTestId('touch-a'), 2)
    await touch('touchStart', a)
    await expect.poll(() => readController(page)).toEqual({ ...right, buttons: 0x8000 })
    const diagonal = offset(origin, 64, -64)
    await touch('touchMove', diagonal)
    await expect.poll(async () => {
      const { x, y, buttons } = await readController(page)
      return { right: x > 0, up: y > 0, buttons }
    }).toEqual({ right: true, up: true, buttons: 0x8000 })
    await touch('touchEnd', diagonal)
    await expect(stick).toHaveCount(0)
    await expect.poll(() => readController(page)).toEqual({ ...neutral, buttons: 0x8000 })
    await touch('touchEnd', a)
    await expectIdle()
  })

  await test.step('N64 face, trigger, shoulder and C controls reach the controller port', async () => {
    const masks = {
      b: 0x4000, z: 0x2000, start: 0x1000, l: 0x20, r: 0x10,
      'c-up': 8, 'c-down': 4, 'c-left': 2, 'c-right': 1,
    }
    for (const [name, buttons] of Object.entries(masks)) {
      await touch('touchStart', await center(page.getByTestId(`touch-${name}`)))
      await expect.poll(() => readController(page), { message: `N64 ${name}` }).toEqual({ ...neutral, buttons })
      await touch('touchEnd')
    }
    await expectIdle()
  })

  for (const reason of ['cancel', 'hide', 'pause', 'resize']) {
    await test.step(`${reason} clears a held stick`, async () => {
      await touch('touchStart', origin)
      await touch('touchMove', offset(origin, -64, 64))
      await expect.poll(async () => {
        const { x, y, buttons } = await readController(page)
        return { left: x < 0, down: y < 0, buttons }
      }).toEqual({ left: true, down: true, buttons: 0 })
      const visibility = page.getByTestId('touch-visibility')
      if (reason === 'cancel') await touch('touchCancel')
      if (reason === 'hide') {
        await tapAnotherFinger(visibility)
        await expect(zone).toBeHidden()
      }
      if (reason === 'pause') {
        await tapAnotherFinger(page.getByTestId('touch-pause'))
        await expect(stick).toHaveCount(0)
        await page.getByRole('button', { name: 'Resume', exact: true }).click()
      }
      if (reason === 'resize') await page.setViewportSize({ width: 780, height: 360 })
      await expectIdle()
      if (reason !== 'cancel') await touch('touchEnd')
      if (reason === 'hide') await visibility.tap()
    })
  }

  await test.step('Switching to the D-pad sends digital inputs without moving the analog stick', async () => {
    const layout = page.getByTestId('touch-layout')
    await layout.tap()
    await expect(layout).toHaveAttribute('data-layout', 'dpad')
    await expect(zone).toBeHidden()
    await touch('touchStart', await center(page.getByTestId('touch-up-left')))
    await expect.poll(() => readController(page)).toEqual({ ...neutral, buttons: 0x0a00 })
    await touch('touchEnd')
    await expectIdle()
  })
})

test('FCEUmm receives digital diagonals and clears obsolete directions as the thumb moves', async ({ page }) => {
  await launch(page, 'nes')
  const touch = await touchscreen(page)
  const origin = await center(page.getByTestId('touch-stick-zone'))
  const color = async () => backdrop(page, await page.locator('canvas#canvas').screenshot())
  await expect.poll(color, { message: 'Neutral' }).toBe('red')
  await touch('touchStart', origin)
  await touch('touchMove', offset(origin, 60, 60))
  await expect.poll(color, { message: 'Down + right' }).toBe('green')
  await touch('touchMove', offset(origin, -80))
  await expect.poll(color, { message: 'Only left' }).toBe('blue')
  await touch('touchEnd')
  await expect.poll(color, { message: 'Released all directions' }).toBe('red')
})
