import { useTranslation } from 'react-i18next'
import { mountedPlaylistFormats } from '#@/constants/mounted-library.ts'
import { isAmigaPlatform, isExtendedPlatform, platformMap } from '#@/constants/platform.ts'
import { usePreference } from '../../hooks/use-preference.ts'
import { useRom } from '../../hooks/use-rom.ts'
import { missingPlatformBioses } from '../../utils/platform-firmware.ts'
import { PuaeBootError } from '../../utils/puae-media.ts'

const isAppleMobile = /iphone|ipad|ipod/iu.test(navigator.userAgent)
const isChromeLike = /chrome/iu.test(navigator.userAgent)
const isMacLike = /macintosh/iu.test(navigator.userAgent)
const isAppleMobileDesktopMode =
  !isChromeLike && isMacLike && /safari/iu.test(navigator.userAgent) && screen.height <= 1366
export const needsLaunchGesture = isAppleMobile || isAppleMobileDesktopMode

export function useUnsupportedReason() {
  const rom = useRom()
  const { t } = useTranslation()
  if (isExtendedPlatform(rom.platform)) {
    if (!rom.mountedSource?.available) return t('game.metadataRepair.source-unavailable')
    const { displayNameI18nKey, fileExtensions } = platformMap[rom.platform]
    const extension = rom.fileName.slice(rom.fileName.lastIndexOf('.')).toLowerCase()
    if (!fileExtensions.includes(extension)) {
      return t('mountedLibrary.unsupportedFormat', {
        extension,
        formats: fileExtensions.join(', '),
        platform: t(displayNameI18nKey),
      })
    }
    if (rom.mountedSource.unsupportedReason && extension === '.zip') return t('mountedLibrary.unsupportedZip')
  }
  if (!rom.mountedSource?.unsupportedReason) return

  const { playlistIssue, unsupportedReason } = rom.mountedSource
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

export function useMissingBioses() {
  const rom = useRom()
  const { preference } = usePreference()
  return missingPlatformBioses(rom.platform, preference.emulator.platform[rom.platform].bioses, rom)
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
