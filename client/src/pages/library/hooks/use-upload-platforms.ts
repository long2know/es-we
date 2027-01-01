import { libraryModeEnum } from '#@/api/models.ts'
import { isUploadPlatform } from '#@/constants/platform.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { usePreference } from './use-preference.ts'

export function useUploadPlatforms() {
  const { currentUser, env } = useGlobalLoaderData()
  const { preference } = usePreference()
  const sharedOnly =
    currentUser?.libraryMode === libraryModeEnum.shared ||
    (env.RETROASSEMBLY_RUN_TIME_ENABLE_SHARED_ROM_LIBRARY === 'true' &&
      env.RETROASSEMBLY_RUN_TIME_SHARED_LIBRARY_ONLY === 'true')
  return sharedOnly ? [] : preference.ui.platforms.filter(isUploadPlatform)
}
