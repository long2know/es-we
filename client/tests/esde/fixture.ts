import { mkdirSync, writeFileSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { createPaletteCartridge } from '../nes.ts'

export const credentials = {
  screenScraperDevId: 'fixture-only-dev',
  screenScraperDevPassword: 'fixture-only-dev-password',
  screenScraperUser: 'fixture-only-user',
  screenScraperPassword: 'fixture-only-user-password',
  theGamesDbApiKey: 'fixture-only-games-db',
}
export const stem = 'Shelf/Harbor & Lights'
export const cartridge = createPaletteCartridge()

// Original lossless color swatches and two seconds of muted 32x24 VP8, generated
// with FFmpeg's lavfi color source. The different bytes identify which match won.
export const sourceCover = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAACXBIWXMAAAABAAAAAQBPJcTWAAAAFElEQVR4nGP0Z6hjwAZYsIoOWgkAqt8A627ZMDcAAAAASUVORK5CYII=',
  'base64',
)
export const screenshot = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAACXBIWXMAAAABAAAAAQBPJcTWAAAAFElEQVR4nGP8Fx/HgA2wYBUdtBIAY9EB2RpMCp0AAAAASUVORK5CYII=',
  'base64',
)
export const selectedCover = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAACXBIWXMAAAABAAAAAQBPJcTWAAAAFElEQVR4nGNkqKtnwAZYsIoOWgkAz68BG8sTV8gAAAAASUVORK5CYII=',
  'base64',
)
export const batchCover = Buffer.from(
  'iVBORw0KGgoAAAANSUhEUgAAAAgAAAAICAIAAABLbSncAAAACXBIWXMAAAABAAAAAQBPJcTWAAAAFElEQVR4nGP8diGdARtgwSo6aCUAu+wCSwPJ/4UAAAAASUVORK5CYII=',
  'base64',
)
export const video = Buffer.from(
  'GkXfo59ChoEBQveBAULygQRC84EIQoKEd2VibUKHgQJChYECGFOAZwH/////////EU2bdKtNu4tTq4QVSalmU6yBoU27i1OrhBZUrmtTrIG7TbuMU6uEElTDZ1OsggEI7AEAAAAAAABoAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAVSalmlSrXsYMPQkBNgIRMYXZmV0GETGF2ZhZUrmvIrgEAAAAAAAA/14EBc8WIAAAAAAAAAAGcgQAitZyDdW5kiIEAhoVWX1ZQOIOBASPjg4QO5rKA4JCwgSC6gRiagQJVsIRVuYEBElTDZ6xzc6ljwItjxYgAAAAAAAAAAWfImEWjh0VOQ09ERVJEh4tMYXZjIGxpYnZweB9DtnVAneeBAKO8gQAAgNACAJ0BKiAAGAAARwiFhYiFhIgCAgJ1qgP4AgghKZ5w/vtol/89M15g/yc//bkf7cj/bkf/tsIAo5WBAPoAsQEABRCsABgAGFgv9AAIcACjlYEB9ACxAQAFEKwAGAAYWC/0AAhwAKOVgQLuALEBAAUQrAAYABhYL/QACHAAo5WBA+gAsQEABRCsABgAGFgv9AAIcAAfQ7Z1yeeCBOKjlYEAAACxAQAFEKwAGAAYWC/0AAhwAKOVgQD6ALEBAAUQrAAYABhYL/QACHAAo5WBAfQAsQEABRAQFGAAYWC/0AAhwAA=',
  'base64',
)

if (import.meta.main) {
  function seed(path: string, data: Buffer | string) {
    const file = join(process.argv[2], path)
    mkdirSync(dirname(file), { recursive: true })
    writeFileSync(file, data, { flag: 'wx' })
  }
  seed(`roms/Famicom/${stem}.nes`, cartridge)
  const second = createPaletteCartridge()
  second[second.length - 1] = 1
  seed('roms/Famicom/Zinc Harbor.nes', second)
  seed('roms/gameboy/Pocket Signal.gb', 'Synthetic index-only marker')
  seed('bios/marker.txt', 'Not firmware')
  seed('gamelists/Famicom/gamelist.xml', `<gameList>
    <game id="private-source-id">
      <path>./Shelf/Harbor &amp; Lights.nes</path><name>Amber Station</name><publisher>Cabinet Press</publisher>
      <lastplayed>private-source-activity</lastplayed><favorite>true</favorite>
    </game>
    <game><path>./Absent.nes</path><name>private-source-missing</name></game>
  </gameList>`)
  seed(`media/Famicom/covers/${stem}.png`, sourceCover)
  seed(`media/Famicom/screenshots/${stem}.png`, screenshot)
}
