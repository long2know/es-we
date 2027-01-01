import type { Page } from '@playwright/test'

// Original big-endian N64 diagnostic. Runs entirely from SP DMEM, starting
// at the cartridge's first instruction. No SDK, boot image or game assets.
export function createControllerCartridge() {
  const rom = Buffer.alloc(64 * 1024)
  rom.writeUInt32BE(0x80371240)
  rom.writeUInt32BE(0xa4000040, 8)
  rom.write('TOUCH INPUT         ', 0x20)
  rom.write('NQVE', 0x3b)

  const code = [
    0x3c08a440, // t0 = VI registers
    0x3c09a480, // t1 = SI registers
    0x3c0aa000, // t2 = uncached RDRAM
    0x3c0c1fc0, 0x358c07c0, // t4 = PIF RAM
    0x3c100010, 0x3c110008, // s0 = framebuffer; s1 = page flip mask
  ]

  // NTSC, 320 x 240 pixels, 32-bit RGBA.
  const vi = [
    0x3203, 0x100000, 320, 2, 0, 0x03e52239, 525, 0x0c15, 0x0c150c15,
    0x006c02ec, 0x002501ff, 0x000e0204, 0x0200, 0x0400,
  ]
  for (const [index, value] of vi.entries()) {
    code.push(0x3c0b0000 | (value >>> 16), 0x356b0000 | (value & 0xffff), 0xad0b0000 + index * 4)
  }

  const waitSI = [
    0x8d2b0018, 0x316b0003, 0x1560fffd, 0, // Wait until neither DMA nor I/O is busy
    0xad200018, // Acknowledge SI
  ]
  code.push(
    0x3c0bff01, 0x356b0401, 0xad4b0000, // Read controller 1: skip, send 1 byte, receive 4, command 1
    0x3c0bfe00, 0xad4b0008, // End of commands
    0x340b0001, 0xad4b003c, // Execute
    0xad200000, 0xad2c0010, ...waitSI, // RDRAM -> PIF
  )
  const fill = [
    0xaded0000, 0x25ceffff, 0x15c0fffd, 0x25ef0004, // Write t6 pixels of color t5 at t7
  ]
  const poll = code.length
  code.push(
    0xad200000, 0xad2c0004, ...waitSI, // PIF -> RDRAM
    0x8d4b0004, 0x396b8080, // t3 = button bits, biased X, biased Y
    0x000b6c00, 0x000b7602, 0x000e7200, 0x01ae6825, 0x35ad00ff, // RGBA = X, Y, button high byte, 255
    0x01507825, 0x340ec800, ...fill, // Top 160 lines
    0x000b6a02, 0x35ad00ff, 0x340e6400, ...fill, // Last 80 lines: blue = button low byte (shoulders and C)
    0xad100004, // Show completed page
  )
  code.push(0x10000000 | ((poll - code.length - 1) & 0xffff), 0x02118026) // Repeat with the other page
  for (const [index, word] of code.entries()) rom.writeUInt32BE(word >>> 0, 0x40 + 4 * index)
  return rom
}

// Read Chromium's composited frame, not the stick overlay or a simulated Gamepad.
export async function readController(page: Page) {
  const viewport = page.viewportSize()
  if (!viewport) throw new Error('Expected a phone viewport')
  const clip = { x: Math.floor(viewport.width / 2), y: 0, width: 1, height: viewport.height }
  const strip = await page.screenshot({ clip })
  return page.evaluate(async (png) => {
    const image = await createImageBitmap(new Blob([Uint8Array.fromBase64(png)], { type: 'image/png' }))
    const ctx = new OffscreenCanvas(1, image.height).getContext('2d')
    if (!ctx) throw new Error('Cannot decode the N64 diagnostic')
    ctx.drawImage(image, 0, 0)
    const [red, green, high] = ctx.getImageData(0, image.height / 2, 1, 1).data
    const low = ctx.getImageData(0, image.height * 0.75, 1, 1).data[2]
    image.close()
    return { x: red - 128, y: green - 128, buttons: (high << 8) | low }
  }, strip.toString('base64'))
}
