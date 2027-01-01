import { screenshot, seed, sourceCover } from './fixture.ts'

export const systems = [
  ['supergrafx', 'SuperGrafx', 'supergrafx/Pulse.sgx', 'geargrafx'],
  ['vectrex', 'Vectrex', 'vectrex/Trace.vec', 'vecx'],
  ['segacd', 'Sega CD', 'megacdjp/Relay.chd', 'genesis_plus_gx'],
  ['pcenginecd', 'PC Engine CD', 'tg-cd/Beacon.chd', 'mednafen_pce_fast'],
  ['arduboy', 'Arduboy', 'arduboy/Lamp.hex', 'ardens'],
  ['uzebox', 'Uzebox', 'uzebox/Flash.uze', 'uzem'],
  ['c64', 'Commodore 64', 'c64/Panel.prg', 'vice_x64sc'],
  ['vic20', 'Commodore VIC-20', 'vic20/Beam.prg', 'vice_xvic'],
  ['3do', '3DO', '3do/Level.iso', 'opera'],
  ['neogeocd', 'Neo Geo CD', 'neogeocdjp/Track.chd', 'neocd'],
  ['atarijaguar', 'Atari Jaguar', 'atarijaguar/Scale.j64', 'virtualjaguar'],
  ['nds', 'Nintendo DS', 'nds/Screens.nds', 'desmume2015'],
  ['saturn', 'Sega Saturn', 'saturn/Station.chd', 'yabause'],
] as const

// Original HuC6280 diagnostic. No SDK, firmware or game data. Both layers stay
// disabled; only the program running in the core can change the backdrop.
export function createSuperGrafxCartridge() {
  const rom = Buffer.alloc(8 * 1024, 0xea)
  const code = [
    0x78, 0xd8, 0xd4, // SEI; CLD; CSH
    0xa9, 0xff, 0x53, 0x01, // Map hardware registers at $0000
    0x9c, 0x00, 0x04, // 5 MHz pixel clock
  ]
  // ST0 selects a VDC register, ST1/ST2 set its low/high bytes (256 x 224).
  for (const [register, value] of [[5, 0], [10, 0x0202], [11, 0x041f], [12, 0x0f02], [13, 223], [14, 12]]) {
    code.push(0x03, register, 0x13, value & 255, 0x23, value >> 8)
  }
  const loop = code.length
  for (const color of [0x038, 0x1c0]) { // GGGRRRBBB: red, green
    for (const bank of [0, 1]) {
      code.push(
        0x9c, 0x02, 0x04, 0xa9, bank, 0x8d, 0x03, 0x04, // VCE palette entry $000 or $100
        0xa9, color & 255, 0x8d, 0x04, 0x04, 0xa9, color >> 8, 0x8d, 0x05, 0x04,
      )
    }
    code.push(
      0xa9, 12, 0xa0, 0, 0xa2, 0, // Hold each color for 12 x 256 x 256 iterations
      0xca, 0xd0, 0xfd, 0x88, 0xd0, 0xf8, 0x3a, 0xd0, 0xf3, // DEX, DEY, DEC A; BNE
    )
  }
  code.push(0x4c, loop, 0xe0)
  rom.set(code)
  rom.writeUInt16LE(0xe000, 0x1ffe)
  return rom
}

// Original dual-CPU diagnostic, with no SDK, boot logo or firmware.
export function createScreensCartridge() {
  const rom = Buffer.alloc(128 * 1024)
  rom.write('SCREENS TEST####00')
  function words(offset: number, values: number[]) {
    for (const [i, value] of values.entries()) rom.writeUInt32LE(value, offset + i * 4)
  }

  const arm9: number[] = []
  const literals = new Map<number, number>()
  function load(register: number, value: number) {
    literals.set(arm9.length, value)
    arm9.push(0xe59f0000 + (register << 12)) // LDR Rd, [PC, #offset]
  }
  function write(address: number, value: number, half = false) {
    load(0, address)
    load(1, value)
    arm9.push(half ? 0xe1c010b0 : 0xe5801000)
  }
  write(0x04000304, 0x8203, true) // Power both displays, main engine on top
  write(0x04000000, 0x10000)
  write(0x04001000, 0x10000)
  write(0x05000400, 0x03e0, true)
  load(0, 0x05000000)
  load(1, 0x04000130) // KEYINPUT
  load(2, 0x001f)
  load(3, 0x7c00)
  load(5, 0x04000180) // IPCSYNC
  load(6, 0x05000400)
  load(7, 0x03e0)
  load(8, 0x7c1f)
  arm9.push(
    0xe1d140b0, 0xe3140001, 0x11c020b0, 0x01c030b0, // A changes top: red -> blue
    0xe1d540b0, 0xe3140001, 0x11c670b0, 0x01c680b0, 0xeafffff6, // Pen changes bottom: green -> magenta
  )
  for (const [index, value] of literals) {
    arm9[index] += (arm9.length - index - 2) * 4
    arm9.push(value)
  }
  // ARM7 forwards the active-low pen bit from EXTKEYIN to ARM9 over IPCSYNC.
  const arm7 = [
    0xe59f0018, 0xe59f1018, 0xe1d030b0, 0xe3130040, 0x13a02c01,
    0x03a02000, 0xe1c120b0, 0xeafffff9, 0x04000136, 0x04000180,
  ]
  words(0x20, [0x4000, 0x02000000, 0x02000000, arm9.length * 4, 0x8000, 0x03800000, 0x03800000, arm7.length * 4])
  words(0x80, [rom.length, 0x4000])
  words(0x4000, arm9)
  words(0x8000, arm7)
  return rom
}

if (import.meta.main) {
  const programs = new Map([
    ['supergrafx', createSuperGrafxCartridge()],
    ['nds', createScreensCartridge()],
    ['c64', Buffer.from([1, 8, 9, 8, 10, 0, 0x89, 49, 48, 0, 0, 0])], // $0801: 10 GOTO 10
  ])
  for (const [id, , path] of systems) {
    seed(`roms/${path}`, programs.get(id) ?? `Synthetic index-only marker: ${id}`)
  }
  seed('roms/megacd/Anchor.chd', 'Synthetic index-only marker: alternate folder')
  seed('bios/marker.txt', 'Not firmware')
  seed('gamelists/megacdjp/gamelist.xml', `<gameList>
    <game><path>./Relay.chd</path><name>Signal Garden</name><desc>Western observation deck.</desc></game>
  </gameList>`)
  seed('media/megacdjp/covers/Relay.png', sourceCover)
  seed('media/megacdjp/screenshots/Relay.png', screenshot)
}
