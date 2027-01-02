import { randomUUID } from 'node:crypto'
import { basename } from 'node:path'
import { expect, test, type Locator, type Page } from '@playwright/test'
import type { RomPage } from '../src/api/models.ts'
import { file, json, mediaFile, mounted } from './esde/artifacts.ts'
import { screenshot, sourceCover } from './esde/fixture.ts'
import { installPad, nintendoPad, pressPad } from './esde/gamepad.ts'
import { systems } from './esde/systems.ts'
import { exitWithoutSaving } from './exit.ts'
import { backdrop } from './nes.ts'

const fixture = process.env.ESWE_ESDE_SYSTEMS
test.skip(!fixture, 'Requires the isolated systems catalog from tests/esde/docker.sh')

const preference = 'api/v1/preference'
const launchRecords = 'api/v1/launch_records'
const missingJapanBios = 'Missing BIOS: bios_CD_J.bin (JP)'
const coreBase = 'https://cdn.jsdelivr.net/gh/arianrhodsandlot/retroarch-emscripten-build@v1.22.2-1/retroarch/'
const geargrafx = `${coreBase}geargrafx_libretro.zip`
const dsRuntime = [
  'https://cdn.jsdelivr.net/npm/7z-wasm@1.2.0/7zz.es6.js',
  'https://cdn.jsdelivr.net/npm/7z-wasm@1.2.0/7zz.wasm',
  'https://cdn.jsdelivr.net/npm/@emulatorjs/core-desmume2015@4.2.3/desmume2015-wasm.data',
]
const coreTimeout = 60_000

test.beforeEach(async ({ page }) => {
  const form = { username: `player${randomUUID().slice(0, 8)}`, password: basename(fixture!) }
  await expect(await page.request.post('api/v1/auth/register', { form })).toBeOK()
  await expect.poll(async () => json(await page.request.get(mounted))).toMatchObject({
    running: false, networkAllowed: false, indexed: systems.length + 1, unsupported: 0, biosCount: 0,
    lastSuccessfulScanAt: expect.any(String),
  })
})

async function enableDetected(page: Page) {
  await page.goto('library')
  await page.getByTestId('esde-toggle').click()
  await page.getByTestId('esde-settings').click()
  const dialog = page.getByRole('dialog')
  for (const [id, label] of systems) {
    const option = dialog.getByTestId(`platform-option-${id}`)
    await expect(option).toHaveAccessibleName(label)
    await expect(option).toHaveAttribute('aria-checked', 'false')
    await expect(option.getByTestId(`platform-count-${id}`)).toHaveText(`Indexed: ${id === 'segacd' ? 2 : 1}`)
  }
  const enable = dialog.getByRole('button', { name: 'Enable platforms with ROMs' })
  const [response] = await Promise.all([page.waitForResponse(preference), enable.click()])
  const saved = await json(response)
  expect(saved.ui.platforms.toSorted()).toEqual(systems.map(([id]) => id).toSorted())
  for (const [id, , , core] of systems) {
    expect(saved.emulator.platform[id], id).toMatchObject({ core, rewindEnabled: false })
  }
  await expect(dialog.getByTestId('platform-option-segacd')).toBeChecked()
  await expect(enable).toBeEnabled()
  await expect.poll(() => dialog.evaluate(node => node.contains(document.activeElement))).toBe(true)
  await page.keyboard.press('Escape')
  await expect(dialog).not.toBeAttached()
  await expect(page.getByTestId('esde-system')).toHaveCount(systems.length)
}

async function watchLaunchesOffline(page: Page, baseURL: string) {
  const origin = new URL(baseURL).origin
  const attempts: string[] = []
  await page.route(url => url.origin !== origin, route => route.abort())
  page.on('request', request => {
    const url = new URL(request.url())
    const path = decodeURIComponent(url.pathname)
    if (
      path.includes('/api/v1/files/mounted/roms/') ||
      (url.origin !== origin && ['fetch', 'xhr'].includes(request.resourceType())) ||
      (request.method() === 'POST' && (path.endsWith(launchRecords) || path.endsWith(`/${mounted}`)))
    ) attempts.push(path)
  })
  return attempts
}

test('add selected indexed systems without losing existing choices or leaving Home empty', async ({ baseURL, page }) => {
  const attempts = await watchLaunchesOffline(page, baseURL!)
  await page.addInitScript(installPad)
  const original: string[] = (await json(await page.request.get(preference))).ui.platforms
  await page.goto('library')
  const open = page.getByTestId('home-add-systems')
  const dialog = page.getByTestId('indexed-systems')
  const ds = dialog.getByTestId('indexed-system-nds')
  await open.click()
  await expect(dialog.getByTestId('indexed-count-segacd')).toContainText('2')
  await expect(ds).not.toBeChecked()
  await ds.click()
  await expect(ds).toBeChecked()
  await page.keyboard.press('Escape')
  await expect(open).toBeFocused()
  expect((await json(await page.request.get(preference))).ui.platforms).toEqual(original)

  await open.press('Enter')
  await expect(ds).not.toBeChecked()
  await dialog.getByTestId('indexed-system-segacd').click()
  const [response] = await Promise.all([page.waitForResponse(preference), dialog.getByTestId('indexed-add').click()])
  const expected = [...original, 'segacd'].toSorted()
  expect((await json(response)).ui.platforms.toSorted()).toEqual(expected)
  await expect(dialog).not.toBeAttached()
  await expect(page.getByRole('main').getByRole('link').filter({ hasText: 'Signal Garden' })).toBeVisible()
  await page.getByTestId('esde-toggle').click()
  await expect(page.locator('[data-testid=esde-system][data-platform=segacd]')).toBeVisible()
  await expect(page.getByTestId('esde-system')).toHaveCount(expected.length)
  const addMore = page.getByTestId('esde-add-systems')
  for (const size of [{ width: 320, height: 568 }, { width: 568, height: 320 }, page.viewportSize()!]) {
    await page.setViewportSize(size)
    await expect(addMore).toBeInViewport({ ratio: 1 })
    await expect(addMore).toHaveText(`Add systems (${systems.length - 1})`, { useInnerText: true })
  }
  await pressPad(page, 9)
  await pressPad(page, 14)
  await expect(addMore).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await expect(dialog.getByTestId('indexed-system-segacd')).not.toBeAttached()
  await expect(dialog.getByTestId('indexed-select-all')).toBeFocused()
  await pressPad(page, 13)
  await expect(dialog.getByTestId('indexed-system-3do')).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await pressPad(page, 12)
  await pressPad(page, 12)
  await expect(dialog.getByTestId('indexed-add')).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await expect(dialog).not.toBeAttached()
  const added = page.locator('[data-testid=esde-system][data-platform="3do"]')
  await expect(added).toBeFocused()
  await expect(added).toHaveAttribute('aria-current', 'true')
  expect((await json(await page.request.get(preference))).ui.platforms.toSorted()).toEqual([...expected, '3do'].toSorted())
  expect(attempts, 'Choosing a system must not play its first game').toEqual([])

  await test.step('The first user can inspect scan settings and back out through Details without starting a scan', async () => {
    await page.getByRole('link', { name: 'Sega CD', exact: true }).click()
    const rows = page.getByTestId('esde-game')
    const selected = rows.filter({ hasText: 'Signal Garden' })
    await expect(rows.first()).toBeFocused()
    await pressPad(page, 13)
    await expect(selected).toBeFocused()
    await pressPad(page, 3)
    const details = page.getByTestId('esde-details-dialog')
    const settings = details.getByTestId('game-readiness-settings')
    await expect(settings).toBeFocused()
    await pressPad(page, nintendoPad.confirm)
    const tab = page.getByRole('tab', { name: 'ROM / Metadata' })
    await expect(tab).toHaveAttribute('aria-selected', 'true')
    await expect(tab).toBeFocused()
    const status = page.getByTestId('mounted-library-status')
    await expect(status).toBeVisible()
    await expect(page.getByRole('button', { name: 'Scan ROM folders' })).toBeVisible()
    await pressPad(page, nintendoPad.back)
    await expect(status).not.toBeAttached()
    await expect(settings).toBeFocused()
    await pressPad(page, nintendoPad.back)
    await expect(details).not.toBeAttached()
    await expect(selected).toBeFocused()
    await expect(selected).toHaveAttribute('aria-current', 'true')
    expect(attempts, 'Viewing scan settings must not scan or start a game').toEqual([])
  })
})

test('opt in to detected systems, inspect alias artwork and return from a missing regional BIOS', async ({
  baseURL, page,
}) => {
  const attempts = await watchLaunchesOffline(page, baseURL!)
  await page.addInitScript(installPad)
  expect(await json(await page.request.get('api/v1/roms')), 'Detected systems are opt-in').toMatchObject({ roms: [] })
  await enableDetected(page)
  const { roms }: RomPage = await json(await page.request.get('api/v1/roms'))
  for (const [id, label, path] of systems) {
    const system = page.locator(`[data-testid=esde-system][data-platform="${id}"]`)
    await expect(system).toHaveAccessibleName(label)
    await expect(system).toHaveAttribute('href', new URL(`library/platform/${id}`, baseURL).pathname)
    expect(roms.find(rom => rom.mountedSource?.path === path), path).toMatchObject({
      platform: id, mountedSource: { available: true },
    })
  }

  const disc = roms.find(rom => rom.gameName === 'Signal Garden')!
  expect(disc).toMatchObject({ platform: 'segacd', mountedSource: { path: 'megacdjp/Relay.chd' } })
  async function artwork(image: Locator, kind: 'covers' | 'screenshots', bytes: Buffer) {
    const path = mediaFile(disc, kind)
    await expect(image).toHaveJSProperty('currentSrc', new URL(path, baseURL).href)
    await expect(image).toHaveJSProperty('naturalWidth', 8)
    expect(await (await page.request.get(path)).body()).toEqual(bytes)
  }

  const system = page.getByRole('link', { name: 'Sega CD', exact: true })
  await system.focus()
  await expect(system).toHaveAttribute('aria-current', 'true')
  await page.keyboard.press('Enter')
  const shelf = 'library/platform/segacd'
  await expect(page).toHaveURL(shelf)
  const current = page.locator('[data-testid=esde-game][aria-current=true]')
  await expect(current).toContainText('Anchor')
  await expect(current).toBeFocused()
  await page.keyboard.press('End')
  await expect(current).toHaveAttribute('data-rom-id', disc.id)
  await expect(page.locator('.esde-title')).toHaveText('Signal Garden')
  await expect(page.locator('.esde-description')).toHaveText('Western observation deck.')
  await artwork(page.locator('.esde-artwork img.esde-image'), 'screenshots', screenshot)

  const readiness = page.getByTestId('esde-readiness')
  await expect(readiness).toHaveAttribute('data-blocked', 'true')
  await expect(readiness).toHaveText(missingJapanBios)
  await expect(readiness).toBeInViewport()
  await expect(page.locator('.esde-hints > span').first()).toHaveText('A Unavailable')
  await expect(current).toHaveAccessibleDescription(missingJapanBios)
  await expect(current.getByTestId('esde-game-readiness')).toBeVisible()
  await pressPad(page, 3)
  const details = page.getByTestId('esde-details-dialog')
  await expect(details.getByTestId('game-readiness')).toContainText('bios_CD_J.bin')
  await expect(details.getByTestId('game-readiness')).toContainText('Ask your administrator')
  await expect(details.getByTestId('game-readiness-settings')).not.toBeAttached()
  await expect(details).not.toContainText(/bios_CD_[EU]\.bin/u)
  for (const action of ['play', 'resume', 'fresh']) {
    await expect(details.getByTestId(`esde-details-${action}`)).not.toBeAttached()
  }
  await expect(details.getByTestId('esde-details-back')).toBeVisible()
  await pressPad(page, nintendoPad.back)
  await expect(current).toBeFocused()
  await expect(current).toHaveAttribute('data-rom-id', disc.id)

  await page.keyboard.press('Enter')
  const player = page.getByTestId('esde-player')
  await expect(player).toHaveAttribute('data-rom-id', disc.id)
  await expect(player).toHaveAttribute('data-status', 'error')
  await expect(player).toContainText('bios_CD_J.bin')
  await expect(player).not.toContainText(/bios_CD_[EU]\.bin/u)
  const checkAgain = player.getByTestId('esde-player-retry')
  await expect(checkAgain).toBeFocused()
  await expect(checkAgain).toHaveAccessibleName('Check again')
  await expect(checkAgain).toHaveAccessibleDescription(/does not rescan folders/u)
  await expect(player.getByTestId('esde-player-check-help')).toBeVisible()
  await Promise.all([
    page.waitForResponse(response => new URL(response.url()).searchParams.get('rom_id') === disc.id),
    pressPad(page, nintendoPad.confirm),
  ])
  await expect(player.getByRole('alert')).toContainText('bios_CD_J.bin')
  await page.keyboard.press('Escape')
  await expect(page).toHaveURL(shelf)
  await expect(current).toHaveAttribute('data-rom-id', disc.id)
  await expect(current).toBeFocused()

  await page.getByTestId('esde-toggle').click()
  const main = page.getByRole('main')
  for (const [id, label] of systems) {
    const href = new URL(`library/platform/${id}`, baseURL).pathname
    await expect(page.locator(`.sidebar-link[href="${href}"]`)).toHaveAttribute('title', label)
  }
  const card = main.getByRole('link').filter({ hasText: 'Signal Garden' })
  await artwork(card.getByRole('img', { name: 'Signal Garden' }), 'covers', sourceCover)
  await card.click()
  await expect(main.getByRole('heading', { level: 1 })).toHaveText('Signal Garden')
  await expect(main.getByRole('alert').filter({ hasText: 'bios_CD_J.bin' }).first()).toBeVisible()
  await expect(page.locator('.launch-button, canvas#canvas')).not.toBeAttached()
  await page.locator('.sidebar-link[title="PC Engine CD"]').click()
  await expect(page).toHaveURL('library/platform/pcenginecd')
  await main.getByRole('link').filter({ hasText: 'Beacon' }).click()
  await expect(main.getByRole('alert').filter({ hasText: 'syscard3.pce' }).first()).toBeVisible()
  await expect(page.locator('.launch-button, canvas#canvas')).not.toBeAttached()
  expect(attempts, 'Checking missing firmware must not scan, fetch a ROM or core, or record a play').toEqual([])
  expect(await json(await page.request.get(launchRecords))).toMatchObject({ roms: [] })
})

async function browseDiscs(page: Page, baseURL: string, entry: 'carousel' | 'shelf' | 'phone') {
  const attempts = await watchLaunchesOffline(page, baseURL)
  if (entry !== 'phone') await page.addInitScript(installPad)
  await json(await page.request.post(preference, { data: { ui: { platforms: ['arduboy', 'segacd'] } } }))
  await page.goto(entry === 'carousel' ? 'library' : 'library/platform/segacd')
  const toggle = page.getByTestId('esde-toggle')
  if (entry === 'phone') await toggle.tap()
  else await toggle.click()
  await expect(page.locator('.esde-choice[aria-current=true]')).toBeFocused()
  return attempts
}

test('carousel Find retains system, query and second result after a blocked launch', async ({ baseURL, page }) => {
  const attempts = await browseDiscs(page, baseURL!, 'carousel')
  const dialog = page.getByTestId('esde-search-dialog')
  const input = dialog.getByTestId('esde-search-input')
  const system = dialog.getByTestId('esde-search-system')
  const rows = dialog.getByTestId('esde-search-result')
  await pressPad(page, 8)
  await input.fill('a')
  await expect(rows).toHaveCount(3)
  await expect(rows.filter({ hasText: 'Lamp' })).toHaveAttribute('data-platform', 'arduboy')
  await pressPad(page, 15)
  await expect(system).toBeFocused()
  await expect(system).toHaveValue('')
  await pressPad(page, 14)
  await expect(system).toHaveValue('segacd')
  await expect(rows).toHaveCount(2)
  await expect(rows.first()).toContainText('Anchor')
  await expect(rows.last()).toContainText('Signal Garden')
  await pressPad(page, 13)
  await expect(rows.first()).toBeFocused()
  await pressPad(page, 13)
  await expect(rows.last()).toBeFocused()
  await expect(rows.last()).toHaveAccessibleName(`Signal Garden · Sega CD · ${missingJapanBios}`)
  await expect(rows.last().getByTestId('esde-search-readiness')).toHaveText(missingJapanBios)
  const selected = await rows.last().getAttribute('data-rom-id')
  await pressPad(page, nintendoPad.confirm)
  const player = page.getByTestId('esde-player')
  await expect(player).toHaveAttribute('data-rom-id', selected!)
  await expect(player.getByRole('alert')).toContainText('bios_CD_J.bin')
  await pressPad(page, nintendoPad.back)
  await expect(input).toHaveValue('a')
  await expect(system).toHaveValue('segacd')
  await expect(rows).toHaveCount(2)
  await expect(rows.last()).toHaveAttribute('data-rom-id', selected!)
  await expect(rows.last()).toBeFocused()
  expect(attempts).toEqual([])
})

test('platform Find accepts controller typing and remembers the displayed title initial', async ({ baseURL, page }) => {
  const attempts = await browseDiscs(page, baseURL!, 'shelf')
  const input = page.getByTestId('esde-find-input')
  const current = page.locator('[data-testid=esde-game][aria-current=true]')
  await pressPad(page, 8)
  await expect(input).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await expect(page.locator('[data-testid=esde-search-key][data-key=A]')).toBeFocused()
  for (let i = 0; i < 4; i++) await pressPad(page, 15)
  await expect(page.locator('[data-testid=esde-search-key][data-key=E]')).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await expect(input).toHaveValue('E')
  await pressPad(page, nintendoPad.back)
  await expect(input).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await expect(page.getByTestId('esde-game')).toHaveCount(1)
  await expect(current).toContainText('Signal Garden')
  await expect(current).toBeFocused()
  expect(new URL(page.url()).searchParams.get('filter')).toBe('E')

  // Signal Garden is Relay.chd on disk; a filename-only jump would miss it.
  await pressPad(page, 8)
  await input.fill('')
  await page.getByTestId('esde-find-initial').selectOption('S')
  await page.getByTestId('esde-find-sort').selectOption('title')
  await page.getByTestId('esde-find-apply').click()
  await expect(page).toHaveURL(url => url.searchParams.get('initial') === 'S' && url.searchParams.get('sort') === 'title')
  const shelf = page.url()
  expect(new URL(shelf).searchParams.has('filter')).toBe(false)
  await expect(page.getByTestId('esde-game')).toHaveCount(1)
  await expect(current).toContainText('Signal Garden')
  await pressPad(page, nintendoPad.back)
  await expect(page.locator('[data-testid=esde-system][data-platform=segacd]')).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await expect(page).toHaveURL(shelf)
  await expect(current).toContainText('Signal Garden')
  await expect(current).toBeFocused()

  await test.step('Classic retains the title filter and can recover from a letter with no games', async () => {
    await page.getByTestId('esde-toggle').click()
    const initial = page.getByTestId('classic-initial')
    const sort = page.getByTestId('classic-sort')
    await expect(initial).toHaveValue('S')
    await expect(sort).toHaveValue('title')
    const cards = page.locator('main .game-entry')
    await expect(cards).toHaveCount(1)
    await expect(cards).toContainText('Signal Garden')
    await initial.selectOption('Z')
    await expect(page.getByText('No games match this filter.')).toBeVisible()
    await expect(initial).toHaveValue('Z')
    await expect(sort).toHaveValue('title')
    await page.getByTestId('classic-direction').click()
    await expect(page).toHaveURL(url => url.searchParams.get('direction') === 'desc')
    await page.getByTestId('classic-clear-initial').click()
    await expect(initial).toHaveValue('')
    await expect(cards).toContainText(['Signal Garden', 'Anchor'])
    expect(Object.fromEntries(new URL(page.url()).searchParams)).toEqual({ sort: 'title', direction: 'desc' })
    await page.getByTestId('esde-toggle').click()
    await expect(page.getByTestId('esde-game')).toContainText(['Signal Garden', 'Anchor'])
  })
  expect(attempts).toEqual([])
})

test.describe('Classic on a phone', () => {
  test.use({ hasTouch: true, isMobile: true, viewport: { width: 390, height: 844 } })

  test('the first game fits before scrolling and device details leave filtering usable', async ({ baseURL, page }) => {
    const attempts = await watchLaunchesOffline(page, baseURL!)
    await json(await page.request.post(preference, { data: { ui: { platforms: ['segacd'] } } }))
    await page.goto('library/platform/segacd?sort=title')
    const cards = page.locator('main .game-entry')
    const info = page.getByTestId('classic-platform-info')
    const details = page.getByTestId('classic-platform-details')
    await expect(cards).toHaveCount(2)
    await expect(cards.first()).toBeInViewport({ ratio: 1 })
    await expect(info).toHaveAttribute('aria-expanded', 'false')
    await expect(details).toBeHidden()
    await info.tap()
    await expect(info).toHaveAttribute('aria-expanded', 'true')
    await expect(details).toBeVisible()
    await expect(details).toContainText('Sega')
    await info.tap()
    await expect(info).toHaveAttribute('aria-expanded', 'false')
    await expect(details).toBeHidden()
    await page.locator('#platform-game-search').fill('Signal')
    await expect(cards).toHaveCount(1)
    await expect(cards).toContainText('Signal Garden')
    await expect(cards).toBeInViewport({ ratio: 1 })
    await expect(page.getByTestId('classic-sort')).toHaveValue('title')
    expect(attempts).toEqual([])
  })
})

test.describe('ES-DE media on a small phone', () => {
  test.use({ hasTouch: true, isMobile: true, viewport: { width: 320, height: 568 } })

  test('tap artwork, browse full-screen images and return to the same row without playing', async ({ baseURL, page }) => {
    const attempts = await browseDiscs(page, baseURL!, 'phone')
    const { roms }: RomPage = await json(await page.request.get('api/v1/roms'))
    const disc = roms.find(rom => rom.gameName === 'Signal Garden')!
    const still = new URL(mediaFile(disc, 'screenshots'), baseURL).href
    const cover = new URL(mediaFile(disc, 'covers'), baseURL).href
    const current = page.locator('[data-testid=esde-game][aria-current=true]')
    await expect(current).toContainText('Anchor')
    await expect(page.locator('.esde-hints')).toBeHidden()
    await expect(page.getByTestId('esde-media')).not.toBeAttached()
    await page.locator(`[data-testid=esde-details][data-rom-id="${disc.id}"]`).tap()
    await page.getByTestId('esde-details-back').tap()
    await expect(current).toHaveAttribute('data-rom-id', disc.id)
    const preview = page.getByTestId('esde-preview-media')
    await expect(preview).toBeInViewport({ ratio: 1 })
    await expect(preview.locator('img.esde-image')).toHaveJSProperty('currentSrc', still)
    await preview.tap()
    const dialog = page.getByTestId('esde-media-dialog')
    const item = dialog.getByTestId('esde-media-item')
    const close = dialog.getByTestId('esde-media-close')
    await expect.poll(() => dialog.boundingBox()).toEqual({ x: 0, y: 0, ...page.viewportSize() })
    await expect(item).toHaveJSProperty('currentSrc', still)
    await expect(item).toHaveJSProperty('naturalWidth', 8)
    await expect(close).toBeInViewport({ ratio: 1 })
    await dialog.getByTestId('esde-media-next').tap()
    await expect(item).toHaveJSProperty('currentSrc', cover)
    await expect(item).toHaveJSProperty('naturalWidth', 8)
    await page.setViewportSize({ width: 568, height: 320 })
    await expect.poll(() => dialog.boundingBox()).toEqual({ x: 0, y: 0, ...page.viewportSize() })
    await expect(close).toBeInViewport({ ratio: 1 })
    await expect(item).toBeInViewport({ ratio: 1 })
    await dialog.getByTestId('esde-media-previous').tap()
    await expect(item).toHaveJSProperty('currentSrc', still)
    await close.tap()
    await expect(dialog).not.toBeAttached()
    await expect(current).toHaveAttribute('data-rom-id', disc.id)
    await expect(preview).toBeFocused()
    await expect(current).toBeInViewport()
    expect(attempts, 'Viewing images must not request a game, core or launch record').toEqual([])
    expect(await json(await page.request.get(launchRecords))).toMatchObject({ roms: [] })
  })
})

test('Geargrafx runs an original mounted SuperGrafx program in ES-DE and Classic', async ({ baseURL, page }) => {
  const origin = new URL(baseURL!).origin
  await page.route(url => url.origin !== origin && url.href !== geargrafx, route => route.abort())
  await json(await page.request.post(preference, { data: { ui: { platforms: ['nes', 'supergrafx'] } } }))
  const { roms }: RomPage = await json(await page.request.get('api/v1/roms'))
  const [game] = roms
  expect(game).toMatchObject({ fileName: 'Pulse.sgx', platform: 'supergrafx' })

  const add = page.getByRole('button', { name: 'Add', exact: true })
  await page.goto('library/platform/nes')
  await expect(add.first()).toBeVisible()
  const shelf = 'library/platform/supergrafx'
  await page.locator('.sidebar-link[title="SuperGrafx"]').click()
  await expect(page).toHaveURL(shelf)
  await expect(add).toHaveCount(0)

  async function framesAndExit(mode: string, count: number) {
    const canvas = page.locator('canvas#canvas')
    await expect(canvas).toHaveCSS('opacity', '1', { timeout: coreTimeout })
    for (const color of ['red', 'green']) {
      const path = test.info().outputPath(`${mode}-${color}.png`)
      await expect.poll(async () => backdrop(page, await canvas.screenshot({ path })), {
        message: `${mode}: Geargrafx must render the ${color} phase of Pulse.sgx`,
        intervals: [100, 175, 250],
      }).toBe(color)
    }
    await expect.poll(async () => json(await page.request.get(launchRecords))).toMatchObject({
      roms: [{ id: game.id, core: 'geargrafx', count }],
    })
    await page.keyboard.press('Escape')
    await exitWithoutSaving(page)
    await expect(canvas).not.toBeAttached()
  }

  await page.getByTestId('esde-toggle').click()
  const current = page.getByTestId('esde-game')
  await expect(current).toHaveAttribute('data-rom-id', game.id)
  await expect(current).toBeFocused()
  const [core, download] = await Promise.all([
    page.waitForResponse(geargrafx, { timeout: coreTimeout }),
    page.waitForResponse(file(game.fileId), { timeout: coreTimeout }),
    page.keyboard.press('Enter'),
  ])
  expect(core.status(), 'Geargrafx archive').toBe(200)
  expect(download.status(), 'Mounted HuCard').toBe(200)
  await expect(page.getByTestId('esde-player')).toHaveAttribute('data-status', 'playing', { timeout: coreTimeout })
  await framesAndExit('ES-DE', 1)
  await expect(page).toHaveURL(shelf)
  await expect(current).toHaveAttribute('data-rom-id', game.id)
  await expect(current).toBeFocused()

  await page.getByTestId('esde-toggle').click()
  await page.getByRole('main').getByRole('link').filter({ hasText: 'Pulse' }).click()
  await expect(page).toHaveURL(`${shelf}/rom/Pulse.sgx?rom_id=${game.id}`)
  await page.getByRole('button', { name: 'Start', exact: true }).click({ timeout: coreTimeout })
  await framesAndExit('Classic', 2)
  await expect(page.getByRole('heading', { level: 1, name: 'Pulse' })).toBeVisible()
})

async function expectScreens(canvas: Locator, top: 'red' | 'blue', bottom: 'green' | 'magenta') {
  const path = test.info().outputPath(`ds-${top}-${bottom}.png`)
  await expect.poll(async () => {
    const frame = await canvas.screenshot({ path })
    return canvas.page().evaluate(async png => {
      const image = await createImageBitmap(new Blob([Uint8Array.fromBase64(png)], { type: 'image/png' }))
      const ctx = new OffscreenCanvas(1, 2).getContext('2d')!
      // Sample both screens in one composited frame, away from the stylus cursor.
      for (const row of [0, 1]) {
        ctx.drawImage(image, image.width * 0.65, image.height * (0.25 + row / 2), 8, 8, 0, row, 1, 1)
      }
      image.close()
      function color(row: number) {
        const [r, g, b] = ctx.getImageData(0, row, 1, 1).data
        if (r > 180 && g < 70 && b < 70) return 'red'
        if (r < 70 && g > 180 && b < 70) return 'green'
        if (r < 70 && g < 70 && b > 180) return 'blue'
        if (r > 180 && g < 70 && b > 180) return 'magenta'
        return `rgb(${r}, ${g}, ${b})`
      }
      return { top: color(0), bottom: color(1) }
    }, frame.toString('base64'))
  }).toEqual({ top, bottom })
}

test('Classic discards a rejected DS launch and retries with fresh content without phantom plays', async ({
  baseURL, page,
}) => {
  const origin = new URL(baseURL!).origin
  await page.route(url => url.origin !== origin && !dsRuntime.includes(url.href), route => route.abort())
  const data = { ui: { platforms: ['nds'] }, input: { keyboardMapping: { input_player1_a: 'x' } } }
  await json(await page.request.post(preference, { data }))
  const { roms: [game] }: RomPage = await json(await page.request.get('api/v1/roms'))
  const errors: string[] = []
  const plays: string[] = []
  page.on('pageerror', error => errors.push(error.message))
  page.on('request', request => {
    if (request.method() === 'POST' && request.url().endsWith(launchRecords)) plays.push(request.url())
  })
  // The transport succeeds; only the actual core can reject this truncated cartridge at Start.
  await page.route(file(game.fileId), async route => {
    const bytes = await (await route.fetch()).body()
    await route.fulfill({ contentType: 'application/octet-stream', body: bytes.subarray(0, 96).fill(0) })
  }, { times: 1 })
  const shelf = 'library/platform/nds'
  await page.goto(`${shelf}/rom/${game.fileName}?rom_id=${game.id}`)
  const start = page.getByRole('button', { name: 'Start', exact: true })
  await start.click({ timeout: coreTimeout })
  const alert = page.getByRole('alert').filter({ hasText: 'Failed to load the emulator.' })
  const retry = alert.getByRole('button', { name: 'Retry' })
  await expect(retry).toBeFocused()
  await expect(alert.getByRole('link', { name: 'Back' })).toHaveAttribute('href', new URL(shelf, baseURL).pathname)
  const canvas = page.locator('canvas#canvas')
  await expect(canvas).not.toBeAttached()
  await expect(page.locator('body')).not.toHaveClass(/\boverflow-hidden\b/u)
  expect(plays).toEqual([])
  expect(await json(await page.request.get(launchRecords))).toMatchObject({ roms: [] })
  expect(errors).toEqual([])

  await Promise.all([page.waitForResponse(file(game.fileId)), retry.press('Enter')])
  await start.click({ timeout: coreTimeout })
  await expectScreens(canvas, 'red', 'green')
  await expect.poll(async () => json(await page.request.get(launchRecords))).toMatchObject({
    roms: [{ id: game.id, core: 'desmume2015', count: 1 }],
  })
  await page.mouse.move(80, 60)
  const controls = page.getByRole('toolbar').filter({ hasText: 'Tap or click the lower screen to use the stylus.' })
  await expect(controls).toBeVisible()
  await expect(controls.locator('kbd')).toHaveCount(0)
  await controls.getByTitle('Exit', { exact: true }).click()
  const confirmation = page.getByRole('alertdialog', { name: 'Exit game?' })
  await confirmation.getByRole('button', { name: 'Cancel' }).click()
  await expect(confirmation).not.toBeAttached()
  await expectScreens(canvas, 'red', 'green')
  await page.mouse.move(95, 60)
  await controls.getByTitle('Pause').click()
  await exitWithoutSaving(page)
  await expect(canvas).not.toBeAttached()
  expect(await json(await page.request.get(`api/v1/roms/${game.id}/states?type=manual`))).toEqual([])
  expect(errors).toEqual([])
})

test('VICE shows only the keyboard shortcuts the player bound', async ({ baseURL, page }) => {
  const origin = new URL(baseURL!).origin
  const core = `${coreBase}vice_x64sc_libretro.zip`
  await page.route(url => url.origin !== origin && url.href !== core, route => route.abort())
  const data = { ui: { platforms: ['c64'] }, input: { keyboardMapping: { input_player1_b: 'v', $pause: 'escape' } } }
  await json(await page.request.post(preference, { data }))
  const { roms: [game] }: RomPage = await json(await page.request.get('api/v1/roms'))
  await page.goto(`library/platform/c64/rom/${game.fileName}?rom_id=${game.id}`)
  await page.getByRole('button', { name: 'Start', exact: true }).click({ timeout: coreTimeout })
  await expect(page.locator('canvas#canvas')).toHaveCSS('opacity', '1', { timeout: coreTimeout })
  await page.keyboard.press('Escape')
  const overlay = page.locator('.game-overlay')
  await expect(overlay.locator('kbd')).toHaveText(['V', 'Escape'])
  await expect(overlay).toContainText('Fire / type')
  await exitWithoutSaving(page)
  await expect(page.locator('canvas#canvas')).not.toBeAttached()
})

test.describe('EmulatorJS on a phone', () => {
  test.use({ hasTouch: true, isMobile: true, viewport: { width: 390, height: 844 } })

  test('DeSmuME 2015 routes keyboard and stylus input to separate DS screens', async ({ baseURL, page }) => {
    const origin = new URL(baseURL!).origin
    await page.route(url => url.origin !== origin && !dsRuntime.includes(url.href), route => route.abort())
    await json(await page.request.post(preference, { data: { ui: { platforms: ['nds'] } } }))
    const { roms: [game] }: RomPage = await json(await page.request.get('api/v1/roms'))
    expect(game).toMatchObject({ fileName: 'Screens.nds', platform: 'nds' })
    const shelf = 'library/platform/nds'
    await page.goto(shelf)
    await page.getByTestId('esde-toggle').tap()
    const row = page.getByTestId('esde-game')
    await expect(row).toHaveAttribute('data-rom-id', game.id)
    const [responses] = await Promise.all([
      Promise.all([...dsRuntime, file(game.fileId)].map(url => page.waitForResponse(url, { timeout: coreTimeout }))),
      row.tap(),
    ])
    for (const response of responses) expect(response.status(), response.url()).toBe(200)
    await expect(page.getByTestId('esde-player')).toHaveAttribute('data-status', 'playing', { timeout: coreTimeout })
    const canvas = page.locator('canvas#canvas')
    await expect(canvas).toHaveAttribute('data-ds-screen', 'controls')
    await expectScreens(canvas, 'red', 'green')
    await page.keyboard.down('x')
    try {
      await expectScreens(canvas, 'blue', 'green')
    } finally {
      await page.keyboard.up('x')
    }
    await expectScreens(canvas, 'red', 'green')

    const box = await canvas.boundingBox()
    if (!box) throw new Error('Missing DS touchscreen')
    const pen = { x: box.x + box.width * 0.35, y: box.y + box.height * 0.75 }
    const session = await page.context().newCDPSession(page)
    await session.send('Input.dispatchTouchEvent', { type: 'touchStart', touchPoints: [pen] })
    try {
      await expectScreens(canvas, 'red', 'magenta')
    } finally {
      await session.send('Input.dispatchTouchEvent', { type: 'touchEnd', touchPoints: [] })
    }
    await expectScreens(canvas, 'red', 'green')
    expect(await json(await page.request.get(launchRecords))).toMatchObject({
      roms: [{ id: game.id, core: 'desmume2015', count: 1 }],
    })
    await page.getByTestId('touch-pause').tap()
    await exitWithoutSaving(page, 'tap')
    await expect(page).toHaveURL(shelf)
    await expect(canvas).not.toBeAttached()
    await expect(row).toBeFocused()
  })
})
