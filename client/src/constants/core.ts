export { coreOptionsMap } from './core-options/index.ts'

export const cores = {
  a5200: { displayName: 'a5200' },
  ardens: { displayName: 'Ardens' },
  desmume2015: { displayName: 'DeSmuME 2015' },
  fbneo: { displayName: 'FinalBurn Neo' },
  fceumm: { displayName: 'FCEUmm' },
  freechaf: { displayName: 'FreeChaF' },
  gambatte: { displayName: 'Gambatte' },
  gearboy: { displayName: 'Gearboy' },
  gearcoleco: { displayName: 'Gearcoleco' },
  geargrafx: { displayName: 'Geargrafx' },
  gearsystem: { displayName: 'Gearsystem' },
  genesis_plus_gx: { displayName: 'Genesis Plus GX' },
  gw: { displayName: 'GW' },
  handy: { displayName: 'Handy' },
  mame2003_plus: { displayName: 'MAME 2003-Plus' },
  mednafen_lynx: { displayName: 'Beetle Lynx' },
  mednafen_ngp: { displayName: 'Beetle NeoPop' },
  mednafen_pce_fast: { displayName: 'Beetle PC Engine Fast' },
  mednafen_vb: { displayName: 'Beetle VB' },
  mednafen_wswan: { displayName: 'Beetle Wonderswan' },
  mgba: { displayName: 'mGBA' },
  mupen64plus_next: { displayName: 'Mupen64Plus-Next' },
  neocd: { displayName: 'NeoCD' },
  nestopia: { displayName: 'Nestopia' },
  o2em: { displayName: 'O2EM' },
  opera: { displayName: 'Opera' },
  pcsx_rearmed: { displayName: 'PCSX ReARMed' },
  picodrive: { displayName: 'PicoDrive' },
  prosystem: { displayName: 'ProSystem' },
  puae: { displayName: 'PUAE' },
  quicknes: { displayName: 'QuickNES' },
  snes9x: { displayName: 'Snes9x' },
  snes9x2002: { displayName: 'Snes9x 2002' },
  snes9x2005: { displayName: 'Snes9x 2005' },
  snes9x2010: { displayName: 'Snes9x 2010' },
  stella2014: { displayName: 'Stella 2014' },
  tgbdual: { displayName: 'TGB Dual' },
  uzem: { displayName: 'Uzem' },
  vba_next: { displayName: 'VBA Next' },
  vecx: { displayName: 'VecX' },
  vice_x64: { displayName: 'VICE x64' },
  vice_x64sc: { displayName: 'VICE x64sc' },
  vice_xvic: { displayName: 'VICE xvic' },
  virtualjaguar: { displayName: 'Virtual Jaguar' },
  yabause: { displayName: 'Yabause' },
}

export const coreDisplayNameMap = Object.fromEntries(
  Object.entries(cores).map(([key, { displayName }]) => [key, displayName]),
)

export type CoreName = keyof typeof cores

export function isCoreName(value: unknown): value is CoreName {
  return typeof value === 'string' && Object.hasOwn(cores, value)
}

export function supportsSaveStates(core: CoreName) {
  return core !== 'virtualjaguar' && core !== 'vice_xvic'
}
