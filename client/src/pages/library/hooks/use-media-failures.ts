import { useState } from 'react'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { getFileUrl } from '../utils/file.ts'

export function useMountedMedia() {
  const { mountedLibrary } = useGlobalLoaderData()
  // Wait for the refreshed ROMs, not the earlier status poll that triggers their reload.
  const ready = Boolean(mountedLibrary?.lastSuccessfulScanAt)

  function pending(src: string) {
    return !ready && src.startsWith(getFileUrl('mounted/esde/'))
  }

  return { pending, ready }
}

export function useMediaFailures() {
  const { pending, ready } = useMountedMedia()
  const [failures, setFailures] = useState<Record<string, 'startup' | 'failed'>>({})

  function fail(src: string) {
    setFailures((previous) => ({ ...previous, [src]: pending(src) ? 'startup' : 'failed' }))
  }

  function failed(src: string) {
    return failures[src] === 'failed' || (!ready && failures[src] === 'startup')
  }

  return { fail, failed, pending }
}
