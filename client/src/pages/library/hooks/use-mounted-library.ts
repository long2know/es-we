import { useAtomValue } from 'jotai'
import useSWR from 'swr'
import { client, parseResponse } from '#@/api/client.ts'
import type { MountedLibraryStatus } from '#@/constants/mounted-library.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { manualScanAtom } from '../atoms.ts'
import { useIsDemo } from './use-demo.ts'

const mountedLibraryKey = { endpoint: 'mounted-library', method: 'get' }

async function fetchMountedLibrary() {
  return await parseResponse(client['mounted-library'].$get())
}

function scanFinishedAt(status?: MountedLibraryStatus) {
  return status?.lastScanFinishedAt ?? status?.lastSuccessfulScanAt ?? ''
}

function scanTimestamp(status?: MountedLibraryStatus) {
  return (status?.running && status.lastScanStartedAt) || scanFinishedAt(status)
}

export function useMountedLibrary({ poll }: Readonly<{ poll?: 'scan' | 'metadata' }> = {}) {
  const { env, mountedLibrary } = useGlobalLoaderData()
  const manualScan = useAtomValue(manualScanAtom)
  const isDemo = useIsDemo()
  const enabled = !isDemo && env.RETROASSEMBLY_RUN_TIME_ENABLE_SHARED_ROM_LIBRARY === 'true'
  const fallbackData = enabled ? mountedLibrary : undefined

  // A navigation can return a newer scan than the account's shared SWR cache.
  function latestStatus(cached?: MountedLibraryStatus) {
    const status = !cached || scanTimestamp(fallbackData) > scanTimestamp(cached) ? fallbackData : cached
    // The manual POST waits for completion. A GET can still report idle before the server starts it.
    return status && manualScan && !status.running
      ? { ...status, running: true, error: undefined, lastScanStartedAt: undefined, restoring: false, scanProgress: undefined }
      : status
  }

  function refreshInterval(cached?: MountedLibraryStatus) {
    const status = latestStatus(cached)
    const active = status?.running ? poll === 'scan' : poll === 'metadata' && status?.metadata.running
    return active ? 2000 : 0
  }

  const result = useSWR<MountedLibraryStatus, unknown>(enabled ? mountedLibraryKey : null, fetchMountedLibrary, {
    fallbackData,
    refreshInterval: poll ? refreshInterval : 0,
    revalidateOnMount: Boolean(poll),
    revalidateOnFocus: Boolean(poll),
    revalidateOnReconnect: Boolean(poll),
    errorRetryCount: 3,
  })
  const data = latestStatus(result.data)
  const finished = scanFinishedAt(data)
  const pendingScan = !data?.running && !data?.error && finished > scanFinishedAt(fallbackData) ? finished : undefined

  return {
    ...result,
    data,
    pendingScan,
    hideEmpty: Boolean(data?.running || pendingScan || (data?.error && !data.lastSuccessfulScanAt)),
    automaticMetadataEnabled: Boolean(
      env.RETROASSEMBLY_RUN_TIME_SHARED_ROM_METADATA_ENABLED === 'true' &&
      mountedLibrary?.automaticMetadataEnabled !== false &&
      data?.networkAllowed &&
      data.automaticMetadataEnabled &&
      !result.error,
    ),
    enabled,
  }
}
