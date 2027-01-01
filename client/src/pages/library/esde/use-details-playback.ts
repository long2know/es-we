import { attemptAsync } from 'es-toolkit'
import { useEffect, useState } from 'react'
import { useHref } from 'react-router'
import type { Rom, State } from '#@/api/models.ts'
import type { CoreName } from '#@/constants/core.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import type { loader } from '#@/pages/routes/library-platform-rom.tsx'
import { loadPageData } from '#@/utils/client/loader-data.ts'
import { getCompatibleSnapshot } from '../utils/resume-state.ts'
import { getRomUrl } from '../utils/rom.ts'

type GamePage = Awaited<ReturnType<typeof loader>>

interface DetailsPlayback {
  core: CoreName
  rom: Rom
  snapshot?: State
}

export function useDetailsPlayback(rom: Rom) {
  const userId = useGlobalLoaderData().currentUser?.id
  const href = useHref(getRomUrl(rom))
  const [playback, setPlayback] = useState<DetailsPlayback | null>()
  const { id, platform, fileId, mountedSource } = rom
  const revision = mountedSource?.revision

  useEffect(() => {
    const controller = new AbortController()
    const { signal } = controller

    async function load() {
      const [error, page] = await attemptAsync(() => loadPageData<GamePage>({ request: new Request(href, { signal }) }))
      if (signal.aborted) return
      if (
        error || !page || !userId || page.currentUser?.id !== userId || page.rom?.id !== id ||
        page.rom.platform !== platform || page.rom.fileId !== fileId || page.rom.mountedSource?.revision !== revision
      ) {
        setPlayback(null)
        return
      }
      setPlayback({
        core: page.core,
        rom: page.rom,
        snapshot: getCompatibleSnapshot(page.rom, userId, page.core, page.state),
      })
    }

    void load()
    return () => controller.abort()
  }, [fileId, href, id, platform, revision, userId])

  return playback
}
