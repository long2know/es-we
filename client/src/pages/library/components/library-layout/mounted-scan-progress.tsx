import { ProgressBar } from '@fluentui/react-components'
import { DateTime, Duration } from 'luxon'
import { useEffect, useState } from 'react'
import { useTranslation } from 'react-i18next'
import type { MountedLibraryStatus } from '#@/constants/mounted-library.ts'

function useElapsed(startedAt?: string) {
  const [now, setNow] = useState(Date.now)
  const start = startedAt && DateTime.fromISO(startedAt).toMillis()

  useEffect(() => {
    if (!start) return
    const timer = setInterval(() => setNow(Date.now()), 1000)
    return () => clearInterval(timer)
  }, [start])

  if (!start || start > now) return
  const elapsed = Duration.fromMillis(now - start)
  return elapsed.toFormat(elapsed.as('hours') >= 1 ? 'h:mm:ss' : 'm:ss')
}

export function MountedScanProgress({ data }: Readonly<{ data: MountedLibraryStatus }>) {
  const { t } = useTranslation()
  const elapsed = useElapsed(data.lastScanStartedAt)
  const { phase, processed, total } = data.scanProgress ?? {}
  const status = t(data.restoring ? 'mountedLibrary.restoring' : 'mountedLibrary.scanning')
  const label = phase && t(`mountedLibrary.phase.${phase}`)
  const count = processed === undefined ? undefined : total === undefined ? `${processed}` : `${processed} / ${total}`
  const units = count && phase === 'media'
    ? t('mountedLibrary.scanSystems', { progress: count, interpolation: { escapeValue: false } })
    : count
  const determinate = total !== undefined && total > 0 && processed !== undefined && processed >= 0 && processed <= total
  const summary = data.indexed > 0
    ? t('mountedLibrary.scanReady')
    : !data.restoring && !data.lastSuccessfulScanAt && t('mountedLibrary.firstScan')

  return (
    <div
      className='grid min-w-0 flex-1 gap-1 text-sm leading-tight tabular-nums'
      data-phase={phase}
      data-testid='mounted-scan-progress'
    >
      <div className='flex flex-wrap items-baseline gap-x-2'>
        {summary ? <strong>{summary}</strong> : null}
        <output>{status}</output>
      </div>
      {label || elapsed ? (
        <div className='flex flex-wrap items-baseline gap-x-2'>
          {label ? <span>{label}</span> : null}
          {units ? <span className='font-medium'>{units}</span> : null}
          {elapsed ? (
            <span aria-live='off' className='ms-auto whitespace-nowrap' role='timer'>
              {t('mountedLibrary.scanElapsed', { time: elapsed })}
            </span>
          ) : null}
        </div>
      ) : null}
      <ProgressBar
        aria-label={label || status}
        aria-valuetext={units}
        max={determinate ? total : undefined}
        value={determinate ? processed : undefined}
      />
    </div>
  )
}
