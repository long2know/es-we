import { randomUUID } from 'node:crypto'
import { expect, test, type APIRequestContext, type Page, type Response as BrowserResponse } from '@playwright/test'
import type { RomPage } from '../src/api/models.ts'
import { installPad, nintendoPad, pressPad, remappedPad } from './esde/gamepad.ts'
import { exitWithoutSaving, pauseButton, requestExit } from './exit.ts'
import { backdrop, createPaletteCartridge } from './nes.ts'

interface Account {
  username: string
  password: string
}

interface Rom {
  id: string
  fileId: string
  fileName: string
  userId: string
}

const coreTimeout = 90_000

test.beforeEach(({ baseURL }) => {
  if (!baseURL) {
    throw new Error('Set ESWE_TEST_URL to a disposable ES-WE deployment with local registration and uploads enabled')
  }
})

async function postFromPage(page: Page, endpoint: string, action: () => Promise<void>, timeout = 30_000) {
  const [response] = await Promise.all([page.waitForResponse(`api/v1/${endpoint}`, { timeout }), action()])
  expect(response.request().method()).toBe('POST')
  expect(response.status(), `POST ${endpoint}`).toBe(200)
  return response
}

async function submitAccount(page: Page, account: Account, register = false) {
  await page.locator('input[name="username"]').fill(account.username)
  await page.locator('input[name="password"]').fill(account.password)
  if (register) await page.locator('input[name="repeat_password"]').fill(account.password)
  const name = register ? 'Create your account' : 'Log in'
  await postFromPage(page, register ? 'auth/register' : 'auth/login', () =>
    page.getByRole('button', { exact: true, name }).click(),
  )
  await expect(page).toHaveURL('library')
}

async function newPlayer(page: Page, request: APIRequestContext) {
  const account = { password: `Play-${randomUUID()}`, username: `palette${randomUUID().slice(0, 8)}` }
  await page.goto('login')
  await expect(page.locator('input[name="username"]')).toBeVisible()
  // Only the very first account gets the setup form. On subsequent runs the
  // separate request fixture registers a new account without sharing its cookies.
  const setup = await page.locator('input[name="repeat_password"]').isVisible()
  if (!setup) {
    const registration = await request.post('api/v1/auth/register', { form: account, maxRedirects: 0 })
    expect(registration.status(), 'Local account registration must be enabled').toBe(200)
    expect((await registration.json()).user.username).toBe(account.username)
  }
  await submitAccount(page, account, setup)
  return account
}

function card(page: Page, rom: Rom) {
  const title = page.getByText(rom.fileName.replace(/\.nes$/u, ''), { exact: true })
  return page.getByRole('main').getByRole('link').filter({ has: title })
}

function filePath(fileId: string) {
  return `api/v1/files/${encodeURIComponent(fileId)}`
}

// Chromium can give CDP an empty body for downloads consumed as Blobs. Read a
// clone of just the requested file, leaving the original stream for Nostalgist.
async function observeDownload(page: Page, fileId: string, baseURL: string | undefined) {
  function observe(url: string) {
    const original = globalThis.fetch
    globalThis.fetch = async (...args) => {
      const response = await original(...args)
      if (response.url === url) {
        globalThis.fetch = original
        Reflect.set(globalThis, 'esweFixtureFile', response.clone().arrayBuffer())
      }
      return response
    }
  }

  const url = new URL(filePath(fileId), baseURL).href
  await page.addInitScript(observe, url)
  await page.evaluate(observe, url)
}

async function verifyDownload(page: Page, download: BrowserResponse, expected: Buffer) {
  expect(download.request().method()).toBe('GET')
  expect(download.status(), download.url()).toBe(200)
  await expect
    .poll(async () => {
      const encoded = await page.evaluate(async () => {
        const file = await Reflect.get(globalThis, 'esweFixtureFile')
        return file instanceof ArrayBuffer ? new Uint8Array(file).toBase64() : ''
      })
      const bytes = Buffer.from(encoded, 'base64')
      return { length: bytes.length, exactMatch: bytes.equals(expected) }
    }, { message: `Browser received the exact contents of ${download.url()}` })
    .toEqual({ length: expected.length, exactMatch: true })
}

async function upload(page: Page) {
  const fileName = `Palette-${randomUUID().slice(0, 8)}.nes`
  await page.goto('library/platform/nes')
  await page.getByRole('button', { exact: true, name: 'Add' }).first().click()
  const dialog = page.getByRole('dialog')
  const file = { name: fileName, mimeType: 'application/octet-stream', buffer: createPaletteCartridge() }
  const uploaded = await postFromPage(page, 'roms', () =>
    dialog.getByRole('button', { name: 'Select files' }).drop({ files: file }),
  )
  const rom: Rom = await uploaded.json()
  expect(rom).toMatchObject({ fileName, platform: 'nes' })
  expect(rom.userId).toBeTruthy()
  await expect(dialog).toBeHidden()
  await expect(card(page, rom)).toBeVisible()
  return rom
}

async function expectFrame(page: Page, color: 'red' | 'green' | 'blue', label: string) {
  const canvas = page.locator('canvas#canvas')
  await expect(canvas).toBeVisible({ timeout: coreTimeout })
  await expect(canvas).toHaveCSS('opacity', '1', { timeout: coreTimeout })
  const path = test.info().outputPath(`${label.toLowerCase().replaceAll(' ', '_')}.png`)
  await expect
    .poll(async () => backdrop(page, await canvas.screenshot({ path })), { message: label })
    .toBe(color)
}

async function launch(page: Page, rom: Rom, name: 'Start' | 'Continue') {
  const button = page.getByRole('button', { name: name === 'Start' ? /^Start$/u : /^Continue\b/u })
  await expect(button).toBeEnabled({ timeout: coreTimeout })
  const response = await postFromPage(page, 'launch_records', () => button.click())
  await verifyLaunch(response, rom)
}

async function verifyLaunch(response: BrowserResponse, rom: Rom) {
  const request = response.request()
  const form = await new Response(request.postData(), { headers: request.headers() }).formData()
  expect(Object.fromEntries(form)).toMatchObject({ core: 'fceumm', rom: rom.id })
}

test('FCEUmm plays an uploaded cartridge and restores the saved machine in a new browser context', async ({
  baseURL,
  browser,
  page,
  request,
}) => {
  const account = await newPlayer(page, request)
  const rom = await upload(page)

  await test.step('Boot the uploaded bytes and latch green with keyboard A', async () => {
    await observeDownload(page, rom.fileId, baseURL)
    const [core, cartridge] = await Promise.all([
      page.waitForResponse('**/fceumm_libretro.zip', { timeout: coreTimeout }),
      page.waitForResponse(filePath(rom.fileId), { timeout: coreTimeout }),
      card(page, rom).click(),
    ])
    expect(core.ok(), 'FCEUmm core archive').toBe(true)
    await verifyDownload(page, cartridge, createPaletteCartridge())
    await launch(page, rom, 'Start')
    await expectFrame(page, 'red', 'Cold boot')
    await page.keyboard.down('x')
    try {
      await expectFrame(page, 'green', 'Keyboard A')
    } finally {
      await page.keyboard.up('x')
    }
  })

  const saved = await test.step('Pause and persist a manual state with Save & Exit', async () => {
    await page.keyboard.press('Escape')
    await expect(pauseButton(page, 'Resume')).toBeVisible()
    const response = await postFromPage(page, 'states', () => pauseButton(page, 'Save & Exit').click())
    const state = await response.json()
    expect(state).toMatchObject({ core: 'fceumm', romId: rom.id, userId: rom.userId, type: 'manual' })
    await expect(page.locator('canvas#canvas')).not.toBeAttached()
    const resume = page.getByRole('button', { name: /^Continue\b/u })
    await expect(resume).toBeEnabled({ timeout: coreTimeout })
    const thumbnail = resume.locator('img')
    await expect.poll(() => thumbnail.evaluate((image: HTMLImageElement) => image.naturalWidth)).toBeGreaterThan(0)
    await resume.screenshot({ path: test.info().outputPath('save_and_exit.png') })
    const file = await page.request.get(filePath(state.fileId))
    expect(file.ok()).toBe(true)
    const bytes = await file.body()
    expect(bytes.length, 'Serialized FCEUmm machine state').toBeGreaterThan(100)
    return { state, bytes }
  })

  await test.step('Recent and Find both offer Resume after Save & Exit', async () => {
    await page.goto('library')
    await page.getByTestId('esde-toggle').click()
    await expect(page.getByTestId('esde-carousel')).toBeVisible()
    await page.keyboard.press('/')
    const dialog = page.getByTestId('esde-search-dialog')
    const result = dialog.getByTestId('esde-search-result')
    const title = rom.fileName.replace(/\.nes$/u, '')
    for (const source of ['Recent', 'Results']) {
      if (source === 'Results') await dialog.getByTestId('esde-search-input').fill(title)
      await expect(dialog.getByTestId('esde-search-status')).toHaveText(`${source} · 1`)
      await expect(result).toHaveAttribute('data-rom-id', rom.id)
      await expect(result).toHaveAccessibleName(`${title} · NES · Resume`)
      await expect(result.getByTestId('esde-search-resume')).toBeVisible()
      await expect(dialog.locator('.esde-search-play')).toHaveText('Enter Resume')
    }
  })

  await page.close()
  const fresh = await browser.newContext({ baseURL, locale: 'en-US' })
  try {
    const next = await fresh.newPage()
    await test.step('Log in again and continue from the server, not browser storage', async () => {
      await next.goto('login')
      await observeDownload(next, saved.state.fileId, baseURL)
      const [download] = await Promise.all([
        next.waitForResponse(filePath(saved.state.fileId), { timeout: coreTimeout }),
        submitAccount(next, account),
      ])
      await verifyDownload(next, download, saved.bytes)
      const states = await next.request.get(`api/v1/roms/${rom.id}/states?type=manual`)
      expect(await states.json()).toContainEqual(
        expect.objectContaining({ id: saved.state.id, fileId: saved.state.fileId }),
      )
      await launch(next, rom, 'Continue')
      await expectFrame(next, 'green', 'Restored volatile RAM')
    })

    await test.step('Change the restored machine with the on-screen gamepad', async () => {
      await next.setViewportSize({ width: 844, height: 500 })
      await next.getByRole('button', { exact: true, name: 'B' }).hover()
      await next.mouse.down()
      try {
        await expectFrame(next, 'blue', 'Gamepad B')
      } finally {
        await next.mouse.up()
      }
    })

    await test.step('A failed exit save keeps the session open and can be retried in place', async () => {
      await next.keyboard.press('Escape')
      const canvas = next.locator('canvas#canvas')
      const session = await canvas.evaluateHandle(node => node)
      const dialog = await requestExit(next)
      const save = dialog.getByRole('button', { name: 'Save & Exit' })
      await next.route('api/v1/states', route => route.fulfill({ status: 503 }), { times: 1 })
      const [failed] = await Promise.all([next.waitForResponse('api/v1/states'), save.click()])
      expect(failed.request().method()).toBe('POST')
      expect(failed.status()).toBe(503)
      await expect(dialog.getByRole('alert')).toContainText('Try again or keep playing.')
      expect(await session.evaluate(node => node.isConnected)).toBe(true)
      await expect(save).toBeEnabled()
      const retry = await postFromPage(next, 'states', () => save.click())
      const state = await retry.json()
      expect(state).toMatchObject({ romId: rom.id, userId: rom.userId, type: 'manual' })
      await expect(dialog).not.toBeAttached()
      await expect(canvas).not.toBeAttached()
      const states = await next.request.get(`api/v1/roms/${rom.id}/states?type=manual`)
      expect(await states.json()).toEqual([expect.objectContaining({ id: state.id }), expect.objectContaining({ id: saved.state.id })])
    })
  } finally {
    await fresh.close()
  }
})

async function paletteShelf(page: Page, count = 12) {
  const games = new Map<string, Rom>()
  for (let i = 0; i < count; i++) {
    const buffer = createPaletteCartridge()
    // Distinguish uploads in unused CHR space without changing the program.
    buffer[buffer.length - 1] = i
    const file = { name: `Palette-${i}.nes`, buffer, mimeType: 'application/octet-stream' }
    const uploaded = await page.request.post('api/v1/roms', { multipart: { platform: 'nes', file } })
    await expect(uploaded).toBeOK()
    const rom: Rom = await uploaded.json()
    games.set(rom.id, rom)
  }
  return games
}

async function pagedShelf(page: Page) {
  const [first, last] = (await paletteShelf(page, 2)).values()
  await expect(await page.request.post('api/v1/favorites', { data: { romId: last.id } })).toBeOK()
  const endpoint = 'library/platform/nes.data'
  const response = await page.request.get(`${endpoint}?filter=Palette`, { headers: { Accept: 'application/json' } })
  await expect(response).toBeOK()
  const data: RomPage = await response.json()
  expect(data.roms.map(rom => rom.id)).toEqual([first.id, last.id])

  // Pad only the unfiltered loader. Find and Favorites must retrieve the real uploads from the service.
  const { size } = data.pagination
  const padding = Array.from({ length: 10 * size }, (_, i) => {
    const id = `Orbit-${String(i + 1).padStart(4, '0')}`
    return { ...data.roms[0], id, fileName: `${id}.nes`, gameName: id }
  })
  const shelf = [...padding, ...data.roms]
  function unfiltered(url: URL) {
    return url.pathname.endsWith(`/${endpoint}`) && !url.searchParams.has('filter') && !url.searchParams.has('favorite')
  }
  await page.route(unfiltered, async route => {
    const current = Number(new URL(route.request().url()).searchParams.get('page') ?? 1)
    const start = (current - 1) * size
    const pagination = { current, pages: Math.ceil(shelf.length / size), size, total: shelf.length }
    await route.fulfill({ response, json: { ...data, gameFilter: '', pagination, roms: shelf.slice(start, start + size) } })
  })
  return { first, last, start: padding[0], secondPage: padding[size] }
}

async function checkCompactList(page: Page) {
  await page.setViewportSize({ width: 320, height: 568 })
  const list = page.getByTestId('esde-gamelist')
  await expect(list).toHaveAttribute('data-view', 'detailed')
  for (const control of ['esde-game', 'esde-details']) {
    for (let i = 0; i < 4; i++) await expect(list.getByTestId(control).nth(i)).toBeInViewport({ ratio: 1 })
  }
  const overflow = await page.locator('.esde-browse').evaluate(root =>
    [document.documentElement, root, ...root.querySelectorAll('.esde-header, .esde-footer, .esde-list')]
      .filter(node => node.scrollWidth > node.clientWidth || (!node.matches('.esde-list') && node.scrollHeight > node.clientHeight))
      .map(node => node.className || node.tagName),
  )
  expect(overflow, 'Only the game list should scroll, vertically').toEqual([])
}

test.describe('ES-DE discovery', () => {
  test.use({ hasTouch: true })

  test.beforeEach(async ({ baseURL, page, request }) => {
    const origin = new URL(baseURL!).origin
    await page.route(url => url.origin !== origin, route => route.abort())
    await newPlayer(page, request)
    await page.addInitScript(installPad)
  })

  test('carousel Find distinguishes systems and restores a scrolled search after a failed launch', async ({ page }) => {
    // Leave enough real matches to scroll on the second 20-game page.
    const [nes] = (await paletteShelf(page, 28)).values()
    const file = {
      name: 'Palette-0.gb', mimeType: 'application/octet-stream', buffer: Buffer.from('Synthetic index-only marker'),
    }
    const upload = await page.request.post('api/v1/roms', { multipart: { platform: 'gb', file } })
    await expect(upload).toBeOK()
    const gb: Rom = await upload.json()
    const data = { ui: { platforms: ['nes', 'gb', 'snes'] }, input: { gamepadMappings: remappedPad } }
    await expect(await page.request.post('api/v1/preference', { data })).toBeOK()
    await page.goto('library')
    await page.getByTestId('esde-toggle').click()
    await page.setViewportSize({ width: 844, height: 390 })
    const original = page.locator('[data-testid=esde-system][data-platform=snes]')
    await original.focus()
    await expect(original).toHaveAttribute('aria-current', 'true')
    const dialog = page.getByTestId('esde-search-dialog')
    const input = dialog.getByTestId('esde-search-input')
    const rows = dialog.getByTestId('esde-search-result')
    const counter = dialog.getByTestId('esde-search-page')
    const scroll = () => dialog.getByTestId('esde-search-results').evaluate(node => node.scrollTop)

    await test.step('Mapped Select opens Find and the on-screen keys without a hardware keyboard', async () => {
      await pressPad(page, 10)
      await expect(input).toBeFocused()
      await pressPad(page, 3)
      const keys = dialog.getByTestId('esde-search-key')
      await expect(keys.first()).toBeFocused()
      await pressPad(page, 15)
      await expect(keys.nth(1)).toBeFocused()
      await pressPad(page, 3)
      await expect(input).toHaveValue('B')
      await pressPad(page, 2)
      await expect(dialog.getByTestId('esde-search-keys')).toBeHidden()
      await expect(dialog).toBeVisible()
      await pressPad(page, 2)
      await expect(original).toBeFocused()
    })

    await page.getByTestId('esde-find').tap()
    await expect(input).toBeFocused()
    await expect(input).toHaveAccessibleName('Search all systems')
    await input.fill('Palette-0')
    for (const [game, platform, label] of [[nes, 'nes', 'NES'], [gb, 'gb', 'Game Boy']] as const) {
      const copy = dialog.locator(`[data-testid=esde-search-result][data-rom-id="${game.id}"]`)
      await expect(copy).toHaveAttribute('data-platform', platform)
      await expect(copy.getByText('Palette-0', { exact: true })).toBeVisible()
      await expect(copy.getByText(label, { exact: true })).toBeVisible()
      await expect(copy).toHaveAccessibleName(`Palette-0 · ${label} · Play`)
    }

    const search = '/api/v1/roms/search'
    await page.route(
      url => url.pathname.endsWith(search) && url.searchParams.get('query') === 'Palette',
      route => route.fulfill({ status: 503 }),
      { times: 1 },
    )
    await input.fill('Palette')
    await expect(dialog.getByTestId('esde-search-error')).toBeVisible()
    await expect(dialog.getByTestId('esde-search-error')).toHaveText('Search failed. Try again.')
    await expect(rows).toHaveCount(0)
    await dialog.getByTestId('esde-search-retry').tap()
    await expect(rows).toHaveCount(20)
    await input.press('ArrowDown')
    await expect(rows.first()).toBeFocused()

    const [response] = await Promise.all([
      page.waitForResponse(item => {
        const url = new URL(item.url())
        return url.pathname.endsWith(search) && url.searchParams.get('page') === '2'
      }),
      pressPad(page, 5),
    ])
    const params = new URL(response.url()).searchParams
    expect(params.has('platform')).toBe(false)
    expect(params.get('page_size')).toBe('20')
    const second: RomPage = await response.json()
    expect(second.pagination).toMatchObject({ current: 2, total: 29 })
    await expect(counter).toHaveText('2 / 2')
    await expect(rows).toHaveCount(9)
    await expect(rows.first()).toBeFocused()
    const target = second.roms.at(-2)!
    const selected = dialog.locator('[data-testid=esde-search-result][aria-current=true]')
    for (let i = 1; i < second.roms.length - 1; i++) await page.keyboard.press('ArrowDown')
    await expect(selected).toHaveAttribute('data-rom-id', target.id)
    await expect(selected).toBeFocused()
    await expect(selected).toBeInViewport()
    const offset = await scroll()
    expect(offset).toBeGreaterThan(0)

    await page.route(filePath(target.fileId), route => route.fulfill({ status: 503 }))
    await pressPad(page, 3)
    const player = page.getByTestId('esde-player')
    await expect(page).toHaveURL(`library/platform/${target.platform}/rom/${target.fileName}?rom_id=${target.id}`)
    await expect(player).toHaveAttribute('data-rom-id', target.id)
    await expect(player.getByRole('alert')).toBeVisible()
    await expect(player.getByTestId('esde-player-retry')).toHaveAccessibleName('Retry')
    await expect(player.getByTestId('esde-player-check-help')).not.toBeAttached()
    await pressPad(page, 2)
    await expect(page).toHaveURL('library')
    await expect(input).toHaveValue('Palette')
    await expect(counter).toHaveText('2 / 2')
    await expect(rows).toHaveCount(9)
    await expect(selected).toHaveAttribute('data-rom-id', target.id)
    await expect(selected).toBeFocused()
    await expect(selected).toBeInViewport()
    await expect.poll(scroll).toBe(offset)
    expect(await page.evaluate(() => JSON.stringify(history.state))).not.toContain('Palette')
    await pressPad(page, 2)
    await expect(dialog).not.toBeAttached()
    await expect(original).toBeFocused()
    await expect(original).toHaveAttribute('aria-current', 'true')
    const launches = await page.request.get('api/v1/launch_records')
    await expect(launches).toBeOK()
    expect(await launches.json()).toMatchObject({ roms: [] })
  })

  test('jump across pages and find an off-page game with keyboard, Xbox controls and touch', async ({ page }) => {
    await expect(await page.request.post('api/v1/preference', { data: { input: { confirmButtonStyle: 'xbox' } } })).toBeOK()
    const { first, last, start, secondPage } = await pagedShelf(page)
    await page.getByTestId('esde-toggle').click()
    await expect(page.getByTestId('esde-carousel')).toBeVisible()
    await page.goto('library/platform/nes?sort=name')
    const current = page.locator('[data-testid=esde-game][aria-current=true]')
    const input = page.getByTestId('esde-find-input')
    const favorites = page.getByTestId('esde-find-favorites')
    const picker = page.getByTestId('esde-find-page')
    const details = page.getByTestId('esde-details-dialog')
    const launchFiles = [filePath(first.fileId), filePath(last.fileId), '/fceumm_libretro.zip', '/api/v1/launch_records']
    const starts: string[] = []
    page.on('request', request => {
      const path = new URL(request.url()).pathname
      if (launchFiles.some(file => path.endsWith(file))) starts.push(path)
    })

    async function selected(id: string) {
      await expect(current).toHaveAttribute('data-rom-id', id)
      await expect(current).toBeFocused()
      await expect(current).toBeInViewport({ ratio: 1 })
    }

    await selected(start.id)
    await expect(page.locator('.esde-hints kbd').first()).toHaveAttribute('data-button', '0')
    await checkCompactList(page)
    await page.keyboard.press('End')
    await selected(last.id)
    expect(new URL(page.url()).searchParams.get('page')).toBe('11')

    await test.step('The separate Details target inspects a different row without activating its link', async () => {
      const before = page.url()
      const button = page.locator(`[data-testid=esde-details][data-rom-id="${first.id}"]`)
      await expect(button).toHaveAccessibleName('Details · Palette-0')
      await button.tap()
      await expect(details).toContainText('Palette-0')
      await expect(details.getByTestId('esde-details-play')).toBeFocused()
      await expect(details.getByTestId('esde-details-resume')).toHaveCount(0)
      await expect(details.getByTestId('esde-details-fresh')).toHaveCount(0)
      await details.getByTestId('esde-details-back').tap()
      await expect(details).not.toBeAttached()
      await expect(page).toHaveURL(before)
      await selected(first.id)
    })

    await page.keyboard.press('Home')
    await selected(start.id)
    await pressPad(page, 7)
    await selected(last.id)
    await pressPad(page, 6)
    await selected(start.id)

    for (const size of [{ width: 1920, height: 1080 }, { width: 1012, height: 632 }, { width: 844, height: 390 }]) {
      await page.setViewportSize(size)
      await expect(page.locator('.esde-hints')).toBeInViewport({ ratio: 1 })
      await expect(page.getByTestId('esde-find')).toBeInViewport({ ratio: 1 })
      await selected(start.id)
    }
    await pressPad(page, 8)
    await expect(input).toBeFocused()
    await pressPad(page, 13)
    await expect(favorites).toBeFocused()
    await pressPad(page, 13)
    await expect(picker).toBeFocused()
    await pressPad(page, 15)
    await expect(picker).toHaveValue('2')
    await pressPad(page, 0)
    await selected(secondPage.id)

    await page.keyboard.press('/')
    await expect(input).toBeFocused()
    await input.fill('Palette-0')
    await input.press('Enter')
    await selected(first.id)
    await expect(page.getByTestId('esde-game')).toHaveCount(1)
    const filtered = page.url()
    const query = new URL(filtered).searchParams
    expect(query.get('filter')).toBe('Palette-0')
    expect(query.get('sort')).toBe('name')
    expect(query.get('page') ?? '1').toBe('1')
    await pressPad(page, 1)
    await expect(page.locator('[data-testid=esde-system][data-platform=nes]')).toBeFocused()
    await pressPad(page, 0)
    await expect(page).toHaveURL(filtered)
    await selected(first.id)
    await expect(page.locator('.esde-hints')).toContainText('Y Details')
    await pressPad(page, 3)
    await expect(details.getByTestId('esde-details-play')).toBeFocused()
    await pressPad(page, 15)
    await expect(details.getByTestId('esde-details-back')).toBeFocused()
    await pressPad(page, 1)
    await expect(details).not.toBeAttached()
    await expect(page).toHaveURL(filtered)
    await selected(first.id)
    expect(starts, 'Inspecting games must not fetch the ROM or core or record a play').toEqual([])

    await page.setViewportSize({ width: 390, height: 844 })
    await page.getByTestId('esde-find').tap()
    await expect(input).toHaveValue('Palette-0')
    await favorites.tap()
    await expect(favorites).toHaveAttribute('aria-pressed', 'true')
    await page.getByTestId('esde-find-apply').tap()
    await expect(page.getByText('No games match this filter.')).toBeVisible()
    await expect(page.getByTestId('esde-clear')).toBeFocused()
    expect(new URL(page.url()).searchParams.get('favorite')).toBe('1')
    await pressPad(page, 0)
    await selected(start.id)
    await expect(page).toHaveURL('library/platform/nes?sort=name')
    await pressPad(page, 8)
    await expect(input).toBeFocused()
    await pressPad(page, 1)
    await expect(page.getByTestId('esde-find-dialog')).toHaveCount(0)
    await selected(start.id)
  })

  test('a failed game page loader keeps mapped Retry and Back without starting a game', async ({ page }) => {
    const [, game] = (await paletteShelf(page, 2)).values()
    const pad = { ...remappedPad['Synthetic controller'], input_player1_left_btn: '8', input_player1_l3_btn: '14' }
    const data = { input: { gamepadMappings: { 'Synthetic controller': pad } } }
    await expect(await page.request.post('api/v1/preference', { data })).toBeOK()
    const shelf = 'library/platform/nes?filter=Palette'
    await page.goto(shelf)
    await page.getByTestId('esde-toggle').click()
    const rows = page.getByTestId('esde-game')
    await expect(rows.first()).toBeFocused()
    await pressPad(page, 13)
    const selected = rows.last()
    await expect(selected).toHaveAttribute('data-rom-id', game.id)
    await expect(selected).toBeFocused()

    let loads = 0
    const activity: string[] = []
    const loader = `/library/platform/nes/rom/${game.fileName}.data`
    await page.route(url => url.pathname.endsWith(loader) && url.searchParams.get('rom_id') === game.id, route => {
      loads++
      return route.fulfill({ status: 503 })
    })
    page.on('request', request => {
      const path = new URL(request.url()).pathname
      if (
        path.endsWith(filePath(game.fileId)) || path.endsWith('/fceumm_libretro.zip') ||
        (request.method() === 'POST' && /\/(?:states|launch_records)$/u.test(path))
      ) activity.push(path)
    })
    const retry = page.getByTestId('esde-player-retry')
    await pressPad(page, 3, 'down')
    try {
      await expect(retry).toBeFocused()
      await expect(retry).toHaveAccessibleName('Retry')
      await page.evaluate(() => new Promise<number>(resolve => requestAnimationFrame(resolve)))
    } finally {
      await pressPad(page, 3, 'up')
    }
    expect(loads, 'Holding confirm through the route change must not retry').toBe(1)
    await pressPad(page, 8)
    await expect(page.getByTestId('esde-player-back')).toBeFocused()
    await pressPad(page, 15)
    await expect(retry).toBeFocused()
    await pressPad(page, 3)
    await expect.poll(() => loads).toBe(2)
    await expect(retry).toBeFocused()
    await pressPad(page, 2)
    await expect(page).toHaveURL(shelf)
    await expect(selected).toBeFocused()
    await expect(selected).toHaveAttribute('data-rom-id', game.id)
    await expect(selected).toHaveAttribute('aria-current', 'true')
    expect(loads).toBe(2)
    expect(activity).toEqual([])
    const launches = await page.request.get('api/v1/launch_records')
    await expect(launches).toBeOK()
    expect(await launches.json()).toMatchObject({ roms: [] })
  })

  test('Nintendo confirm enters once; remapped buttons work in Find and launch recovery', async ({ page }) => {
    const [game] = (await paletteShelf(page, 1)).values()
    const data = { ui: { platforms: ['nes', 'gamegear', 'sega32x'] } }
    await expect(await page.request.post('api/v1/preference', { data })).toBeOK()
    await page.route(filePath(game.fileId), route => route.fulfill({ status: 503 }))
    await page.goto('library')
    await page.getByTestId('esde-toggle').click()
    const selected = page.locator('[data-testid=esde-system][aria-current=true]')
    for (const platform of ['gamegear', 'sega32x']) {
      await page.locator(`[data-testid=esde-system][data-platform=${platform}]`).focus()
      await expect(selected).toHaveAttribute('data-platform', platform)
      await expect(page.locator('.esde-caption p').first()).toContainText('Sega')
    }
    await page.locator('[data-testid=esde-system][data-platform=nes]').focus()
    await expect(selected).toHaveAttribute('data-platform', 'nes')
    const row = page.locator('[data-testid=esde-game][aria-current=true]')
    await pressPad(page, nintendoPad.confirm, 'down')
    await expect(row).toBeFocused()
    await page.evaluate(() => new Promise<number>(resolve => requestAnimationFrame(resolve)))
    await pressPad(page, nintendoPad.confirm, 'up')
    await expect(page.getByTestId('esde-player')).toHaveCount(0)

    const inputSettings = { input: { gamepadMappings: remappedPad } }
    await expect(await page.request.post('api/v1/preference', { data: inputSettings })).toBeOK()
    await page.reload()
    await expect(row).toBeFocused()
    await expect(page.locator('.esde-hints kbd').first()).toHaveAttribute('data-button', '3')
    const input = page.getByTestId('esde-find-input')
    await pressPad(page, 10)
    await expect(input).toBeFocused()
    await input.fill('Palette-0')
    await pressPad(page, 3)
    await expect(page).toHaveURL('library/platform/nes?filter=Palette-0')
    await expect(row).toHaveAttribute('data-rom-id', game.id)
    await pressPad(page, 10)
    await expect(input).toBeFocused()
    await pressPad(page, 2)
    await expect(row).toBeFocused()
    await pressPad(page, 1)
    await expect(page.getByTestId('esde-details-play')).toBeFocused()
    await pressPad(page, 2)
    await expect(row).toBeFocused()
    await pressPad(page, 3)
    await expect(page.getByTestId('esde-player').getByRole('alert')).toBeVisible()
    await pressPad(page, 2)
    await expect(row).toHaveAttribute('data-rom-id', game.id)
    await expect(row).toBeFocused()
  })
})

async function confirmFromPad(page: Page) {
  await page.evaluate(installPad)
  await pressPad(page, nintendoPad.confirm, 'down')
  await page.evaluate(async () => {
    // Disconnect after ES-DE polls once. Nostalgist's native GamepadEvent
    // constructor requires an actual browser Gamepad at boot.
    await new Promise<number>(resolve => requestAnimationFrame(resolve))
    Reflect.deleteProperty(navigator, 'getGamepads')
  })
}

test.describe('ES-DE direct play', () => {
  test.use({ hasTouch: true })

  test('play once per input, resume a save and return to the highlighted game without Classic', async ({
    baseURL,
    page,
    request,
  }) => {
    const origin = new URL(baseURL!).origin
    await page.route(/^https?:\/\//u, route => {
      const url = new URL(route.request().url())
      const core = url.origin === 'https://cdn.jsdelivr.net' && url.pathname.endsWith('/fceumm_libretro.zip')
      return url.origin === origin || core ? route.continue() : route.abort()
    })
    await newPlayer(page, request)
    const games = await paletteShelf(page)
    const shelf = 'library/platform/nes?filter=Palette&direction=desc&page=1'
    await page.goto(shelf)
    await page.getByTestId('esde-toggle').click()
    const list = page.getByTestId('esde-gamelist')
    const rows = page.getByTestId('esde-game')
    const current = list.locator('[data-testid=esde-game][aria-current=true]')
    const player = page.getByTestId('esde-player')
    const details = page.getByTestId('esde-details-dialog')
    const resume = details.getByTestId('esde-details-resume')
    const fresh = details.getByTestId('esde-details-fresh')
    await expect(rows).toHaveCount(games.size)
    await expect(rows.first()).toBeFocused()
    await expect(page.locator('.esde-hints > span').first()).toHaveText('Enter Play')
    await expect(page.locator('.esde-hints')).toContainText('I Details')
    for (const mode of ['video', 'grid', 'basic']) {
      await page.keyboard.press('v')
      await expect(list).toHaveAttribute('data-view', mode)
    }
    await page.keyboard.press('End')
    await expect(rows.last()).toBeFocused()
    await page.keyboard.press('ArrowUp')
    const selected = rows.nth(games.size - 2)
    await expect(selected).toBeFocused()
    const rom = games.get((await selected.getAttribute('data-rom-id'))!)!
    const other = games.get((await rows.last().getAttribute('data-rom-id'))!)!
    const readScroll = () => list.locator('.esde-list').evaluate(node => node.scrollTop)
    const scroll = await readScroll()
    expect(scroll).toBeGreaterThan(0)

    // A snapshot after boot misses a Classic page flashed during loading or exit.
    const classic = await page.evaluateHandle(() => {
      const seen: string[] = []
      new MutationObserver(() => {
        if (document.querySelector('.library-layout, .launch-button')) seen.push(location.href)
      }).observe(document.body, { childList: true, subtree: true })
      return seen
    })
    let launches = 0
    let saves = 0
    const records = new URL('api/v1/launch_records', baseURL).href
    page.on('request', request => {
      if (request.method() === 'POST' && request.url() === records) launches++
      if (request.method() === 'POST' && request.url().endsWith('/api/v1/states')) saves++
    })

    async function play(game: Rom, activate: () => Promise<void>, color: 'red' | 'green', label: string) {
      const response = await postFromPage(page, 'launch_records', async () => {
        await activate()
        await expect(page).toHaveURL(`library/platform/nes/rom/${game.fileName}?rom_id=${game.id}`)
        await expect(player).toHaveAttribute('data-rom-id', game.id)
      }, coreTimeout)
      await verifyLaunch(response, game)
      await expectFrame(page, color, label)
      await expect(page.locator('canvas#canvas')).toHaveCount(1)
    }

    async function returned(game: Rom, count: number) {
      await expect(page).toHaveURL(shelf)
      await expect(page.locator('canvas#canvas')).not.toBeAttached()
      await expect(player).not.toBeAttached()
      await expect(details).not.toBeAttached()
      await expect(list).toHaveAttribute('data-view', 'basic')
      await expect(current).toHaveAttribute('data-rom-id', game.id)
      await expect(current).toBeFocused()
      await expect(current).toBeInViewport()
      await expect.poll(readScroll).toBe(scroll)
      expect(await classic.jsonValue(), 'No Classic page between ES-DE selection and return').toEqual([])
      expect(launches).toBe(count)
      expect(saves, 'Only the explicit Save & Exit may create a snapshot').toBe(count ? 1 : 0)
    }

    await test.step('I and Escape inspect the scrolled row in place without starting a session', async () => {
      const before = await page.evaluate(() => [performance.timeOrigin, history.length])
      await page.keyboard.press('i')
      await expect(details.getByTestId('esde-details-play')).toBeFocused()
      await expect(page).toHaveURL(shelf)
      await page.keyboard.press('Escape')
      await returned(rom, 0)
      expect(await page.evaluate(() => [performance.timeOrigin, history.length])).toEqual(before)
    })

    const saved = await test.step('Enter boots directly; Save & Exit preserves green RAM and list position', async () => {
      await play(rom, () => page.keyboard.press('Enter'), 'red', 'ESDE cold boot')
      await page.keyboard.down('x')
      try {
        await expectFrame(page, 'green', 'ESDE keyboard A')
      } finally {
        await page.keyboard.up('x')
      }
      await page.keyboard.press('Escape')
      const confirmation = await requestExit(page)
      await page.keyboard.press('Escape')
      await expect(confirmation).not.toBeAttached()
      await expect(pauseButton(page, 'Exit')).toBeFocused()
      await expect(player).toHaveAttribute('data-status', 'playing')
      expect(saves).toBe(0)
      const response = await postFromPage(page, 'states', () => pauseButton(page, 'Save & Exit').click())
      const state = await response.json()
      expect(state).toMatchObject({ core: 'fceumm', romId: rom.id, userId: rom.userId, type: 'manual' })
      await returned(rom, 1)
      return state
    })

    const snapshot = filePath(saved.fileId)
    const snapshotPath = new URL(snapshot, baseURL).pathname
    const before = await page.request.get(snapshot)
    await expect(before).toBeOK()
    const bytes = await before.body()
    expect(bytes.length).toBeGreaterThan(100)
    const reads: string[] = []
    page.on('request', request => {
      if (new URL(request.url()).pathname === snapshotPath) reads.push(request.method())
    })

    await test.step('Start fresh boots red without fetching or replacing the green snapshot', async () => {
      await expect(current.getByTestId('esde-game-resume')).toBeVisible()
      await expect(current).toHaveAccessibleDescription(/Resume/u)
      await expect(page.locator('.esde-hints > span').first()).toHaveText('Enter Resume')
      await expect(rows.last().getByTestId('esde-game-resume')).not.toBeAttached()
      await page.keyboard.press('i')
      await expect(resume).toBeFocused()
      await expect(resume).toHaveAccessibleName('Resume')
      await expect(fresh).toHaveAccessibleName('Start fresh')
      await expect(details.getByTestId('esde-details-play')).toHaveCount(0)
      expect(launches).toBe(1)
      await play(rom, () => fresh.tap(), 'red', 'ESDE start fresh')
      await page.keyboard.press('Escape')
      await exitWithoutSaving(page)
      await returned(rom, 2)
      expect(reads, 'Neither Details nor Start fresh may fetch a saved machine').toEqual([])
      const states = await page.request.get(`api/v1/roms/${rom.id}/states?type=manual`)
      expect(await states.json()).toEqual([expect.objectContaining({ id: saved.id, fileId: saved.fileId })])
      const after = await page.request.get(snapshot)
      await expect(after).toBeOK()
      expect((await after.body()).equals(bytes), 'Saved machine bytes after Start fresh').toBe(true)
    })

    await test.step('Controller confirm resumes without a Continue click; Exit returns to the same row', async () => {
      const [state] = await Promise.all([
        page.waitForResponse(snapshot, { timeout: coreTimeout }),
        play(rom, () => confirmFromPad(page), 'green', 'ESDE controller resume'),
      ])
      expect(state.ok()).toBe(true)
      expect(reads).toContain('GET')
      await page.keyboard.press('Escape')
      await exitWithoutSaving(page)
      await returned(rom, 3)
      await page.keyboard.press('ArrowUp')
      await expect(rows.nth(games.size - 3)).toHaveAttribute('aria-current', 'true')
      await page.keyboard.press('ArrowDown')
      await expect(selected).toBeFocused()
    })

    await test.step('Resume in Details restores green RAM even when the snapshot is cached', async () => {
      await page.keyboard.press('i')
      await expect(resume).toBeFocused()
      await expect(resume).toHaveAccessibleName('Resume')
      await expect(fresh).toBeEnabled()
      expect(launches).toBe(3)
      await play(rom, () => page.keyboard.press('Enter'), 'green', 'ESDE Details resume')
      await page.keyboard.press('Escape')
      await exitWithoutSaving(page)
      await returned(rom, 4)
    })

    await test.step('A failed click does not record a play; Retry boots the clicked cartridge', async () => {
      const path = filePath(other.fileId)
      await page.route(path, route => route.fulfill({ status: 503 }))
      await rows.last().click()
      await expect(player.getByRole('alert')).toBeVisible()
      expect(launches).toBe(4)
      await page.unroute(path)
      await play(other, () => page.getByTestId('esde-player-retry').click(), 'red', 'ESDE retry')
      await page.keyboard.press('Escape')
      await exitWithoutSaving(page)
      await returned(other, 5)
    })

    await test.step('Browser Back protects an unsaved session; history never replays the original tap', async () => {
      await play(rom, () => selected.tap(), 'green', 'ESDE touch resume')
      const canonical = `library/platform/nes/rom/${rom.fileName}?rom_id=${rom.id}`
      await page.keyboard.down('z')
      try {
        await expectFrame(page, 'blue', 'ESDE unsaved change before Back')
      } finally {
        await page.keyboard.up('z')
      }
      const confirmation = page.getByRole('alertdialog', { name: 'Exit game?' })
      const cancel = confirmation.getByRole('button', { name: 'Cancel' })
      await page.goBack()
      await expect(cancel).toBeFocused()
      await cancel.tap()
      await expect(confirmation).not.toBeAttached()
      await expect(page.locator('.game-overlay')).not.toBeAttached()
      await expect(page).toHaveURL(canonical)
      await expect(player).toHaveAttribute('data-status', 'playing')
      await expectFrame(page, 'blue', 'ESDE unsaved change after Cancel')
      expect(launches).toBe(6)

      await page.goBack()
      await expect(cancel).toBeFocused()
      await confirmation.getByRole('button', { name: 'Exit without saving' }).tap()
      await returned(rom, 6)
      for (const navigate of [() => page.goForward(), () => page.reload(), () => page.goto(canonical)]) {
        await navigate()
        await expect(page).toHaveURL(canonical)
        await expect(page.getByRole('button', { name: /^Continue\b/u })).toBeEnabled({ timeout: coreTimeout })
        await expect(page.getByRole('button', { name: 'Start', exact: true })).toBeEnabled()
        await expect(player).not.toBeAttached()
        await expect(page.locator('canvas#canvas')).not.toBeAttached()
        expect(launches).toBe(6)
        expect(saves).toBe(1)
      }
    })
  })
})

test('favorites and named collections retain the uploaded game after navigation and reload', async ({ page, request }) => {
  await newPlayer(page, request)
  const rom = await upload(page)
  const name = `Weekend ${randomUUID().slice(0, 8)}`
  await page.goto('library/collections')
  await page.getByRole('button', { name: 'New collection' }).click()
  const input = page.getByRole('textbox', { name: 'Collection name' })
  await input.fill(name)
  await input.press('Enter')
  const heading = page.getByRole('heading', { level: 1, name, exact: true })
  await expect(heading).toBeVisible()
  const collection = new URL(page.url())
  expect(collection.pathname).toMatch(/\/library\/collections\/[^/]+$/u)

  await page.goto('library/platform/nes')
  await card(page, rom).press('Enter')
  await expect(page).toHaveURL(`library/platform/nes/rom/${rom.fileName}?rom_id=${rom.id}`)
  const detail = new URL(page.url())
  const href = `${detail.pathname}${detail.search}`
  await postFromPage(page, 'favorites', () => page.getByRole('button', { name: 'Add to favorites' }).click())
  await expect(page.getByRole('button', { name: 'Remove from favorites' })).toBeVisible()
  await page.getByRole('button', { exact: true, name: 'Collections' }).click()
  const chooser = page.getByRole('dialog', { name: 'Collections' })
  await chooser.getByRole('button', { name: `Add to ${name}` }).click()
  await expect(chooser.getByRole('button', { name: `Remove from ${name}` })).toBeEnabled()
  const documentStart = await page.evaluate(() => performance.timeOrigin)
  await chooser.getByRole('link', { exact: true, name: 'Manage collections' }).click()
  await expect(page).toHaveURL('library/collections')
  await expect(chooser).toBeHidden()
  await expect(page.locator('#root')).not.toHaveAttribute('aria-hidden', 'true')
  const collectionLink = page.getByRole('main').getByRole('link', { name })
  await expect(collectionLink).toBeVisible()
  await expect(collectionLink).toHaveAttribute('href', collection.pathname)

  await collectionLink.click()
  await expect(page).toHaveURL(collection.href)
  await expect(heading).toBeVisible()
  expect(await page.evaluate(() => performance.timeOrigin), 'Collection navigation must stay in the SPA').toBe(
    documentStart,
  )
  await expect(card(page, rom)).toHaveAttribute('href', href)
  await page.reload()
  await expect(page).toHaveURL(collection.href)
  await expect(heading).toBeVisible()
  await expect(card(page, rom)).toBeVisible()
  await expect(card(page, rom)).toHaveAttribute('href', href)

  await page.goto('library/favorites')
  await expect(card(page, rom)).toHaveAttribute('href', href)
})
