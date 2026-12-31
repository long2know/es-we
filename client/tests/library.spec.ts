import { randomUUID } from 'node:crypto'
import { expect, test, type APIRequestContext, type Page, type Response as BrowserResponse } from '@playwright/test'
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

async function postFromPage(page: Page, endpoint: string, action: () => Promise<void>) {
  const [response] = await Promise.all([page.waitForResponse(`api/v1/${endpoint}`, { timeout: 30_000 }), action()])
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
    await expect(page.getByRole('button', { exact: true, name: 'Resume' })).toBeVisible()
    const response = await postFromPage(page, 'states', () =>
      page.getByRole('button', { exact: true, name: 'Save & Exit' }).click(),
    )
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
      await next.keyboard.press('Escape')
      await next.getByRole('button', { exact: true, name: 'Exit' }).click()
      await expect(next.locator('canvas#canvas')).not.toBeAttached()
    })
  } finally {
    await fresh.close()
  }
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
