import { type FileEntry, Uint8ArrayReader, Uint8ArrayWriter, ZipReader } from '@zip.js/zip.js'
import type { Nostalgist } from 'nostalgist'
import type { Rom } from '#@/api/models.ts'
import { type CoreName, supportsSaveStates } from '#@/constants/core.ts'
import { getMountedFormat, isAmigaArchiveMedia, mountedFilePrefix } from '#@/constants/mounted-library.ts'
import { type ExtendedPlatformName, isExtendedPlatform, platformMap } from '#@/constants/platform.ts'
import { getFileMd5 } from '#@/utils/isomorphic/misc.ts'
import { withEmulatorJsControls } from './emulatorjs-controls.ts'
import { isEmulatorJsCore } from './emulatorjs.ts'
import { getFileUrl } from './file.ts'
import { getDiscRegion, missingPlatformBioses, selectPlatformBioses } from './platform-firmware.ts'
import { ArchiveIndex, readPuaeBytes } from './puae-archive.ts'

type Options = Parameters<typeof Nostalgist.prepare>[0]
type Bios = { fileId: string; fileName: string }

const userDirectory = '/home/web_user/retroarch/userdata'
const systemDirectory = `${userDirectory}/system`
const maxZipSize = 100 * 1024 * 1024

function extension(name: string) {
  const index = name.lastIndexOf('.')
  return index < 0 ? '' : name.slice(index).toLowerCase()
}

export function getPlatformSource(
  rom: Pick<Rom, 'fileId' | 'fileName' | 'mountedSource' | 'platform'>,
  core: CoreName,
  bioses: readonly Bios[],
) {
  const { mountedSource, platform } = rom
  if (!isExtendedPlatform(platform)) return
  const profile = platformMap[platform]
  const fileName = rom.fileName.split('/').at(-1) || ''
  return {
    bioses: selectPlatformBioses(platform, bioses, rom),
    blocked:
      !mountedSource?.available ||
      Boolean(mountedSource.unsupportedReason || mountedSource.playlist || mountedSource.playlistIssue) ||
      !rom.fileId.startsWith(`${mountedFilePrefix}roms/`) ||
      !profile.cores.includes(core) ||
      !profile.fileExtensions.includes(extension(fileName)) ||
      missingPlatformBioses(platform, bioses, rom).length > 0,
    core,
    fileId: rom.fileId,
    fileName,
    platform,
    region: getDiscRegion(rom),
    revision: mountedSource?.revision,
  }
}

type Source = NonNullable<ReturnType<typeof getPlatformSource>>

// Nostalgist 0.23 falls back to lowercase IDs for these cores, while RetroArch
// creates case-sensitive directories named Geargrafx, VecX and Uzem.
function stateDirectory(core: CoreName) {
  if (core === 'geargrafx' || core === 'vecx' || core === 'uzem') return `${userDirectory}/states/${core}`
}

function coreSettings({ core, platform, region }: Source, bios?: string): Record<string, string> {
  switch (platform) {
    case 'supergrafx':
      return { geargrafx_console_type: 'SuperGrafx (JAP)' }
    case 'c64':
    case 'vic20':
      return { vice_autostart: 'enabled', vice_mapper_select: 'TOGGLE_VKBD' }
    case 'segacd':
      if (core === 'picodrive') {
        return { picodrive_region: region ? { EU: 'Europe', JP: 'Japan NTSC', US: 'US' }[region] : 'Auto' }
      }
      return {
        genesis_plus_gx_add_on: 'auto',
        genesis_plus_gx_region_detect: region ? { EU: 'pal', JP: 'ntsc-j', US: 'ntsc-u' }[region] : 'auto',
        genesis_plus_gx_system_hw: 'auto',
      }
    case 'pcenginecd':
      return { pce_fast_cdbios: 'System Card 3' }
    case 'neogeocd':
      return { neocd_region: region === 'EU' ? 'Europe' : region === 'US' ? 'USA' : 'Japan' }
    case '3do':
      return {
        opera_bios: bios ?? '',
        opera_region: region === 'EU' || (!region && bios === 'panafz10e-anvil.bin') ? 'pal1' : 'ntsc',
      }
    case 'saturn':
      return { yabause_force_hle_bios: bios ? 'disabled' : 'enabled' }
    case 'atarijaguar':
      return { virtualjaguar_bios: 'disabled' }
    case 'nds':
      return {
        desmume_cpu_mode: 'interpreter',
        desmume_internal_resolution: '256x192',
        desmume_num_cores: '1',
        desmume_pointer_device_r: 'emulated',
        desmume_pointer_mouse: 'enabled',
        desmume_pointer_type: 'touch',
        desmume_screens_layout: 'top/bottom',
      }
    default:
      return {}
  }
}

export function getPlatformRuntimeOptions(options: Options, source: Source, bios?: string): Options {
  const { core, platform } = source
  const states = stateDirectory(core)
  const config = {
    ...options.retroarchConfig,
    rewind_enable: false,
    run_ahead_enabled: false,
    suspend_screensaver_enable: false,
    system_directory: systemDirectory,
    ...(states && { savestate_directory: states, sort_savestates_enable: false }),
    ...(!supportsSaveStates(core) && { savestate_auto_load: false }),
    ...(platform === 'nds' && { video_force_aspect: true, video_viewport_bias_y: 0.5 }),
  }
  if (platform === 'c64' || platform === 'vic20') {
    // VICE uses Select for its on-screen keyboard, not as a hotkey modifier.
    delete config.input_enable_hotkey_btn
    delete config.input_hold_fast_forward_btn
    delete config.input_rewind_btn
  }
  return {
    ...options,
    bios: [],
    cache: { bios: false, core: true, rom: false, shader: true, sram: false, state: false },
    core,
    retroarchConfig: config,
    retroarchCoreConfig: { ...options.retroarchCoreConfig, ...coreSettings(source, bios) },
    state: supportsSaveStates(core) ? options.state : undefined,
  }
}

async function fetchMedia(fileId: string, signal?: AbortSignal) {
  return await fetch(getFileUrl(fileId), { cache: 'no-store', credentials: 'same-origin', signal })
}

async function readFirmware({ bioses, platform }: Source, signal?: AbortSignal) {
  const files = new Map<string, Uint8Array<ArrayBuffer>>()
  for (const { fileId, fileName } of bioses) {
    const bios = platformMap[platform].bioses?.find(({ name }) => name === fileName)
    const bytes = await readPuaeBytes(await fetchMedia(fileId, signal), 2 * 1024 * 1024)
    if (!bios?.md5 || (await getFileMd5(new Blob([bytes]))) !== bios.md5) {
      if (platform === 'saturn') continue
      throw new Error(`Invalid firmware for ${platform}`)
    }
    files.set(bios.name, bytes)
  }
  return files
}

export async function readPlatformZip(platform: ExtendedPlatformName, response: Response, signal?: AbortSignal) {
  const extensions = platformMap[platform].fileExtensions
  if (!extensions.includes('.zip')) throw new Error('This platform requires standalone media')
  const archive = await readPuaeBytes(response, maxZipSize)
  const reader = new ZipReader(new Uint8ArrayReader(archive), {
    checkCrc32: true,
    checkOverlappingEntry: true,
    filenameValidation: 'balanced',
    strictness: 'strict',
  })
  try {
    const index = new ArchiveIndex()
    let count = 0
    let game: FileEntry | undefined
    for await (const entry of reader.getEntriesGenerator()) {
      signal?.throwIfAborted()
      count += 1
      if (
        count > 256 || entry.encrypted || entry.symlink || ![0, 8].includes(entry.compressionMethod) ||
        entry.compressedSize > archive.length || entry.filename.includes('\\') || entry.filename.startsWith('././')
      ) {
        throw new Error('Invalid mounted game archive')
      }
      if (entry.filename === './' && entry.directory && !entry.uncompressedSize) continue
      const name = index.add(entry)
      if (index.size > maxZipSize) throw new Error('Mounted game archive exceeds size limit')
      if (entry.directory || /(?:^|\/)(?:\.|__MACOSX\/)/iu.test(name)) continue
      const ext = extension(name)
      if (ext !== '.zip' && extensions.includes(ext)) {
        if (game || !entry.uncompressedSize) throw new Error('Expected one game in the archive')
        game = entry
      } else if (getMountedFormat(platform, ext) || isAmigaArchiveMedia(name) || /\.(?:slave|gz|gzip|tar)$/iu.test(name)) {
        throw new Error('Unsupported extra media in mounted game archive')
      }
    }
    if (!game) throw new Error('No supported game in the archive')
    return {
      fileContent: await game.getData(new Uint8ArrayWriter(), { signal }),
      fileName: game.filename.split('/').at(-1) || '',
    }
  } finally {
    await reader.close()
  }
}

export async function preparePlatformMedia(options: Options, source: Source) {
  if (source.blocked) throw new Error('Mounted game is not ready')
  const { core, fileId, fileName, platform } = source
  const { signal } = options
  const firmware = await readFirmware(source, signal)
  signal?.throwIfAborted()
  const configured = getPlatformRuntimeOptions(options, source, firmware.keys().next().value)
  configured.rom = extension(fileName) === '.zip'
    ? await readPlatformZip(platform, await fetchMedia(fileId, signal), signal)
    : { fileContent: () => fetchMedia(fileId, signal), fileName }
  return {
    // Nostalgist flattens BIOS filenames. NeoCD only looks in system/neocd.
    mount(fs: { mkdirTree: (dir: string) => void; writeFile: (path: string, data: Uint8Array) => void }) {
      const states = stateDirectory(core)
      if (states) fs.mkdirTree(states)
      const directory = platform === 'neogeocd' ? `${systemDirectory}/neocd` : systemDirectory
      if (firmware.size) fs.mkdirTree(directory)
      for (const [name, bytes] of firmware) fs.writeFile(`${directory}/${name}`, bytes)
    },
    options: isEmulatorJsCore(core) ? withEmulatorJsControls(configured) : configured,
  }
}
