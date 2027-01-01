import { readFile } from 'node:fs/promises'
import { join } from 'node:path'
import { expect, type APIRequestContext, type APIResponse, type Page, type Response } from '@playwright/test'
import { Uint8ArrayReader, Uint8ArrayWriter, ZipReader } from '@zip.js/zip.js'
import type { Rom } from '../../src/api/models.ts'
import { batchCover, cartridge, screenshot, selectedCover, stem, video } from './fixture.ts'

export const mounted = 'api/v1/mounted-library'
export const scraper = `${mounted}/scraper`
const xmlPath = 'gamelists/Famicom/gamelist.xml'
const coverPath = `downloaded_media/Famicom/covers/${stem}.png`
const media = new Map([
  [coverPath, selectedCover],
  [`downloaded_media/Famicom/videos/${stem}.webm`, video],
  ['downloaded_media/Famicom/covers/Zinc Harbor.png', batchCover],
])

export function publicContent(content: string, label: string) {
  const privateField = /fixture-only-|screenscraper\.fr|thegamesdb\.net|private-source-|private-upstream|\/app\/(?:data|roms|media)/iu
  expect(privateField.test(content), `Private data in ${label}`).toBe(false)
}

export async function json(response: APIResponse | Response, status = 200) {
  const path = new URL(response.url()).pathname
  expect(response.status(), path).toBe(status)
  expect(response.headers()['cache-control'], path).toContain('private')
  expect(response.headers()['cache-control'], path).toContain('no-store')
  const body = await response.text()
  publicContent(body, path)
  return JSON.parse(body)
}

export async function getGame(api: APIRequestContext) {
  const { roms }: { roms: Rom[] } = await json(await api.get('api/v1/roms'))
  const rom = roms.find(item => item.fileName === `${stem}.nes`)
  if (!rom) throw new Error(`Missing mounted cartridge: ${stem}.nes`)
  expect(rom).toMatchObject({ platform: 'nes', mountedSource: { path: `Famicom/${stem}.nes` } })
  return rom
}

export function file(fileId: string) {
  return `api/v1/files/${encodeURIComponent(fileId)}`
}

export function mediaFile(rom: Rom, kind: string) {
  const item = rom.mountedSource?.esde?.media?.find(value => value.kind === kind)
  if (!item) throw new Error(`Missing ${kind} for ${rom.fileName}`)
  expect(item.fileId).toMatch(/^mounted\/esde\/[0-9a-f]{64}\.(png|webm)$/u)
  return file(item.fileId)
}

async function bytes(api: APIRequestContext, path: string, expected: Buffer) {
  const response = await api.get(path)
  expect(response.status(), path).toBe(200)
  expect((await response.body()).equals(expected), `Incorrect bytes for ${path}`).toBe(true)
}

export async function checkMounted(api: APIRequestContext) {
  const rom = await getGame(api)
  expect(rom).toMatchObject({
    gameName: 'Harbor & Lights', gameDeveloper: 'Teal Workshop', gamePublisher: 'Cabinet Press',
    gameDescription: 'Listen & play.', gamePlayers: 2,
  })
  await bytes(api, file(rom.fileId), cartridge)
  await bytes(api, mediaFile(rom, 'covers'), selectedCover)
  await bytes(api, mediaFile(rom, 'screenshots'), screenshot)
  const url = mediaFile(rom, 'videos')
  await bytes(api, url, video)
  for (const method of ['GET', 'HEAD']) {
    const partial = await api.fetch(url, { method, headers: { Range: 'bytes=50-109' } })
    expect(partial.status()).toBe(206)
    expect(partial.headers()['content-range']).toBe(`bytes 50-109/${video.length}`)
    expect(await partial.body()).toEqual(method === 'HEAD' ? Buffer.alloc(0) : video.subarray(50, 110))
  }
  const invalid = await api.get(url, { headers: { Range: `bytes=${video.length}-` } })
  expect(invalid.status()).toBe(416)
  expect(invalid.headers()['content-range']).toBe(`bytes */${video.length}`)
}

async function checkXml(page: Page, xml: string, label: string) {
  publicContent(xml, label)
  const records = await page.evaluate(text => {
    const doc = new DOMParser().parseFromString(text, 'application/xml')
    return Array.from(doc.querySelectorAll('gameList > game'), game =>
      Object.fromEntries(Array.from(game.children, field => [field.tagName, field.textContent])),
    )
  }, xml)
  expect(records, label).toHaveLength(2)
  expect(records, label).toEqual(expect.arrayContaining([
    expect.objectContaining({
      path: `./${stem}.nes`, name: 'Harbor & Lights', developer: 'Teal Workshop', publisher: 'Cabinet Press',
      desc: 'Listen & play.', releasedate: '19900503T000000', players: '2',
    }),
    expect.objectContaining({ path: './Zinc Harbor.nes', name: 'Zinc Harbor', desc: 'Second cartridge.' }),
  ]))
}

export async function checkExport(page: Page, archive: Buffer) {
  const { files } = await json(await page.request.get(`${mounted}/esde/diff?system=Famicom`))
  expect(await json(await page.request.get(`${mounted}/esde/diff?system=gameboy`))).toEqual({ files: [] })
  const reader = new ZipReader(new Uint8ArrayReader(archive), { useWebWorkers: false })
  try {
    const entries = await reader.getEntries()
    expect(entries.map(entry => entry.filename).sort(), 'Only the changed desktop files').toEqual([xmlPath, ...media.keys()].sort())
    expect(files).toHaveLength(entries.length)
    for (const entry of entries) {
      if (entry.directory) throw new Error(`Unexpected ZIP directory ${entry.filename}`)
      const path = entry.filename
      const data = Buffer.from(await entry.getData(new Uint8ArrayWriter(), { checkSignature: true }))
      const change = path === xmlPath || path === coverPath ? 'modified' : 'added'
      expect(files).toContainEqual({ path, bytes: data.length, change })
      const onDisk = await readFile(join(process.env.ESWE_ESDE_DATA!, path))
      if (path === xmlPath) {
        await checkXml(page, data.toString(), 'ZIP gamelist')
        expect(onDisk.toString()).toContain('Teal Workshop')
      } else {
        expect(data, path).toEqual(media.get(path))
        expect(onDisk, path).toEqual(data)
      }
    }
  } finally {
    await reader.close()
  }
  const xml = await page.request.get(`${mounted}/gamelists/Famicom/gamelist.xml`)
  expect(xml.headers()['content-type']).toContain('application/xml')
  await checkXml(page, await xml.text(), 'Mounted gamelist')
}
