import { Spinner } from '@fluentui/react-components'
import { isPlainObject } from 'es-toolkit'
import { startTransition, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useRevalidator } from 'react-router'
import useSWR, { useSWRConfig } from 'swr'
import { esde } from '#@/api/esde.ts'
import { Button, Callout, Tabs } from '#@/ui/index.ts'
import type { EsdeToolsProps } from './tools.tsx'
import { ToolsBatch } from './tools-batch.tsx'
import { ToolsExport } from './tools-export.tsx'
import { useToolsJob } from './tools-job.ts'
import { ToolsMatch } from './tools-match.tsx'
import { ToolsSettings, useProviderNames } from './tools-settings.tsx'

interface ToolsPanelProps extends EsdeToolsProps {
  userId: string
  networkAllowed: boolean
}

function endpoint(key: unknown) {
  return isPlainObject(key) ? key.endpoint : undefined
}

export function ToolsPanel({ platform, rom, userId, networkAllowed }: Readonly<ToolsPanelProps>) {
  const { t } = useTranslation()
  const providers = useProviderNames()
  const { revalidate } = useRevalidator()
  const { mutate: mutateCache } = useSWRConfig()
  const [refreshFailed, setRefreshFailed] = useState(false)
  const batch = useToolsJob(userId, refreshLibrary)
  const [tab, setTab] = useState(batch.active ? 'batch' : rom?.mountedSource ? 'match' : 'settings')
  const { data: settings, error, isValidating, mutate } = useSWR(
    { endpoint: 'mounted-library/scraper/settings', userId },
    esde.settings,
    { dedupingInterval: 0, shouldRetryOnError: false, revalidateOnFocus: false, revalidateOnReconnect: false },
  )

  function refreshLibrary() {
    setRefreshFailed(false)
    startTransition(async () => {
      try {
        await Promise.all([
          revalidate(),
          mutateCache((key) => endpoint(key) === 'roms/search', undefined),
          mutateCache((key) => endpoint(key) === 'mounted-library/esde/diff'),
        ])
      } catch {
        setRefreshFailed(true)
      }
    })
  }

  if (error) {
    return (
      <Callout.Root color='red' role='alert'>
        <Callout.Text>{t('esde.tools.loadFailed', 'Could not load ES-DE settings.')}</Callout.Text>
        <Button loading={isValidating} onClick={() => mutate()} variant='soft'>{t('esde.tools.retry', 'Retry')}</Button>
      </Callout.Root>
    )
  }
  if (!settings || isValidating) {
    return <Spinner label={t('esde.tools.loading', 'Loading ES-DE settings…')} size='small' />
  }

  const sourceSystem = rom?.mountedSource?.path.split('/', 1)[0]
  const defaultSystem =
    settings.systems.find(({ system }) => system === sourceSystem)?.system ??
    settings.systems.find((entry) => entry.platform === (platform ?? rom?.platform))?.system
  const online = networkAllowed && settings.networkAllowed
  const configured = settings.configured[settings.provider]
  const canMatch = rom?.mountedSource?.available && !rom.mountedSource.groupedBy
  const scraping = tab === 'match' || tab === 'batch'

  return (
    <Tabs.Root asChild onValueChange={setTab} value={tab}>
      <div className='flex min-h-0 flex-col gap-3'>
        <Tabs.List aria-label={t('esde.tools.title', 'ES-DE tools')} wrap='wrap'>
          {rom?.mountedSource ? (
            <Tabs.Trigger data-testid='esde-tab-match' value='match'>{t('esde.tools.match', 'Match game')}</Tabs.Trigger>
          ) : null}
          <Tabs.Trigger data-testid='esde-tab-batch' value='batch'>
            {batch.active ? <Spinner aria-hidden className='mr-2' size='tiny' /> : null}
            {t('esde.tools.batch', 'Batch')}
          </Tabs.Trigger>
          <Tabs.Trigger data-testid='esde-tab-export' value='export'>{t('esde.tools.export', 'Export')}</Tabs.Trigger>
          <Tabs.Trigger data-testid='esde-tab-settings' value='settings'>{t('esde.tools.settings', 'Settings')}</Tabs.Trigger>
        </Tabs.List>
        <Tabs.Content className='min-h-0 overflow-y-auto overscroll-contain p-1' key={tab} value={tab}>
          <div className='flex flex-col gap-4'>
            {scraping ? (
              <div className='flex flex-wrap items-center justify-between gap-2 text-sm'>
                {tab === 'match' ? <strong className='wrap-anywhere'>{rom?.fileName}</strong> : null}
                <span className='text-(--gray-11)'>
                  {providers[settings.provider]} · {settings.language.toUpperCase()} / {settings.region.toUpperCase()}
                </span>
              </div>
            ) : null}
            {!online && tab !== 'export' ? (
              <Callout.Root color='amber' role='status'>
                <Callout.Text>
                  {t('esde.tools.offline', 'Network scraping is disabled by server policy. Settings and local exports remain available.')}
                </Callout.Text>
              </Callout.Root>
            ) : scraping && !configured ? (
              <Callout.Root color='amber' role='status'>
                <Callout.Text>
                  {t('esde.tools.setup', 'Configure this provider in Settings before scraping.')} {t('esde.tools.requirements')}
                </Callout.Text>
              </Callout.Root>
            ) : null}
            {refreshFailed ? (
              <Callout.Root color='amber' role='alert'>
                <Callout.Text>{t('esde.tools.refreshFailed', 'The library could not be refreshed.')}</Callout.Text>
                <Button onClick={refreshLibrary} variant='soft'>{t('esde.tools.retry', 'Retry')}</Button>
              </Callout.Root>
            ) : null}
            {tab === 'match' && rom ? (
              canMatch ? (
                <ToolsMatch
                  disabled={!online || !configured}
                  onApplied={refreshLibrary}
                  provider={settings.provider}
                  rom={rom}
                />
              ) : (
                <p>{t('esde.tools.unavailable', 'This game is not available for scraping.')}</p>
              )
            ) : null}
            {tab === 'batch' ? (
              <ToolsBatch batch={batch} defaultSystem={defaultSystem} disabled={!online || !configured} settings={settings} />
            ) : null}
            {tab === 'export' ? <ToolsExport defaultSystem={defaultSystem} systems={settings.systems} userId={userId} /> : null}
            {tab === 'settings' ? <ToolsSettings onSaved={(next) => mutate(next, false)} settings={settings} /> : null}
          </div>
        </Tabs.Content>
      </div>
    </Tabs.Root>
  )
}
