import { Badge, Field, Select } from '@fluentui/react-components'
import { useState, type SubmitEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { esde, ScraperPermissionsError, type ScraperSettings, type ScraperSettingsUpdate } from '#@/api/esde.ts'
import { Button, TextField } from '#@/ui/index.ts'

const credentials = {
  screenscraper: ['screenScraperDevId', 'screenScraperDevPassword', 'screenScraperUser', 'screenScraperPassword'],
  thegamesdb: ['theGamesDbApiKey'],
} as const
const providers = ['screenscraper', 'thegamesdb'] as const

export function useProviderNames() {
  const { t } = useTranslation()
  return {
    screenscraper: t('esde.tools.screenScraper', 'ScreenScraper'),
    thegamesdb: t('esde.tools.theGamesDb', 'TheGamesDB'),
  }
}

interface ToolsSettingsProps {
  settings: ScraperSettings
  onSaved: (settings: ScraperSettings) => Promise<unknown>
}

export function ToolsSettings({ settings, onSaved }: Readonly<ToolsSettingsProps>) {
  const { t } = useTranslation()
  const names = useProviderNames()
  const [status, setStatus] = useState<'idle' | 'saving' | 'saved' | 'failed' | 'permissions'>('idle')
  const saving = status === 'saving'
  const labels = {
    screenScraperDevId: t('esde.tools.devId', 'Developer ID'),
    screenScraperDevPassword: t('esde.tools.devPassword', 'Developer password'),
    screenScraperUser: t('esde.tools.user', 'Username (optional)'),
    screenScraperPassword: t('esde.tools.password', 'Password (optional)'),
    theGamesDbApiKey: t('esde.tools.apiKey', 'API key'),
  }

  async function save(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault()
    const fields = new FormData(event.currentTarget)
    const provider = fields.get('provider')
    if (saving || (provider !== 'screenscraper' && provider !== 'thegamesdb')) {
      return
    }
    const update: ScraperSettingsUpdate = {
      provider,
      language: String(fields.get('language')).toLowerCase(),
      region: String(fields.get('region')).toLowerCase(),
    }
    for (const name of Object.values(credentials).flat()) {
      const value = fields.get(name)
      if (typeof value === 'string' && value.trim()) {
        update[name] = value
      }
    }
    setStatus('saving')
    try {
      await onSaved(await esde.saveSettings(update))
      setStatus('saved')
    } catch (cause) {
      setStatus(cause instanceof ScraperPermissionsError ? 'permissions' : 'failed')
    }
  }

  return (
    <form
      autoComplete='off'
      className='flex flex-col gap-4'
      method='post'
      onChange={() => setStatus('idle')}
      onSubmit={save}
    >
      <div className='grid min-w-0 grid-cols-2 gap-3 sm:grid-cols-3'>
        <Field className='col-span-2 min-w-0 sm:col-span-1' label={t('esde.tools.provider', 'Provider')}>
          <Select defaultValue={settings.provider} disabled={saving} name='provider'>
            {providers.map((provider) => (
              <option key={provider} value={provider}>
                {names[provider]}
              </option>
            ))}
          </Select>
        </Field>
        <Field className='min-w-0' label={t('esde.tools.language', 'Language code')} required>
          <TextField.Root
            defaultValue={settings.language}
            disabled={saving}
            maxLength={3}
            name='language'
            pattern='[a-zA-Z]{2,3}'
          />
        </Field>
        <Field className='min-w-0' label={t('esde.tools.region', 'Region code')} required>
          <TextField.Root defaultValue={settings.region} disabled={saving} maxLength={3} name='region' pattern='[a-zA-Z]{2,3}' />
        </Field>
      </div>
      <p className='text-sm text-(--gray-11)'>
        {t('esde.tools.codes', 'Use two or three letters, for example en and us.')}
      </p>
      <div className='flex flex-col gap-2'>
        <h3 className='font-semibold'>{t('esde.tools.credentials', 'Provider credentials')}</h3>
        <p className='text-sm'>{t('esde.tools.requirements')}</p>
        <p className='text-sm'>
          {t('esde.tools.private', 'Credentials stay on the server. Leave a field blank to keep its saved value.')}
        </p>
      </div>
      <div className='grid items-start gap-4 sm:grid-cols-2' key={saving ? 'saving' : 'editing'}>
        {providers.map((provider) => (
          <fieldset className='grid min-w-0 gap-3 rounded-lg border border-(--gray-5) p-4' key={provider}>
            <legend className='px-1 font-semibold'>
              {names[provider]}{' '}
              <Badge appearance='tint' color={settings.configured[provider] ? 'success' : 'subtle'}>
                {settings.configured[provider]
                  ? t('esde.tools.configured', 'Configured')
                  : t('esde.tools.notConfigured', 'Not configured')}
              </Badge>
            </legend>
            {credentials[provider].map((name) => (
              <Field className='min-w-0' key={name} label={labels[name]}>
                <TextField.Root autoComplete='new-password' disabled={saving} name={name} spellCheck={false} type='password' />
              </Field>
            ))}
          </fieldset>
        ))}
      </div>
      <div className='flex flex-wrap items-center justify-end gap-3'>
        {status === 'saved' ? <output>{t('esde.tools.saved', 'Scraper settings saved.')}</output> : null}
        {status === 'failed' || status === 'permissions' ? (
          <p className='text-(--red-11)' role='alert'>
            {status === 'permissions'
              ? t('esde.tools.permissions', 'Use a data directory that supports owner-only file permissions, or configure credentials on the server.')
              : t('esde.tools.saveFailed', 'Could not save settings. Check the codes and re-enter any new credentials.')}
          </p>
        ) : null}
        <Button data-testid='scraper-settings' loading={saving} type='submit'>
          {t('esde.tools.save', 'Save settings')}
        </Button>
      </div>
    </form>
  )
}
