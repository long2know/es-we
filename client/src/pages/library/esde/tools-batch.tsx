import { Checkbox, ProgressBar } from '@fluentui/react-components'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { esde, type ScraperSelection, type ScraperSettings } from '#@/api/esde.ts'
import { esdeMediaKinds } from '#@/constants/mounted-library.ts'
import { Button, Card } from '#@/ui/index.ts'
import { ToolsAssets } from './tools-assets.tsx'
import type { useToolsJob } from './tools-job.ts'
import { ToolsSystem } from './tools-system.tsx'

interface ToolsBatchProps {
  batch: ReturnType<typeof useToolsJob>
  settings: ScraperSettings
  defaultSystem?: string
  disabled: boolean
}

export function ToolsBatch({ batch, settings, defaultSystem, disabled }: Readonly<ToolsBatchProps>) {
  const { t } = useTranslation()
  const [system, setSystem] = useState(defaultSystem)
  const [missingOnly, setMissingOnly] = useState(true)
  const [selection, setSelection] = useState<ScraperSelection>({ assets: ['metadata', 'covers'], overwrite: [] })
  const [starting, setStarting] = useState(false)
  const [error, setError] = useState<string>()
  const inactive = disabled || starting || batch.active || !settings.systems.length
  const progress = batch.job?.progress
  const state = progress?.state ?? 'running'
  const states = {
    running: t('esde.tools.running', 'Running'),
    completed: t('esde.tools.completed', 'Completed'),
    failed: t('esde.tools.failed', 'Failed'),
  }

  async function start() {
    if (inactive || !selection.assets.length) {
      return
    }
    setError(undefined)
    setStarting(true)
    try {
      const { jobId } = await esde.start({
        provider: settings.provider,
        system,
        missingOnly,
        assets: selection.assets,
        overwrite: missingOnly ? [] : selection.overwrite,
      })
      setSelection({ ...selection, overwrite: [] })
      batch.started(jobId, system)
    } catch (cause) {
      setError(
        cause instanceof Response && cause.status === 409
          ? t('esde.tools.busy', 'Another batch is running. Try again after it finishes.')
          : t('esde.tools.startFailed', 'Could not start a batch. Check the provider settings and try again.'),
      )
    } finally {
      setStarting(false)
    }
  }

  return (
    <div className='flex flex-col gap-4'>
      {batch.job ? (
        <Card>
          <div
            aria-live='polite'
            className='grid gap-3 text-sm'
            data-state={state}
            data-testid='scraper-progress'
            role='status'
          >
            <p className='font-semibold wrap-anywhere'>
              {states[state]} · {batch.job.system ?? t('esde.tools.allSystems', 'All systems')}
            </p>
            <ProgressBar
              aria-label={t('esde.tools.progress', 'Batch progress')}
              color={state === 'failed' ? 'error' : state === 'completed' ? 'success' : 'brand'}
              max={progress?.total || 1}
              value={progress?.total ? progress.processed : batch.active ? undefined : 1}
            />
            {progress ? (
              <div className='flex flex-wrap gap-x-5 gap-y-1 tabular-nums'>
                <span>{t('esde.tools.processed', 'Processed')}: {progress.processed} / {progress.total}</span>
                <span>{t('esde.tools.written', 'Written')}: {progress.written}</span>
                <span>{t('esde.tools.skipped', 'Skipped')}: {progress.skipped}</span>
                <span>{t('esde.tools.errors', 'Errors')}: {progress.errors}</span>
              </div>
            ) : null}
          </div>
          {batch.disconnected ? (
            <div className='mt-3 flex flex-wrap items-center gap-2'>
              <p role='alert'>{t('esde.tools.disconnected', 'Progress disconnected. The batch may still be running.')}</p>
              <Button data-testid='scraper-reconnect' onClick={batch.reconnect} variant='soft'>
                {t('esde.tools.reconnect', 'Reconnect')}
              </Button>
              <Button onClick={batch.dismiss} variant='outline'>{t('esde.tools.dismiss', 'Stop tracking')}</Button>
            </div>
          ) : null}
        </Card>
      ) : null}
      {batch.active ? (
        <p>{t('esde.tools.background', 'Closing this dialog does not stop the batch. Reopen it to check progress.')}</p>
      ) : (
        <>
          <div className='flex flex-wrap items-end gap-3'>
            <ToolsSystem
              disabled={inactive}
              onChange={(next) => {
                setSystem(next)
                setSelection({ ...selection, overwrite: [] })
              }}
              system={system}
              systems={settings.systems}
              testId='scraper-system'
            />
            <Checkbox
              checked={missingOnly}
              data-testid='scraper-missing-only'
              disabled={inactive}
              label={t('esde.tools.missingOnly', 'Only games missing selected assets')}
              onChange={(_, { checked }) => {
                setMissingOnly(checked === true)
                setSelection({ ...selection, overwrite: [] })
              }}
            />
          </div>
          {!settings.systems.length ? <p>{t('esde.tools.noSystems', 'No mounted systems are indexed.')}</p> : null}
          <ToolsAssets
            available={settings.provider === 'thegamesdb' ? ['metadata', 'covers'] : ['metadata', ...esdeMediaKinds]}
            disabled={inactive}
            missingOnly={missingOnly}
            onChange={setSelection}
            selection={selection}
          />
          {error ? <p className='text-(--red-11)' role='alert'>{error}</p> : null}
          <div className='flex justify-end'>
            <Button
              data-testid='scraper-batch'
              disabled={inactive || !selection.assets.length}
              loading={starting}
              onClick={start}
            >
              {t('esde.tools.start', 'Start batch')}
            </Button>
          </div>
        </>
      )}
    </div>
  )
}
