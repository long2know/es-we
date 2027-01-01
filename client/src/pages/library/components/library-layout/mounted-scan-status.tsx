import { Spinner } from '@fluentui/react-components'
import { useAtom } from 'jotai'
import { memo, startTransition, useEffect, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useNavigation, useRevalidator } from 'react-router'
import { preferenceAtom } from '#@/pages/atoms.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { Callout } from '#@/ui/index.ts'
import { useEmulatorLaunched, useSettingsDialogOpen, useSettingsDialogTabName } from '../../atoms.ts'
import { useMountedLibrary } from '../../hooks/use-mounted-library.ts'
import { MountedScanProgress } from './mounted-scan-progress.tsx'

// Changing the selected game must not keep restarting SWR's scan polling timer.
export const MountedScanStatus = memo(function MountedScanStatus() {
  const { t } = useTranslation()
  const { mountedLibrary } = useGlobalLoaderData()
  const [launched] = useEmulatorLaunched()
  const { data, enabled, error, pendingScan } = useMountedLibrary({ poll: launched ? undefined : 'scan' })
  const [settingsOpen] = useSettingsDialogOpen()
  const [tab] = useSettingsDialogTabName()
  const [preference, setPreference] = useAtom(preferenceAtom)
  const navigation = useNavigation()
  const { revalidate, state } = useRevalidator()
  const refreshed = useRef<string>(undefined)
  const [failed, setFailed] = useState<string>()

  const metadataFinished = data?.metadata.lastFinishedAt ?? ''
  const pendingMetadata =
    settingsOpen && tab === 'romMetadata' && metadataFinished > (mountedLibrary?.metadata.lastFinishedAt ?? '')
  const completion = pendingScan ?? (pendingMetadata ? metadataFinished : undefined)

  useEffect(() => {
    if (!completion || completion === refreshed.current || state !== 'idle' || navigation.state !== 'idle') {
      return
    }
    refreshed.current = completion
    // Exiting an active emulator already reloads the shelf or navigates away.
    if (launched) {
      return
    }
    startTransition(async () => {
      try {
        await revalidate()
        if (pendingScan) {
          // Use the loader's newly detected platforms unless a newer settings edit just landed.
          setPreference((current) => (current === preference ? undefined : current))
        }
      } catch {
        setFailed(completion)
      }
    })
  }, [completion, launched, navigation.state, pendingScan, preference, revalidate, setPreference, state])

  const unavailable = Boolean((error && (!data || data.running)) || (completion && failed === completion))
  if (!enabled || launched || (!data?.running && !data?.error && !unavailable)) {
    return null
  }

  return (
    <Callout.Root
      aria-atomic='false'
      aria-live='polite'
      className='mounted-scan-status relative z-1 mx-4 mt-3 lg:mx-8'
      color={unavailable || data?.error ? 'amber' : undefined}
      data-testid='mounted-scan-status'
      role='status'
      size='1'
    >
      <Callout.Text as='div' className='flex min-w-0 items-center gap-2 py-1.5 whitespace-normal text-(--colorNeutralForeground1)'>
        {unavailable ? (
          t('mountedLibrary.loadFailed')
        ) : data?.error ? (
          <span>
            {t('mountedLibrary.scan')}: {t('common.failed')} · {t('nav.settings')} › {t('settings.romMetadata')}
          </span>
        ) : data ? (
          <>
            <Spinner aria-hidden size='tiny' />
            <MountedScanProgress data={data} />
          </>
        ) : null}
      </Callout.Text>
    </Callout.Root>
  )
})
