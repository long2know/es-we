import { uniq } from 'es-toolkit'
import { useLayoutEffect, useMemo, useRef } from 'react'
import useSWRImmutable from 'swr/immutable'
import { imageLoaded } from '#@/utils/client/image.ts'
import {
  getDemoRomThumbnail,
  getLibretroThumbnail,
  getPlatformGameIcon,
  getRomLibretroThumbnail,
} from '#@/utils/client/library.ts'
import {
  type CoverRom,
  getEsdeCoverFileIds,
  getLegacyMountedCoverFallbacks,
  libretroCoverTypes,
} from '#@/utils/client/mounted-cover.ts'
import { getFileUrl } from '../utils/file.ts'
import { useIsDemo } from './use-demo.ts'
import { useMountedMedia } from './use-media-failures.ts'
import { useMountedLibrary } from './use-mounted-library.ts'

export function useRomCover(rom: CoverRom, failed?: (src: string) => boolean) {
  const isDemo = useIsDemo()
  const { automaticMetadataEnabled } = useMountedLibrary()
  const { pending, ready } = useMountedMedia()
  const localRomCovers = [...(rom.gameBoxartFileIds?.split(',') ?? []), ...getEsdeCoverFileIds(rom)]
    .filter(Boolean)
    .map((fileId) => getFileUrl(fileId))
    .filter((src) => !failed?.(src))

  const remoteCovers = useMemo(() => {
    if (rom.mountedSource) {
      return getLegacyMountedCoverFallbacks(rom, automaticMetadataEnabled)
    }
    if (isDemo) {
      return [getDemoRomThumbnail(rom)]
    }
    return [
      ...libretroCoverTypes.map((type) => getRomLibretroThumbnail(rom, type, 'libretro')),
      ...libretroCoverTypes.map((type) => getRomLibretroThumbnail(rom, type, 'jsdelivr')),
      ...libretroCoverTypes.map((type) =>
        getLibretroThumbnail({
          host: 'libretro',
          name: rom.fileName.split('/').at(-1)?.split('.')[0] || '',
          platform: rom.platform,
          type,
        }),
      ),
      ...libretroCoverTypes.map((type) =>
        getLibretroThumbnail({
          host: 'jsdelivr',
          name: rom.fileName.split('/').at(-1)?.split('.')[0] || '',
          platform: rom.platform,
          type,
        }),
      ),
    ]
  }, [automaticMetadataEnabled, isDemo, rom])
  const authorizedRemoteCovers = useRef(remoteCovers)
  useLayoutEffect(() => {
    authorizedRemoteCovers.current = remoteCovers
    return () => {
      authorizedRemoteCovers.current = []
    }
  }, [remoteCovers])

  const uniqueRomCovers = uniq([...localRomCovers, ...remoteCovers]).filter(Boolean)
  const platformCover = getPlatformGameIcon(rom.platform)
  const covers = [...uniqueRomCovers, platformCover]

  const result = useSWRImmutable(covers, async () => {
    const retry: string[] = []
    for (const romCover of uniqueRomCovers) {
      const local = localRomCovers.includes(romCover)
      if (!local && !authorizedRemoteCovers.current.includes(romCover)) {
        continue
      }
      const temporary = pending(romCover)
      try {
        if (temporary) {
          // A startup 404 must not enter imageLoaded's permanent negative cache.
          const image = new Image()
          image.src = romCover
          await image.decode()
        } else {
          await imageLoaded(romCover)
        }
        if (local || authorizedRemoteCovers.current.includes(romCover)) {
          return { src: romCover, type: 'rom', retry }
        }
      } catch {
        if (temporary) retry.push(romCover)
      }
    }
    return { src: platformCover, type: 'platform', retry }
  })

  const retry = result.data?.retry
  const { data: restored } = useSWRImmutable(
    ready && retry?.length ? ['restored-covers', ...retry] : null,
    async ([, ...urls]) => {
      for (const url of urls) {
        try {
          return await imageLoaded(url)
        } catch {}
      }
      return null
    },
  )
  return restored ? { ...result, data: { src: restored, type: 'rom' } } : result
}
