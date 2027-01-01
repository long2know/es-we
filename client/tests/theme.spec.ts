import { randomUUID } from 'node:crypto'
import { buffer } from 'node:stream/consumers'
import { expect, test, type Locator, type Page } from '@playwright/test'
import { sourceCover, video } from './esde/fixture.ts'
import { createPaletteCartridge } from './nes.ts'

const layout = `<theme>
  <variables><highlight>00E5B8</highlight></variables>
  <include>./decoration.xml</include>
  <view name="system">
    <carousel name="systems">
      <pos>0.5 0.5</pos><size>0.94 0.6</size><origin>0.5 0.5</origin>
      <color>071E39CC</color><textSelectedColor>\${highlight}</textSelectedColor>
    </carousel>
    <text name="label"><text>Play &amp; explore</text><pos>0.08 0.045</pos></text>
  </view>
  <view name="gamelist">
    <textlist name="games">
      <pos>0.05 0.1</pos><size>0.38 0.8</size><primaryColor>FEFEFE</primaryColor>
      <selectorColor>114477</selectorColor><selectedColor>FFF2CD</selectedColor>
    </textlist>
    <text name="heading">
      <metadata>name</metadata><pos>0.7 0.15</pos><origin>0.5 0.5</origin><size>0.36 0.1</size>
      <fontSize>0.04</fontSize><color>\${highlight}66</color><letterCase>uppercase</letterCase>
    </text>
    <video name="preview">
      <path>./preview.webm</path><defaultImage>./tile.png</defaultImage>
      <pos>0.52 0.4</pos><maxSize>0.36 0.4</maxSize>
    </video>
  </view>
  <view name="video">
    <textlist name="games"><pos>0.57 0.1</pos></textlist>
    <video name="preview"><pos>0.05 0.4</pos></video>
  </view>
  <variant name="all">
    <aspectRatio name="4:3, 5:4">
      <view name="gamelist"><text name="heading"><pos>0.7 0.3</pos></text></view>
    </aspectRatio>
  </variant>
</theme>`

function file(name: string, xml: string) {
  return { name, mimeType: name.endsWith('.xml') ? 'application/xml' : 'application/json', buffer: Buffer.from(xml) }
}

async function download(page: Page, format: 'xml' | 'json') {
  const [file] = await Promise.all([
    page.waitForEvent('download'),
    page.getByTestId(`esde-theme-${format}`).click(),
  ])
  expect(file.suggestedFilename()).toBe(`theme.${format}`)
  return (await buffer(await file.createReadStream())).toString('utf8')
}

function bounds(locator: Locator) {
  return locator.evaluate((element) => {
    const stage = element.closest('.esde-stage')?.getBoundingClientRect()
    if (!stage) throw new Error('Missing ES-DE stage')
    const box = element.getBoundingClientRect()
    return [
      (box.x - stage.x) / stage.width,
      (box.y - stage.y) / stage.height,
      box.width / stage.width,
      box.height / stage.height,
    ].map((value) => Math.round(value * 100))
  })
}

test.beforeEach(async ({ baseURL, page, request }) => {
  if (!baseURL) throw new Error('Set ESWE_TEST_URL to a disposable deployment with registration and uploads enabled')
  const form = { username: `theme${randomUUID().slice(0, 8)}`, password: `Play-${randomUUID()}` }
  expect((await request.post('api/v1/auth/register', { form })).status()).toBe(200)
  expect((await page.request.post('api/v1/auth/login', { form })).status()).toBe(200)
  const upload = await page.request.post('api/v1/roms', {
    multipart: {
      platform: 'nes',
      file: { name: 'Lumen.nes', mimeType: 'application/octet-stream', buffer: createPaletteCartridge() },
    },
  })
  expect(await upload.json()).toMatchObject({ platform: 'nes', fileName: 'Lumen.nes' })
  await page.setViewportSize({ width: 1280, height: 720 })
  await page.goto('library')
  await page.getByTestId('esde-toggle').filter({ visible: true }).first().click()
  await expect(page.getByTestId('esde-theme')).toHaveAttribute('data-theme-name', 'afterglow')
  await page.getByTestId('esde-theme-button').click()
})

test('ES-DE XML renders local media, converts to JSON and merges aspect overrides into the selected game', async ({ page }) => {
  const theme = page.getByTestId('esde-theme')
  const input = page.getByTestId('esde-theme-files')
  const tile = { name: 'tile.png', mimeType: 'image/png', buffer: sourceCover }
  const clip = { name: 'preview.webm', mimeType: 'video/webm', buffer: video }
  const decoration = `<theme><view name="system, gamelist"><image name="tile">
    <pos>0.9 0.04</pos><cropSize>0.06 0.08</cropSize><path>./tile.png</path>
  </image></view></theme>`
  await input.setInputFiles([file('theme.xml', layout), file('decoration.xml', decoration), tile, clip])
  await expect(theme).toHaveAttribute('data-theme-name', 'custom')
  await expect(theme.locator('[data-esde-element="label"]')).toHaveText('Play & explore')
  const image = theme.locator('img[data-esde-element="tile"]')
  await expect(image).toHaveAttribute('src', /^blob:/u)
  await expect.poll(() => image.evaluate((node: HTMLImageElement) => node.naturalWidth)).toBe(8)
  await expect(image).toHaveCSS('object-fit', 'cover')
  await expect.poll(() => bounds(theme.locator('.esde-rail'))).toEqual([3, 20, 94, 60])
  await expect(theme.locator('.esde-rail')).toHaveCSS('background-color', 'rgba(7, 30, 57, 0.8)')
  const json = await download(page, 'json')
  expect(JSON.parse(json).views).toContainEqual(expect.objectContaining({
    names: ['gamelist'],
    elements: expect.arrayContaining([expect.objectContaining({
      name: 'heading', pos: [0.7, 0.15], color: '#00E5B866', fontSize: 0.04,
    })]),
  }))
  const xml = await download(page, 'xml')
  expect(xml).toContain('<text>Play &amp; explore</text>')
  expect(xml).toContain('<aspectRatio name="4:3, 5:4">')
  expect(xml).not.toContain('<include>')

  await page.keyboard.press('Escape')
  await expect(page.getByTestId('esde-theme-button')).toBeFocused()
  await theme.locator('[data-testid="esde-system"][data-platform="nes"]').click()
  await expect(theme).toHaveAttribute('data-view', 'detailed')
  await expect(theme.locator('.esde-game[aria-current="true"]')).toHaveCSS('background-color', 'rgb(17, 68, 119)')
  await expect.poll(() => bounds(theme.locator('.esde-list'))).toEqual([5, 10, 38, 80])
  const heading = theme.locator('[data-esde-element="heading"]')
  await expect(heading).toHaveText('Lumen')
  await expect(heading).toHaveCSS('font-size', '28.8px')
  await expect(heading).toHaveCSS('text-transform', 'uppercase')
  await expect.poll(() => bounds(heading)).toEqual([52, 10, 36, 10])
  const preview = theme.locator('video[data-esde-element="preview"]')
  await expect(preview).toHaveAttribute('src', /^blob:/u)
  await expect.poll(() => preview.evaluate((node: HTMLVideoElement) => node.videoWidth)).toBe(32)
  await expect(preview).toHaveCSS('object-fit', 'contain')
  for (const width of [1024, 960]) {
    await page.setViewportSize({ width, height: 768 })
    await expect.poll(() => bounds(heading)).toEqual([52, 25, 36, 10])
    await expect(heading).toHaveText('Lumen')
    await expect(heading).toHaveCSS('color', 'rgba(0, 229, 184, 0.4)')
  }

  await page.getByTestId('esde-theme-button').click()
  await page.keyboard.press('v')
  await expect(theme).toHaveAttribute('data-view', 'detailed')
  await page.getByTestId('esde-theme-reset').click()
  await expect(heading).toHaveCount(0)
  await input.setInputFiles([file('theme.json', json), tile, clip])
  await expect.poll(() => bounds(heading)).toEqual([52, 25, 36, 10])
  await expect(preview).toHaveAttribute('src', /^blob:/u)
  await page.keyboard.press('Escape')
  await expect(page.getByTestId('esde-theme-button')).toBeFocused()
  await page.keyboard.press('v')
  await expect(theme).toHaveAttribute('data-view', 'video')
  await expect.poll(() => bounds(theme.locator('.esde-list'))).toEqual([57, 10, 38, 80])
  await expect.poll(() => bounds(preview)).toEqual([5, 40, 36, 40])
  await page.getByTestId('esde-theme-button').click()
  await page.getByTestId('esde-theme-reset').click()
  await expect(theme).toHaveAttribute('data-theme-name', 'afterglow')
  await expect(theme.locator('.esde-layer')).toHaveCount(0)
  await expect(theme.locator('.esde-title')).toHaveText('Lumen')
})

test('invalid or non-local themes restore the original room without interpreting HTML, CSS or remote includes', async ({ page }) => {
  const theme = page.getByTestId('esde-theme')
  const input = page.getByTestId('esde-theme-files')
  const requests: string[] = []
  await page.route('https://themes.invalid/**', async (route) => {
    requests.push(route.request().url())
    await route.abort()
  })
  const safe = `<theme><view name="system"><text name="caption">
    <text>&lt;img src="https://themes.invalid/pixel"&gt;</text>
  </text></view></theme>`
  const invalid = [
    file('broken.xml', '<theme><view>'),
    file('large.xml', ' '.repeat(512 * 1024) + safe),
    file('include.xml', safe.replace('<theme>', '<theme><include>https://themes.invalid/file.xml</include>')),
    file('remote.xml', '<theme><view name="system"><image name="tile"><path>https://themes.invalid/tile.png</path></image></view></theme>'),
    file('entity.xml', '<!DOCTYPE theme [<!ENTITY e "unsafe">]>' + safe),
    file('style.json', JSON.stringify({
      version: 1,
      views: [{ names: ['system'], elements: [{ kind: 'text', name: 'heading', color: 'url(https://themes.invalid/style)' }] }],
    })),
  ]
  for (const bad of invalid) {
    await input.setInputFiles(file('theme.xml', safe))
    await expect(theme.locator('[data-esde-element="caption"]')).toHaveText('<img src="https://themes.invalid/pixel">')
    await input.setInputFiles(bad)
    await expect(page.getByRole('dialog').getByRole('alert'), bad.name).toBeVisible()
    await expect(theme, bad.name).toHaveAttribute('data-theme-name', 'afterglow')
    await expect(theme.locator('[data-esde-element="caption"]')).toHaveCount(0)
  }
  await page.keyboard.press('Escape')
  await expect(page.getByTestId('esde-theme-button')).toBeFocused()
  await page.getByTestId('esde-toggle').click()
  await expect(theme).toHaveCount(0)
  expect(requests).toEqual([])
})
