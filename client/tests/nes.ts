import type { Page } from '@playwright/test'

// Original iNES/NROM program. The backdrop lives in volatile CPU RAM, not cartridge
// SRAM: if Continue boots a new machine instead of restoring it, it will be red.
export function createPaletteCartridge(mode: 'latch' | 'directions' = 'latch') {
  const header = Buffer.alloc(16)
  header.set([0x4e, 0x45, 0x53, 0x1a, 1, 1])
  const prg = Buffer.alloc(16 * 1024, 0xea)
  const chr = Buffer.alloc(8 * 1024)

  const vblank = [0x2c, 0x02, 0x20, 0x10, 0xfb] // BIT $2002; BPL back
  const reset = [
    0x78, 0xd8, 0xa2, 0x00, // SEI; CLD; LDX #0
    0x8e, 0x00, 0x20, 0x8e, 0x01, 0x20, // Disable PPU interrupts and rendering
    0xa9, 0x16, 0x85, 0x00, // $00 = red
    ...vblank,
  ]
  function readButton(color: number) {
    return [
      0xad, 0x16, 0x40, 0x4a, 0x90, 0x04, // LDA $4016; LSR; BCC skip
      0xa9, color, 0x85, 0x00, // Latch color on press
    ]
  }
  let poll = [...readButton(0x2a), ...readButton(0x12)] // A latches green, B latches blue
  if (mode === 'directions') {
    // Read all eight bits every frame. Unexpected combinations stay black,
    // so a stuck direction cannot masquerade as neutral.
    poll = [
      0xa0, 8, // LDY #8
      0xad, 0x16, 0x40, 0x4a, 0x26, 0x01, 0x88, 0xd0, 0xf7, // LDA $4016; LSR; ROL $01; DEY; BNE
      0xa4, 0x01, 0xb9, 0x00, 0x81, 0x85, 0x00, // $00 = palette[controller]
    ]
    prg.fill(0x0f, 0x100, 0x200)
    prg[0x100] = 0x16 // Neutral = red
    prg[0x105] = 0x2a // Down + right = green
    prg[0x102] = 0x12 // Left = blue
  }
  prg.set([
    ...reset,
    ...vblank,
    0xa9, 1, 0x8d, 0x16, 0x40, 0x8e, 0x16, 0x40, // Strobe controller one
    ...poll,
    0xa9, 0x3f, 0x8d, 0x06, 0x20, 0x8e, 0x06, 0x20, // PPU address $3F00
    0xa5, 0x00, 0x8d, 0x07, 0x20, // Write backdrop
    0x8e, 0x06, 0x20, 0x8e, 0x06, 0x20, // Reset PPU address
    0x4c, reset.length, 0x80, // JMP frame
  ])
  for (const vector of [0x3ffa, 0x3ffc, 0x3ffe]) {
    prg.writeUInt16LE(0x8000, vector)
  }
  return Buffer.concat([header, prg, chr])
}

// Read Chromium's composited image, not WebGL's possibly discarded drawing buffer.
export function backdrop(page: Page, frame: Buffer) {
  return page.evaluate(async (png) => {
    const image = await createImageBitmap(new Blob([Uint8Array.fromBase64(png)], { type: 'image/png' }))
    const ctx = new OffscreenCanvas(1, 1).getContext('2d')
    if (!ctx) throw new Error('Cannot decode the gameplay screenshot')
    ctx.drawImage(image, image.width / 2 - 16, image.height / 2 - 16, 32, 32, 0, 0, 1, 1)
    image.close()
    const [r, g, b] = ctx.getImageData(0, 0, 1, 1).data
    if (r > Math.max(80, g * 1.5, b * 1.5)) return 'red'
    if (g > Math.max(80, b * 1.5, r * 1.5)) return 'green'
    if (b > Math.max(80, r * 1.5, g * 1.5)) return 'blue'
    return `rgb(${r}, ${g}, ${b})`
  }, frame.toString('base64'))
}
