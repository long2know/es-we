import { Checkmark20Regular, DarkTheme20Regular, WeatherMoon20Regular, WeatherSunny20Regular } from '@fluentui/react-icons'
import { DropdownMenu } from '#@/ui/index.ts'
import { clsx } from 'clsx'
import { delay } from 'es-toolkit'
import { useTheme } from 'next-themes'
import { useTranslation } from 'react-i18next'

export function ThemeMenuItem() {
  const { setTheme, systemTheme, theme } = useTheme()
  const { t } = useTranslation()

  async function updateTheme(theme: string) {
    await delay(100)
    if (theme) {
      localStorage.setItem('theme', theme)
      setTheme(theme)
    } else {
      localStorage.removeItem('theme')
      setTheme('system')
    }
  }

  return (
    <DropdownMenu.Sub>
      <DropdownMenu.SubTrigger>
        <DarkTheme20Regular aria-hidden />
        {t('settings.theme')}
      </DropdownMenu.SubTrigger>
      <DropdownMenu.SubContent>
        <DropdownMenu.Item onClick={() => updateTheme('')}>
          <Checkmark20Regular aria-hidden className={clsx({ 'opacity-0': theme !== 'system' })} />
          {systemTheme === 'light' ? <WeatherSunny20Regular aria-hidden /> : null}
          {systemTheme === 'dark' ? <WeatherMoon20Regular aria-hidden /> : null}
          {t('common.system')}
        </DropdownMenu.Item>
        <DropdownMenu.Separator />
        <DropdownMenu.Item onClick={() => updateTheme('light')}>
          <Checkmark20Regular aria-hidden className={clsx({ 'opacity-0': theme !== 'light' })} />
          <WeatherSunny20Regular aria-hidden />
          {t('theme.light')}
        </DropdownMenu.Item>
        <DropdownMenu.Item onClick={() => updateTheme('dark')}>
          <Checkmark20Regular aria-hidden className={clsx({ 'opacity-0': theme !== 'dark' })} />
          <WeatherMoon20Regular aria-hidden />
          {t('theme.dark')}
        </DropdownMenu.Item>
      </DropdownMenu.SubContent>
    </DropdownMenu.Sub>
  )
}
