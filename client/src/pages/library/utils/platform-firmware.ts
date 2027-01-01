import { type Bios, isExtendedPlatform, platformMap, type PlatformName } from '#@/constants/platform.ts'

interface Disc {
  fileName: string
  mountedSource?: { path: string } | null
}

interface BiosFile {
  fileId?: string
  fileName: string
}

const segaBios = { US: 'bios_CD_U.bin', EU: 'bios_CD_E.bin', JP: 'bios_CD_J.bin' }

export function biosLabel(name: string) {
  const region = Object.entries(segaBios).find(([, fileName]) => fileName === name)?.[0]
  return region ? `${name} (${region})` : name
}

export function hasAlternativeBioses(platform: PlatformName) {
  return platform === 'segacd' || platform === '3do' || platform === 'neogeocd'
}

export function getDiscRegion(rom: Disc): keyof typeof segaBios | undefined {
  const name = rom.fileName.split('/').at(-1) ?? ''
  const tags = name.matchAll(/[(\[]([^)\]]+)[)\]]/gu)
  for (const [, tag] of tags) {
    switch (tag.trim().toUpperCase()) {
      case 'U': case 'US': case 'USA': case 'NTSC-U': return 'US'
      case 'E': case 'EU': case 'EUR': case 'EUROPE': case 'PAL': return 'EU'
      case 'J': case 'JP': case 'JPN': case 'JAPAN': case 'NTSC-J': return 'JP'
    }
  }
  const directory = rom.mountedSource?.path.split('/', 1)[0].toLowerCase()
  if (directory === 'megacdjp' || directory === 'neogeocdjp') return 'JP'
}

function expectedBioses(platform: PlatformName, rom: Disc) {
  const bioses = platformMap[platform].bioses ?? []
  if (platform === 'segacd') {
    const region = getDiscRegion(rom)
    if (region) return bioses.filter(({ name }) => name === segaBios[region])
  }
  return bioses
}

export function selectPlatformBioses<T extends BiosFile>(
  platform: PlatformName,
  bioses: readonly T[],
  rom: Disc,
): T[] {
  if (!isExtendedPlatform(platform)) return [...bioses]
  const selected: T[] = []
  for (const { name } of expectedBioses(platform, rom)) {
    const file = bioses.find(({ fileName, fileId }) =>
      fileName === name && (fileId === undefined || fileId.startsWith('mounted/bios/')),
    )
    if (!file) continue
    selected.push(file)
    // If the region is unknown, let the Sega core pick from the available region files.
    if (platform !== 'segacd') break
  }
  return selected
}

export function missingPlatformBioses(
  platform: PlatformName,
  bioses: readonly BiosFile[],
  rom: Disc,
): Bios[] {
  const expected = expectedBioses(platform, rom)
  if (!expected.length) return []
  const selected = selectPlatformBioses(platform, bioses, rom)
  if (hasAlternativeBioses(platform)) return selected.length ? [] : expected
  return expected.filter(({ name, required }) => required && !selected.some(({ fileName }) => fileName === name))
}
