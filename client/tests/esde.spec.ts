import { readFile, writeFile } from 'node:fs/promises'
import { basename, join } from 'node:path'
import { expect, test, type APIRequestContext, type Locator, type Page } from '@playwright/test'
import { DateTime } from 'luxon'
import type { ScraperMatches, ScraperProvider } from '../src/api/esde.ts'
import type { MountedLibrarySettings, Rom } from '../src/api/models.ts'
import type { MountedLibraryStatus } from '../src/constants/mounted-library.ts'
import { checkExport, checkMounted, file, getGame, json, mediaFile, mounted, publicContent, scraper } from './esde/artifacts.ts'
import { credentials, selectedCover, sourceCover, video } from './esde/fixture.ts'
import { installPad, nintendoPad, pressPad } from './esde/gamepad.ts'

const fixture = process.env.ESWE_ESDE_FIXTURE
test.skip(!fixture, 'Requires the disposable mounts and private HTTPS providers from tests/esde/docker.sh')

const localEnv = process.env.ESWE_ESDE_LOCAL_ENV === '1'
const configured = { screenscraper: true, thegamesdb: true }
const batch = { provider: 'thegamesdb', system: 'Famicom', missingOnly: true, assets: ['metadata', 'covers'], overwrite: [] }
const manualOnly = { scanIntervalSeconds: 0, automaticMetadata: false }
const recurring = { scanIntervalSeconds: 300, automaticMetadata: false }

test.beforeEach(async ({ page }) => {
  // Keep the private provider run offline. The blocked core exercises launch
  // recovery here; library.spec.ts plays the real cartridge with FCEUmm.
  await page.route(/^https:\/\//u, route => route.abort())
})

async function account(api: APIRequestContext, action: 'register' | 'login', username = 'Operator') {
  const response = await api.post(`api/v1/auth/${action}`, { form: { username, password: basename(fixture!) } })
  expect(response.status(), `${action} ${username}`).toBe(200)
  expect((await response.json()).user.username).toBe(username)
}

async function indexed(api: APIRequestContext, networkAllowed: boolean, settings?: MountedLibrarySettings) {
  await expect.poll(async () => json(await api.get(mounted))).toMatchObject({
    indexed: 3, running: false, networkAllowed, automaticMetadataEnabled: false, lastSuccessfulScanAt: expect.any(String),
    ...(settings && { settings }),
  })
}

async function expectScanProgress(container: Locator, activity: 'scan' | 'restore') {
  const progress = container.getByTestId('mounted-scan-progress')
  const bar = progress.getByRole('progressbar')
  await expect(progress).toContainText('Library ready')
  await expect(progress.getByRole('timer')).toHaveText(/\d+:\d{2}/u)
  await expect(bar).toBeVisible()
  if (activity === 'restore') {
    await expect(progress).toHaveAttribute('data-phase', 'media')
    await expect(progress).toContainText('Systems: 3 / 10')
    await expect(bar).toHaveAccessibleName('Loading media')
    await expect(bar).toHaveAttribute('aria-valuenow', '3')
    await expect(bar).toHaveAttribute('aria-valuemax', '10')
  } else {
    await expect(progress).toHaveAttribute('data-phase', 'roms')
    await expect(bar).toHaveAccessibleName('Reading ROMs')
    await expect(bar).toHaveAttribute('aria-valuetext', '2')
    await expect(bar).not.toHaveAttribute('aria-valuenow')
  }
}

async function scanSettings(page: Page, activity?: 'scan' | 'restore') {
  if (activity) await showRunningScan(page, activity === 'restore')
  const progress = activity === 'restore' ? 'Loading local media and BIOS…' : 'Scanning ROM folders…'
  await page.goto('library')
  await page.getByTestId('esde-toggle').click()
  await expect(page.getByTestId('esde-carousel')).toBeVisible()
  if (activity) {
    const banner = page.getByTestId('mounted-scan-status')
    await expect(banner).toContainText(progress)
    await expectScanProgress(banner, activity)
  }
  await page.getByTestId('esde-settings').click()
  const dialog = page.getByRole('dialog')
  if (activity) await expect(dialog.getByText(progress)).toBeVisible()
  await dialog.getByRole('tab', { name: 'ROM / Metadata' }).click()
  const status = dialog.getByTestId('mounted-library-status')
  await expect(status).toContainText('Indexed: 3')
  if (activity) {
    await expect(status).toContainText(progress)
    await expectScanProgress(status, activity)
  }
  return {
    status,
    scan: dialog.getByRole('button', { name: 'Scan ROM folders' }),
    cancel: dialog.getByRole('button', { name: 'Cancel scan' }),
    interval: dialog.getByRole('spinbutton', { name: 'Scan interval (seconds)' }),
    save: dialog.getByRole('button', { name: 'Save scan interval' }),
    stop: dialog.getByRole('button', { name: 'Turn off recurring scans' }),
  }
}

async function mountedAction(button: Locator, method: 'POST' | 'PATCH', path = mounted) {
  const [response] = await Promise.all([
    button.page().waitForResponse(item => item.url().endsWith(`/${path}`) && item.request().method() === method),
    button.click(),
  ])
  return response
}

async function scheduleScans(page: Page) {
  const { status, scan, cancel, interval, save } = await scanSettings(page)
  await expect(interval).toHaveValue('0')
  await expect(status).toContainText('Recurring scans: off')
  const last = status.locator('time')
  const startup = DateTime.fromISO((await last.getAttribute('datetime'))!)
  const banner = page.getByTestId('mounted-scan-status')
  const release = Promise.withResolvers<void>()
  // Delay dispatch so a concurrent status GET cannot already see the finished scan.
  await page.route(`**/${mounted}`, async route => {
    if (route.request().method() === 'POST') await release.promise
    await route.continue()
  })
  async function reopenDuringScan() {
    try {
      await expect(cancel).toBeFocused()
      await page.keyboard.press('Escape')
      await expect(page.getByRole('dialog')).toHaveCount(0)
      await expect(banner).toBeVisible()
      await expect(banner).toContainText('Scanning ROM folders…')
      await expect(banner.getByRole('timer')).toHaveCount(0)
      await expect(banner.getByRole('progressbar')).not.toHaveAttribute('aria-valuenow')
      await page.getByTestId('esde-settings').click()
      await page.getByRole('dialog').getByRole('tab', { name: 'ROM / Metadata' }).click()
      await expect(cancel).toBeEnabled()
    } finally {
      release.resolve()
    }
  }
  const [response] = await Promise.all([mountedAction(scan, 'POST'), reopenDuringScan()])
  const result = await json(response)
  expect(result).toMatchObject({ indexed: 3, running: false, settings: manualOnly })
  expect(DateTime.fromISO(result.lastSuccessfulScanAt).toMillis()).toBeGreaterThan(startup.toMillis())
  await expect(last).toHaveAttribute('datetime', result.lastSuccessfulScanAt)
  await expect(banner).toHaveCount(0)
  await expect(scan).toBeEnabled()
  await interval.fill('300')
  const saved = await mountedAction(save, 'PATCH')
  expect(saved.request().postDataJSON()).toEqual({ scanIntervalSeconds: 300 })
  expect(await json(saved)).toMatchObject({ settings: recurring })
  await expect(status).toContainText('Recurring scans: every 300 s')
}

// Hold the busy state at the UI boundary: the three-file scan normally finishes before a click.
async function showRunningScan(page: Page, restoring: boolean) {
  let running = true
  await page.route(`**/${mounted}`, async route => {
    const response = await route.fetch()
    const status = await json(response)
    if (running) {
      status.running = true
      status.restoring = restoring
      status.lastScanStartedAt = status.lastScanFinishedAt
      status.scanProgress = restoring ? { phase: 'media', processed: 3, total: 10 } : { phase: 'roms', processed: 2 }
    }
    await route.fulfill({ response, json: status })
  })
  await page.route(`**/${mounted}/cancel`, async route => {
    running = false
    await route.continue()
  })
}

test('offline setup, write-only credentials and admin guards @provision', async ({ baseURL, browser, page, request }) => {
  await account(request, 'register')
  await indexed(request, false, manualOnly)
  await json(await request.post('api/v1/preference', { data: { ui: { platforms: ['nes', 'gb'] } } }))
  const settings = await json(await request.get(`${scraper}/settings`))
  expect(settings.configured).toEqual({ screenscraper: false, thegamesdb: false })
  expect(settings.systems).toContainEqual({ system: 'Famicom', platform: 'nes' })
  const response = await request.patch(`${scraper}/settings`, {
    data: { ...credentials, provider: 'thegamesdb', language: 'en', region: 'us' },
  })
  if (localEnv) expect(await json(response, 503)).toMatchObject({ code: 'scraper-permissions' })
  else expect(await json(response)).toMatchObject({ configured, networkAllowed: false })

  const admin = await browser.newPage({ baseURL, storageState: await request.storageState() })
  try {
    await admin.route(/^https:\/\//u, route => route.abort())
    await test.step('Rescan manually, then explicitly enable recurring scans', () => scheduleScans(admin))
  } finally {
    await admin.close()
  }

  await account(page.request, 'register', 'Reader')
  for (const [method, route] of [
    ['GET', 'scraper/settings'], ['PATCH', 'scraper/settings'], ['POST', 'scraper/search'],
    ['GET', 'scraper/preview/unknown'], ['POST', 'scraper/apply'], ['POST', 'scraper/jobs'],
    ['GET', 'scraper/jobs/unknown/events'], ['GET', 'esde/diff'], ['GET', 'esde/export.zip'],
  ]) {
    const response = await page.request.fetch(`${mounted}/${route}`, { method })
    expect(await json(response, 403)).toMatchObject({ message: 'Forbidden' })
  }
  const { status, scan, cancel, interval, save, stop } = await scanSettings(page, 'scan')
  await expect(page.getByTestId('esde-tools')).toHaveCount(0)
  await expect(status).toBeVisible()
  await expect(status).toHaveAttribute('aria-busy', 'true')
  await expect(status).toContainText('Recurring scans: every 300 s')
  for (const control of [scan, cancel, interval, save, stop]) await expect(control).toHaveCount(0)
})

test('carousel Recent is private even when both accounts can find the same mounted game @provision', async ({ page }) => {
  const dialog = page.getByTestId('esde-search-dialog')
  const input = dialog.getByTestId('esde-search-input')
  const rows = dialog.getByTestId('esde-search-result')
  const status = dialog.getByTestId('esde-search-status')
  async function openRecent(count: number) {
    await page.goto('library')
    await page.getByTestId('esde-toggle').click()
    await expect(page.locator('[data-testid=esde-system][aria-current=true]')).toBeFocused()
    await page.keyboard.press('/')
    await expect(input).toBeFocused()
    await expect(input).toHaveValue('')
    await expect(status).toHaveText(`Recent · ${count}`)
  }

  await account(page.request, 'login', 'Reader')
  const shared = await getGame(page.request)
  await json(await page.request.post('api/v1/launch_records', { form: { core: 'fceumm', rom: shared.id } }))
  await openRecent(1)
  await expect(rows).toHaveAttribute('data-rom-id', shared.id)
  await expect(rows).toContainText('Amber Station')

  await page.context().clearCookies()
  await account(page.request, 'login')
  await openRecent(0)
  await expect(dialog.getByTestId('esde-search-empty')).toBeVisible()
  await expect(rows).toHaveCount(0)
  await input.fill('Amber')
  await expect(rows).toHaveAttribute('data-rom-id', shared.id)
  await input.fill('ZXQ991')
  await expect(dialog.getByTestId('esde-search-empty')).toHaveText('No games found. Try another search.')
  await expect(rows).toHaveCount(0)
  await dialog.getByTestId('esde-search-clear').click()
  await expect(status).toHaveText('Recent · 0')
  await expect(dialog.getByTestId('esde-search-empty')).toBeVisible()
  await expect(rows).toHaveCount(0)
})

test('an admin can turn off a persisted schedule and cancel a running scan after restart @scrape', async ({ page }) => {
  await account(page.request, 'login')
  await indexed(page.request, true, recurring)
  await page.setViewportSize({ width: 390, height: 844 })
  const { status, scan, interval, cancel, stop } = await scanSettings(page, 'scan')
  const automatic = page.getByRole('switch', { name: 'Automatic metadata and cover downloads' })
  await expect(status).toHaveAttribute('aria-busy', 'true')
  await expect(scan).toBeDisabled()
  await expect(interval).toHaveValue('300')
  await expect(interval).toBeEnabled()
  await expect(automatic).toBeEnabled()
  const saved = await mountedAction(stop, 'PATCH')
  expect(saved.request().postDataJSON()).toEqual(manualOnly)
  expect(await json(saved)).toMatchObject({ settings: manualOnly })
  await expect(interval).toHaveValue('0')
  await expect(automatic).not.toBeChecked()
  await expect(status).toContainText('Recurring scans: off')
  await expect(stop).toHaveCount(0)
  await expect(status).toHaveAttribute('aria-busy', 'true')
  const cancelled = await mountedAction(cancel, 'POST', `${mounted}/cancel`)
  expect(await json(cancelled)).toMatchObject({ running: false, settings: manualOnly })
  await expect(status).toHaveAttribute('aria-busy', 'false')
  await expect(status.getByTestId('mounted-scan-progress')).toHaveCount(0)
  await expect(cancel).toHaveCount(0)
  await expect(scan).toBeEnabled()
})

test('unconfigured scrapers explain provider requirements in Match and Settings @scrape', async ({ page }) => {
  await account(page.request, 'login')
  await indexed(page.request, true)
  await page.route(`**/${scraper}/settings`, async route => {
    const response = await route.fetch()
    const settings = await json(response)
    settings.configured[settings.provider] = false
    await route.fulfill({ response, json: settings })
  })
  await page.goto('library/platform/nes')
  await page.getByTestId('esde-toggle').click()
  await page.getByTestId('esde-tools').click()
  const requirements = 'ScreenScraper requires an app developer ID and password. A personal account is optional; ' +
    'provider limits apply. TheGamesDB requires an API key. Existing local media and metadata need no setup.'
  await expect(page.getByTestId('scraper-search')).toBeDisabled()
  await expect(page.getByText(`Configure this provider in Settings before scraping. ${requirements}`)).toBeVisible()
  await page.getByTestId('esde-tab-settings').click()
  await expect(page.getByText(requirements, { exact: true })).toBeVisible()
})

async function checkGamelistLayout(page: Page) {
  const stage = page.getByTestId('esde-gamelist')
  const hints = page.locator('.esde-hints > span')
  for (const size of [{ width: 390, height: 844 }, { width: 844, height: 390 }, page.viewportSize()!]) {
    await page.setViewportSize(size)
    for (const [index, action] of ['A Play', 'B Back', 'Start Menu'].entries()) {
      await expect(hints.nth(index)).toHaveText(action)
      await expect(hints.nth(index)).toBeInViewport({ ratio: 1 })
    }
    const [list, preview] = await Promise.all([
      stage.locator('.esde-list').boundingBox(), stage.locator('.esde-preview').boundingBox(),
    ])
    if (!list || !preview) throw new Error('Missing ES-DE game list or preview')
    if (size.width > size.height) {
      expect(list.x + list.width).toBeLessThanOrEqual(preview.x)
      expect(preview.width).toBeGreaterThan(list.width)
    } else {
      expect(preview.y + preview.height).toBeLessThanOrEqual(list.y)
      expect(preview.x).toBeCloseTo(list.x)
      expect(preview.width).toBeCloseTo(list.width)
    }
  }
}

async function browse(page: Page, game: Rom) {
  await page.addInitScript(installPad)
  await page.goto('library')
  await expect(page.getByTestId('esde-carousel')).toHaveCount(0)
  await page.getByTestId('esde-toggle').click()
  const system = page.locator('[data-testid=esde-system][aria-current=true]')
  await expect(page.getByTestId('esde-system')).toHaveCount(2)
  await expect(system).toBeFocused()
  const hint = page.locator('.esde-hints > span').first()
  await expect(hint).toHaveText('A Confirm')
  await expect(hint.locator('kbd')).toHaveAttribute('data-button', String(nintendoPad.confirm))
  const first = await system.getAttribute('data-platform')
  await page.keyboard.press('ArrowRight')
  await expect(system).toHaveAttribute('data-platform', first === 'nes' ? 'gb' : 'nes')
  await pressPad(page, 14)
  await expect(system).toHaveAttribute('data-platform', first!)
  await expect(system).toBeFocused()
  if (first !== 'nes') await page.keyboard.press('ArrowRight')
  await expect(system).toHaveAttribute('data-platform', 'nes')
  await pressPad(page, nintendoPad.confirm)
  await expect(page).toHaveURL('library/platform/nes')

  const current = page.locator('[data-testid=esde-game][aria-current=true]')
  await expect(page.getByTestId('esde-game')).toHaveCount(2)
  await expect(hint).toHaveText('A Play')
  await expect(current).toHaveText(/Amber Station|Zinc Harbor/u)
  if (await current.getAttribute('data-rom-id') !== game.id) await page.keyboard.press('ArrowDown')
  await expect(current).toContainText('Amber Station')
  await page.keyboard.press('ArrowDown')
  await expect(current).toContainText('Zinc Harbor')
  await pressPad(page, 12)
  await expect(current).toHaveAttribute('data-rom-id', game.id)
  await expect(page.getByTestId('esde-gamelist')).toHaveAttribute('data-view', 'detailed')
  for (const mode of ['video', 'grid', 'basic', 'detailed']) {
    if (mode === 'grid') await pressPad(page, 2)
    else await page.keyboard.press('v')
    await expect(page.getByTestId('esde-gamelist')).toHaveAttribute('data-view', mode)
    await expect(page.getByTestId('esde-theme')).toHaveAttribute('data-view', mode)
    if (mode === 'video' || mode === 'detailed') await checkGamelistLayout(page)
    await expect(current).toHaveAttribute('data-rom-id', game.id)
    await expect(current).toBeFocused()
    if (mode === 'video') {
      await expect(page.getByTestId('esde-gamelist').locator('.esde-video')).toHaveCount(0)
      await expect(page.getByTestId('esde-gamelist').locator('img.esde-image').first()).toBeVisible()
    }
  }
  await pressPad(page, nintendoPad.back)
  await expect(system).toHaveAttribute('data-platform', 'nes')
  await page.keyboard.press('Enter')
  await expect(current).toHaveAttribute('data-rom-id', game.id)
  await pressPad(page, 9)
  await expect(page.getByTestId('esde-tools')).toBeFocused()
  await pressPad(page, nintendoPad.confirm)
  await expect(page.getByTestId('scraper-search')).toBeEnabled()
}

async function submit(page: Page, id: string, path: string, status = 200) {
  const [response] = await Promise.all([page.waitForResponse(`${scraper}/${path}`), page.getByTestId(id).click()])
  return { result: await json(response, status), input: response.request().postDataJSON() }
}

async function chooseProvider(page: Page, provider: ScraperProvider) {
  await page.getByTestId('esde-tab-settings').click()
  for (const name of Object.keys(credentials)) await expect(page.locator(`input[name=${name}]`)).toHaveValue('')
  const choice = page.locator('select[name=provider]')
  const other = provider === 'screenscraper' ? 'thegamesdb' : 'screenscraper'
  // On a non-POSIX local volume, a failed change must keep the environment
  // default. The Docker gate always requires both switches to be persisted.
  await expect(choice).toHaveValue(localEnv ? provider : other)
  const next = localEnv ? other : provider
  await choice.selectOption(next)
  const [saved] = await Promise.all([
    page.waitForResponse(`${scraper}/settings`),
    page.getByTestId('scraper-settings').click(),
  ])
  expect(saved.request().method()).toBe('PATCH')
  expect(saved.request().postDataJSON()).toEqual({ provider: next, language: 'en', region: 'us' })
  if (localEnv) {
    expect(saved.status()).toBe(503)
    await expect(page.getByRole('alert')).toContainText('owner-only file permissions')
  } else {
    expect(await json(saved)).toMatchObject({ provider, networkAllowed: true, configured })
    await expect(page.getByText('Scraper settings saved.')).toBeVisible()
  }
}

async function playing(locator: Locator) {
  await expect(locator).toBeVisible()
  await expect.poll(() => locator.evaluate((element: HTMLVideoElement) => ({
    width: element.videoWidth, height: element.videoHeight, advancing: element.currentTime > 0 && !element.paused,
  }))).toEqual({ width: 32, height: 24, advancing: true })
}

async function interactiveMatch(page: Page, rom: Rom) {
  await chooseProvider(page, 'screenscraper')
  await page.getByTestId('esde-tab-match').click()
  const automatic = await submit(page, 'scraper-search', 'search')
  expect(automatic.input).toEqual({ provider: 'screenscraper', romId: rom.id })
  expect(automatic.result.candidates).toHaveLength(1)
  await page.locator('input[name=query]').fill('Harbor & Lights')
  const { result }: { result: ScraperMatches } = await submit(page, 'scraper-search', 'search')
  expect(result.existing.sort()).toEqual(['covers', 'metadata', 'screenshots'])
  const candidates = page.getByTestId('scraper-candidate')
  await expect(candidates.filter({ hasText: 'Harbor & Lights' })).toHaveCount(2)
  await candidates.filter({ hasText: 'Amber Workshop' }).click()
  await expect(page.getByTestId('scraper-details')).toContainText('Earlier edition.')
  const selected = candidates.filter({ hasText: 'Teal Workshop' })
  await selected.click()
  await expect(selected).toHaveAttribute('aria-pressed', 'true')
  await expect(page.getByTestId('scraper-details')).toContainText('Listen & play.')
  const choice = result.candidates.find(item => item.metadata.gameDeveloper === 'Teal Workshop')!
  for (const [kind, expected] of [['covers', selectedCover], ['videos', video]] as const) {
    const previewId = choice.media.find(item => item.kind === kind)?.previewId
    expect(previewId).toBeTruthy()
    const path = `${scraper}/preview/${previewId}`
    const preview = page.getByTestId(`scraper-preview-${kind}`)
    await expect(preview).toHaveAttribute('src', new URL(path, process.env.ESWE_TEST_URL + '/').href)
    expect(await (await page.request.get(path)).body()).toEqual(expected)
    if (kind === 'videos') {
      await preview.focus()
      await pressPad(page, nintendoPad.confirm)
      await playing(preview)
    } else {
      await expect.poll(() => preview.evaluate((image: HTMLImageElement) => image.naturalWidth)).toBe(8)
    }
  }
  await page.getByTestId('scraper-asset-screenshots').uncheck()
  for (const kind of ['metadata', 'covers']) {
    const overwrite = page.getByTestId(`scraper-overwrite-${kind}`)
    await expect(overwrite).not.toBeChecked()
    await overwrite.check()
  }
  const applied = await submit(page, 'scraper-apply', 'apply')
  expect(applied.input).toMatchObject({ romId: rom.id, snapshot: result.snapshot, candidateId: choice.candidateId })
  expect(applied.input.assets.sort()).toEqual(['covers', 'metadata', 'videos'])
  expect(applied.input.overwrite.sort()).toEqual(['covers', 'metadata'])
  expect(applied.result.written.sort()).toEqual(['covers', 'metadata', 'videos'])
  await expect(page.getByTestId('scraper-candidate')).toHaveCount(0)
  await checkMounted(page.request)
  expect(mediaFile(await getGame(page.request), 'screenshots')).toBe(mediaFile(rom, 'screenshots'))
  expect((await page.request.get(mediaFile(rom, 'covers'))).status()).toBe(404)
}

async function runBatch(page: Page) {
  await chooseProvider(page, 'thegamesdb')
  await page.getByTestId('esde-tab-batch').click()
  await page.locator('select[name=system]').selectOption('Famicom')
  await expect(page.getByTestId('scraper-missing-only')).toBeChecked()
  await expect(page.getByTestId('scraper-overwrite-covers')).toBeDisabled()
  const [stream, started] = await Promise.all([
    page.waitForResponse(response => response.request().resourceType() === 'eventsource'),
    submit(page, 'scraper-batch', 'jobs', 202),
  ])
  const events = `${scraper}/jobs/${started.result.jobId}/events`
  const progress = page.getByTestId('scraper-progress')
  try {
    expect(started.input).toEqual(batch)
    expect(stream.url()).toBe(new URL(events, process.env.ESWE_TEST_URL + '/').href)
    expect(stream.headers()['content-type']).toContain('text/event-stream')
    await expect(progress).toHaveAttribute('data-state', 'running')
    await expect(progress).toContainText(/Processed: [01] \/ 2/u)
    await json(await page.request.post(`${scraper}/jobs`, { data: batch }), 409)
  } finally {
    await writeFile(join(fixture!, 'control/release'), 'release')
  }
  await expect(progress).toHaveAttribute('data-state', 'completed')
  await expect(progress).toContainText('Processed: 2 / 2')
  const late = await page.request.get(events, { timeout: 5000 })
  expect(late.headers()['content-type']).toContain('text/event-stream')
  const body = await late.text()
  publicContent(body, 'Late subscriber')
  const messages = body.split(/\r?\n/u).filter(line => line.startsWith('data:')).map(line => JSON.parse(line.slice(5)))
  expect(messages).toEqual([{ state: 'completed', total: 2, processed: 2, written: 1, skipped: 1, errors: 0 }])
}

async function previewChanges(page: Page) {
  const diff = page.getByTestId('esde-diff')
  await expect(diff).toContainText('gamelists/Famicom/gamelist.xml')
  await diff.getByTestId('esde-diff-games').click()
  const preview = page.getByTestId('esde-diff-preview')
  const title = preview.locator('[data-field=gameName]').filter({ hasText: 'Amber Station' })
  await expect(title.getByTestId('esde-diff-before')).toContainText('Amber Station')
  await expect(title.getByTestId('esde-diff-after')).toContainText('Harbor & Lights')

  const rom = await getGame(page.request)
  const base = process.env.ESWE_TEST_URL + '/'
  await diff.locator('[data-change=modified] [data-testid=esde-diff-media][data-kind=covers]').click()
  const image = preview.getByTestId('esde-diff-image')
  await expect(image).toBeVisible()
  await expect.poll(() => image.evaluate((item: HTMLImageElement) => ({
    src: item.currentSrc, width: item.naturalWidth,
  }))).toEqual({ src: new URL(mediaFile(rom, 'covers'), base).href, width: 8 })
  await diff.locator('[data-testid=esde-diff-media][data-kind=videos]').click()
  const clip = preview.getByTestId('esde-diff-video')
  await clip.evaluate((item: HTMLVideoElement) => item.play())
  await playing(clip)
  expect(await clip.evaluate((item: HTMLVideoElement) => item.currentSrc)).toBe(new URL(mediaFile(rom, 'videos'), base).href)
}

test('carousel keeps mixed-input focus across a stale scroll end and a stalled frame @scrape', async ({ page }) => {
  await account(page.request, 'login')
  await indexed(page.request, true)
  await page.clock.install()
  await page.addInitScript(installPad)
  await page.goto('library')
  await page.getByTestId('esde-toggle').click()
  const systems = page.getByTestId('esde-system')
  await expect(systems).toHaveCount(2)
  await expect(systems.first()).toBeFocused()
  await page.clock.pauseAt(Date.now() + 5000)
  await page.keyboard.press('ArrowRight')
  await expect(systems.last()).toHaveAttribute('aria-current', 'true')

  // Finish an older programmatic scroll without a new pointer or wheel gesture.
  await page.locator('.esde-rail').evaluate(rail => {
    rail.scrollTo({ left: 0, behavior: 'instant' })
    rail.dispatchEvent(new Event('scrollend'))
  })
  await expect(systems.last()).toBeFocused()
  await pressPad(page, 14, 'down')
  await page.clock.runFor(16)
  await expect(systems.first()).toBeFocused()
  // Skip the intervening frames, rather than simulating a steady half-second hold.
  await page.clock.fastForward(500)
  await pressPad(page, 14, 'up')
  await page.clock.runFor(16)
  await expect(systems.first()).toHaveAttribute('aria-current', 'true')
  await expect(systems.first()).toBeFocused()

  // A continuously sampled hold must still repeat.
  await pressPad(page, 15, 'down')
  await page.clock.runFor(16)
  await expect(systems.last()).toBeFocused()
  await page.clock.runFor(450)
  await pressPad(page, 15, 'up')
  await page.clock.runFor(16)
  await expect(systems.first()).toHaveAttribute('aria-current', 'true')
  await expect(systems.first()).toBeFocused()
})

test('controller browsing, interactive match and recovery from an unavailable core @scrape', async ({ page }) => {
  const providerRequests: string[] = []
  page.on('request', request => {
    const host = new URL(request.url()).hostname
    if (/screenscraper\.fr|thegamesdb\.net/iu.test(host)) providerRequests.push(host)
  })
  await account(page.request, 'login')
  await indexed(page.request, true)
  const rom = await getGame(page.request)
  expect(rom.gameName).toBe('Amber Station')
  expect(await (await page.request.get(mediaFile(rom, 'covers'))).body()).toEqual(sourceCover)
  await test.step('Browse systems and all four modes with keyboard and Gamepad API', () => browse(page, rom))
  await test.step('Preview both media types, then explicitly replace only the chosen assets', () => interactiveMatch(page, rom))
  await page.getByTestId('esde-tools-close').click()
  await expect(page.getByRole('dialog')).toHaveCount(0)
  await test.step('Play the overlay in Video mode and recover in ES-DE when the core is offline', async () => {
    const current = page.locator('[data-testid=esde-game][aria-current=true]')
    await expect(current).toContainText('Harbor & Lights')
    await page.getByTestId('esde-view').click()
    await expect(page.getByTestId('esde-gamelist')).toHaveAttribute('data-view', 'video')
    await playing(page.getByTestId('esde-gamelist').locator('video.esde-video'))
    const href = await current.getAttribute('href')
    await page.getByTestId('esde-toggle').click()
    await expect(page.getByTestId('esde-gamelist')).toHaveCount(0)
    await expect(page.getByRole('main').locator(`a[href="${href}"]`).first()).toBeVisible()
    await page.getByTestId('esde-toggle').click()
    await expect(current).toHaveAttribute('data-rom-id', rom.id)
    const [download] = await Promise.all([
      page.waitForResponse(file(rom.fileId)),
      page.waitForRequest('**/fceumm_libretro.zip'),
      page.keyboard.press('Enter'),
    ])
    expect(download.status()).toBe(200)
    expect(new URL(page.url()).searchParams.get('rom_id')).toBe(rom.id)
    await expect(page.getByTestId('esde-player').getByRole('alert')).toBeVisible()
    await expect(page.locator('.library-layout, .launch-button, canvas#canvas')).toHaveCount(0)
    await pressPad(page, nintendoPad.back)
    await expect(page).toHaveURL('library/platform/nes')
    await expect(current).toHaveAttribute('data-rom-id', rom.id)
    await expect(current).toBeFocused()

    // Opening the link without the ES-DE activation must still offer Classic details.
    await page.goto(href!)
    await expect(page.getByRole('heading', { name: 'Harbor & Lights', level: 1 })).toBeVisible()
    await expect(page.getByTestId('esde-tools')).toBeVisible()
  })
  expect(providerRequests).toEqual([])
  publicContent(await page.evaluate(() => JSON.stringify([localStorage, sessionStorage])), 'Browser storage')
})

test('fill gaps across the system and download the desktop changes @batch', async ({ page }) => {
  await account(page.request, 'login')
  await indexed(page.request, true, manualOnly)
  await page.goto('library/platform/nes')
  await page.getByTestId('esde-toggle').click()
  await page.getByTestId('esde-tools').click()
  await test.step('Fill the other game and replay terminal SSE to a late subscriber', () => runBatch(page))
  await test.step('Download and inspect changes for the real folder, not its platform alias', async () => {
    const [response] = await Promise.all([
      page.waitForResponse(response => new URL(response.url()).pathname.endsWith('/esde/diff')),
      page.getByTestId('esde-tab-export').click(),
    ])
    expect(new URL(response.url()).searchParams.get('preview')).toBe('1')
    await json(response)
    await page.locator('select[name=system]').selectOption('Famicom')
    await previewChanges(page)
    const [download] = await Promise.all([page.waitForEvent('download'), page.getByTestId('esde-export').click()])
    expect(download.suggestedFilename()).toMatch(/\.zip$/iu)
    await checkExport(page, await readFile(await download.path()))
  })
})

for (const view of ['detailed', 'grid']) {
  test(`${view} recovers local media after startup without changing the selected game @restart`, async ({ baseURL, page }) => {
    await account(page.request, 'login')
    await indexed(page.request, false, manualOnly)
    const game = await getGame(page.request)
    const cover = new URL(mediaFile(game, 'covers'), baseURL).href
    const still = new URL(mediaFile(game, 'screenshots'), baseURL).href
    const clip = new URL(mediaFile(game, 'videos'), baseURL).href
    const attempts: string[] = []
    const recovered: string[] = []
    let restoring = true
    function duringRestore(status: MountedLibraryStatus) {
      return {
        ...status, running: true, restoring: true, lastSuccessfulScanAt: undefined, lastScanFinishedAt: undefined,
        scanProgress: { phase: 'media', processed: 0, total: 2 },
      }
    }
    const loader = '**/library/platform/nes.data'
    await page.route(loader, async route => {
      const response = await route.fetch()
      const data = await json(response)
      if (restoring) data.mountedLibrary = duringRestore(data.mountedLibrary)
      await route.fulfill({ response, json: data })
    })
    await page.route(`**/${mounted}`, async route => {
      const response = await route.fetch()
      const status = await json(response)
      await route.fulfill({ response, json: restoring ? duringRestore(status) : status })
    })
    for (const src of [cover, still, clip]) {
      await page.route(src, async route => {
        if (restoring) {
          attempts.push(src)
          await route.fulfill({ status: 404, headers: { 'cache-control': 'private, no-store' } })
        } else {
          recovered.push(src)
          await route.continue()
        }
      })
    }

    await page.goto('library/platform/nes')
    await page.getByTestId('esde-toggle').click()
    const stage = page.getByTestId('esde-gamelist')
    await expect(stage).toHaveAttribute('data-view', 'detailed')
    if (view === 'grid') {
      await page.keyboard.press('v')
      await page.keyboard.press('v')
    }
    await expect(stage).toHaveAttribute('data-view', view)
    const current = stage.locator('[data-testid=esde-game][aria-current=true]')
    await expect(current).toHaveAttribute('data-rom-id', game.id)
    await expect(page.getByTestId('mounted-scan-status')).toBeVisible()
    await expect.poll(() => attempts).toContain(view === 'grid' ? cover : clip)
    const artwork = view === 'grid' ? current.locator('.esde-cover') : stage.locator('.esde-artwork')
    await expect(artwork.locator('video')).toHaveCount(0)
    const list = await stage.locator('.esde-list').evaluateHandle(element => element)
    const top = await list.evaluate(element => element.scrollTop)
    const refreshed = page.waitForResponse(loader)
    restoring = false
    await refreshed
    await expect(page.getByTestId('mounted-scan-status')).toHaveCount(0)
    const image = artwork.locator('img.esde-image')
    await expect(image).toHaveJSProperty('currentSrc', view === 'grid' ? cover : still)
    await expect(image).toHaveJSProperty('naturalWidth', 8)
    if (view === 'detailed') {
      await playing(artwork.locator('video.esde-video'))
      expect(recovered.filter(src => src === clip)).toEqual([clip])
    } else {
      expect(recovered).toContain(cover)
      expect(recovered).not.toContain(still)
    }
    await expect(current).toHaveAttribute('data-rom-id', game.id)
    await expect(current).toBeFocused()
    expect(await list.evaluate(element => [element.isConnected, element.scrollTop])).toEqual([true, top])
  })
}

test('Detailed shows art immediately, delays live video per selection and falls back on failure @restart', async ({
  baseURL,
  page,
}) => {
  await account(page.request, 'login')
  await indexed(page.request, false, manualOnly)
  const rom = await getGame(page.request)
  const still = new URL(mediaFile(rom, 'screenshots'), baseURL).href
  const source = new URL(mediaFile(rom, 'videos'), baseURL).href
  await page.clock.install()
  await page.goto('library/platform/nes')
  await page.getByTestId('esde-toggle').click()
  const list = page.getByTestId('esde-gamelist')
  const title = list.locator('.esde-title')
  const image = list.locator('.esde-artwork img.esde-image')
  const clip = list.locator('.esde-artwork video.esde-video')
  await expect(list).toHaveAttribute('data-view', 'detailed')
  await page.keyboard.press('End')
  await expect(title).toHaveText('Zinc Harbor')
  await page.clock.pauseAt(Date.now() + 5000)

  const requests: string[] = []
  page.on('request', request => {
    if (request.url() === source) requests.push(request.url())
  })
  await page.keyboard.press('Home')
  await expect(title).toHaveText('Harbor & Lights')
  await expect(list.locator('.esde-facts')).toContainText('Teal Workshop')
  await expect(list.locator('.esde-description')).toHaveText('Listen & play.')
  await expect(image).toBeVisible()
  await expect.poll(() => image.evaluate((item: HTMLImageElement) => ({
    src: item.currentSrc, width: item.naturalWidth,
  }))).toEqual({ src: still, width: 8 })
  const artwork = await image.boundingBox()
  await page.clock.runFor(800)
  await expect(clip).toHaveCount(0)

  // Cross the first game's deadline while another row is highlighted.
  await page.keyboard.press('End')
  await expect(title).toHaveText('Zinc Harbor')
  await page.clock.runFor(400)
  await expect(clip).toHaveCount(0)
  await page.keyboard.press('Home')
  await expect(title).toHaveText('Harbor & Lights')
  await page.clock.runFor(800)
  await expect(image).toBeVisible()
  expect(requests).toEqual([])
  await page.clock.runFor(400)
  await playing(clip)
  await expect(clip).toHaveCSS('opacity', '1')
  await expect(image).toBeHidden()
  expect(await clip.evaluate((item: HTMLVideoElement) => ({
    src: item.currentSrc, muted: item.muted, inline: item.playsInline,
  }))).toEqual({ src: source, muted: true, inline: true })
  expect(await clip.boundingBox()).toEqual(artwork)
  await expect(list.locator('.esde-description')).toHaveText('Listen & play.')

  const previous = await clip.evaluateHandle((item: HTMLVideoElement) => item)
  await page.keyboard.press('End')
  await expect(title).toHaveText('Zinc Harbor')
  await expect(clip).toHaveCount(0)
  await expect.poll(() => previous.evaluate(item => item.paused)).toBe(true)
  await expect(image).toBeVisible()
  await expect(image).not.toHaveJSProperty('currentSrc', still)
  await page.clock.runFor(1200)
  await expect(clip).toHaveCount(0)

  await page.route(source, route => route.fulfill({ status: 404 }))
  const failed = page.waitForResponse(source)
  await page.keyboard.press('Home')
  await expect(title).toHaveText('Harbor & Lights')
  await page.clock.runFor(1200)
  expect((await failed).status()).toBe(404)
  await expect(clip).toHaveCount(0)
  await expect(image).toBeVisible()
  await expect(image).toHaveJSProperty('currentSrc', still)
})

test('offline restart retains the overlay and rejects outbound operations @restart', async ({ page }) => {
  const api = page.request
  await account(api, 'login')
  await indexed(api, false, manualOnly)
  expect(await json(await api.get(`${scraper}/settings`))).toMatchObject({
    configured, provider: 'thegamesdb', networkAllowed: false,
  })
  const { id: romId } = await getGame(api)
  for (const [route, data] of [
    ['search', { provider: 'screenscraper', romId }],
    ['apply', { romId, candidateId: 'expired', snapshot: 'expired', assets: ['metadata'], overwrite: [] }],
    ['jobs', batch],
  ] as const) {
    const blocked = await json(await api.post(`${scraper}/${route}`, { data }), 403)
    expect(blocked.message).toContain('disabled by server policy')
  }
  await json(await api.get(`${scraper}/preview/expired`), 403)
  await checkMounted(api)
  const zip = await api.get(`${mounted}/esde/export.zip`)
  expect(zip.headers()['content-type']).toContain('application/zip')
  await checkExport(page, await zip.body())
  const { status, interval } = await scanSettings(page, 'restore')
  await expect(status).toContainText('Recurring scans: off')
  await expect(interval).toHaveValue('0')
  await expect(interval).toHaveAccessibleDescription(/Restarts reload local media and BIOS but keep the saved index until a manual scan/u)
})
