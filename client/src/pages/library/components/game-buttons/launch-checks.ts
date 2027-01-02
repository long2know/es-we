import type { TFunction } from 'i18next'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import { getMountedCatalogPlatform, mountedFilePrefix, mountedPlaylistFormats } from '#@/constants/mounted-library.ts'
import {
  amigaCD32Bioses,
  amigaCDTVBioses,
  isAmigaPlatform,
  isExtendedPlatform,
  isMountedOnlyPlatform,
  platformMap,
} from '#@/constants/platform.ts'
import type { ResolvedPreference } from '#@/constants/preference.ts'
import { usePreference } from '../../hooks/use-preference.ts'
import { useRom } from '../../hooks/use-rom.ts'
import { biosLabel, missingPlatformBioses } from '../../utils/platform-firmware.ts'
import { PuaeBootError } from '../../utils/puae-media.ts'

const isAppleMobile = /iphone|ipad|ipod/iu.test(navigator.userAgent)
const isChromeLike = /chrome/iu.test(navigator.userAgent)
const isMacLike = /macintosh/iu.test(navigator.userAgent)
const isAppleMobileDesktopMode =
  !isChromeLike && isMacLike && /safari/iu.test(navigator.userAgent) && screen.height <= 1366
export const needsLaunchGesture = isAppleMobile || isAppleMobileDesktopMode

export type LaunchCandidate = Pick<Rom, 'fileId' | 'fileName' | 'platform' | 'mountedSource'>

function getUnsupportedReason(rom: LaunchCandidate, t: TFunction) {
  const source = rom.mountedSource
  if ((source || isMountedOnlyPlatform(rom.platform)) && !source?.available) {
    return t('game.metadataRepair.source-unavailable')
  }
  if (isExtendedPlatform(rom.platform)) {
    if (!rom.fileId.startsWith(`${mountedFilePrefix}roms/`) || source?.playlist) {
      return t('game.metadataRepair.source-unavailable')
    }
    const { displayNameI18nKey, fileExtensions } = platformMap[rom.platform]
    const extension = rom.fileName.slice(rom.fileName.lastIndexOf('.')).toLowerCase()
    if (!fileExtensions.includes(extension)) {
      return t('mountedLibrary.unsupportedFormat', {
        extension,
        formats: fileExtensions.join(', '),
        platform: t(displayNameI18nKey),
      })
    }
    if (source?.unsupportedReason && extension === '.zip') return t('mountedLibrary.unsupportedZip')
  }
  if (!source?.unsupportedReason && !source?.playlistIssue) return

  const { playlistIssue, unsupportedReason } = source
  const playlist = mountedPlaylistFormats[rom.platform]
  const formats = playlist?.extensions.map((extension) => extension.slice(1).toUpperCase()).join(' / ')
  const amiga = isAmigaPlatform(rom.platform)
  const format = amiga ? t('mountedLibrary.amigaPlaylistFormats', { formats }) : formats
  if (playlistIssue) {
    return t(`mountedLibrary.playlist${playlistIssue.code}`, {
      extension: amiga ? format : playlist?.extension,
      format,
      line: playlistIssue.line,
      maxDiscs: playlist?.maxDiscs,
    })
  }
  if (rom.platform === 'cdtv') return t('error.amigaCDTV')
  if (amiga && /\.ipf$/iu.test(rom.fileName)) return t('error.amigaIPF')
  if (amiga && /\.(?:iso|chd|ccd|cue|gdi)$/iu.test(rom.fileName)) return t('error.amigaCD32')
  return unsupportedReason
}

function getMissingBioses(rom: LaunchCandidate, preference: ResolvedPreference) {
  const { bioses } = preference.emulator.platform[rom.platform]
  // A CD32 shelf can also contain floppy games, which do not require optical firmware.
  if (isAmigaPlatform(rom.platform) && !rom.mountedSource?.playlist && /\.(?:chd|iso)$/iu.test(rom.fileName)) {
    const system = getMountedCatalogPlatform(rom.platform, rom.mountedSource?.path)
    const required = system === 'amigacd32' ? amigaCD32Bioses : system === 'cdtv' ? amigaCDTVBioses : []
    return required.filter(({ name }) => !bioses.some(({ fileName }) => fileName === name))
  }
  return missingPlatformBioses(rom.platform, bioses, rom)
}

export function getLaunchIssue(rom: LaunchCandidate, preference: ResolvedPreference, t: TFunction) {
  const reason = getUnsupportedReason(rom, t)
  if (reason) return { kind: 'media', reason, summary: `${t('esde.browse.unavailable')}: ${rom.fileName}` } as const
  const bioses = getMissingBioses(rom, preference)
  if (!bioses.length) return
  const label = t('esde.browse.missingBios')
  const summary = bioses.length === 1 ? `${label}: ${biosLabel(bioses[0].name)}` : label
  return { kind: 'bios', bioses, summary } as const
}

export type LaunchIssue = NonNullable<ReturnType<typeof getLaunchIssue>>

export function useLaunchIssue(rom?: LaunchCandidate) {
  const { t } = useTranslation()
  const { preference } = usePreference()
  return rom && getLaunchIssue(rom, preference, t)
}

export function useLaunchError(error: unknown, playlistStartFailed: boolean) {
  const { t } = useTranslation()
  const rom = useRom()
  if (error instanceof PuaeBootError) return t(error.key, { detail: error.detail })
  if (playlistStartFailed) {
    return t(isAmigaPlatform(rom.platform) ? 'error.failedToStartAmigaPlaylist' : 'error.failedToStartPlaylist')
  }
  return t(rom.mountedSource?.playlist ? 'error.failedToChangeDisc' : 'error.failedToLoadEmulator')
}
