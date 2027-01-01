import { useTranslation } from 'react-i18next'
import { mountedPlaylistFormats } from '#@/constants/mounted-library.ts'
import { isAmigaPlatform, platformMap } from '#@/constants/platform.ts'
import { usePreference } from '../../hooks/use-preference.ts'
import { useRom } from '../../hooks/use-rom.ts'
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
  const { platform } = useRom()
  const { preference } = usePreference()
  const { bioses } = preference.emulator.platform[platform]
  return platformMap[platform].bioses?.filter(
    (bios) => bios.required && !bioses?.some((b) => b.fileName === bios.name),
  )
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
