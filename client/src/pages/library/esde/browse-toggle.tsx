import { Games20Regular, Library20Regular } from '@fluentui/react-icons'
import { useTranslation } from 'react-i18next'
import { Button } from '#@/ui/index.ts'
import { useBrowseMode } from './browse-state.ts'

export function BrowseToggle({ autoFocus }: Readonly<{ autoFocus?: boolean }>) {
  const { t } = useTranslation()
  const { available, switchTo, view } = useBrowseMode()
  if (!available) {
    return null
  }
  const label = view ? t('esde.browse.classic', 'Classic') : t('esde.browse.esde', 'ES-DE')

  return (
    <Button
      aria-label={label}
      autoFocus={autoFocus}
      data-sn-enabled={view ? undefined : true}
      data-testid='esde-toggle'
      icon={view ? <Library20Regular aria-hidden /> : <Games20Regular aria-hidden />}
      onClick={() => switchTo(view ? 'classic' : 'detailed')}
      onKeyDown={(event) => {
        if (autoFocus && (event.key === 'Escape' || event.key === 'Backspace')) {
          event.preventDefault()
          switchTo('classic')
        }
      }}
      size='2'
      title={view ? t('esde.browse.switchClassic', 'Switch to Classic') : t('esde.browse.switchEsde', 'Switch to ES-DE')}
      variant='soft'
    >
      <span className='esde-mode-label'>{label}</span>
    </Button>
  )
}
