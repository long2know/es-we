import { Field, Select } from '@fluentui/react-components'
import { useTranslation } from 'react-i18next'
import type { ScraperSettings } from '#@/api/esde.ts'

interface ToolsSystemProps {
  systems: ScraperSettings['systems']
  system?: string
  onChange: (system?: string) => void
  disabled?: boolean
  testId: string
}

export function ToolsSystem({ systems, system, onChange, disabled, testId }: Readonly<ToolsSystemProps>) {
  const { t } = useTranslation()
  return (
    <Field className='min-w-0 flex-1' label={t('esde.tools.system', 'System')}>
      <Select
        data-testid={testId}
        disabled={disabled}
        name='system'
        onChange={(_, { value }) => onChange(value || undefined)}
        value={system ?? ''}
      >
        <option value=''>{t('esde.tools.allSystems', 'All systems')}</option>
        {systems.map((entry) => (
          <option key={entry.system} value={entry.system}>
            {entry.system}
          </option>
        ))}
      </Select>
    </Field>
  )
}
