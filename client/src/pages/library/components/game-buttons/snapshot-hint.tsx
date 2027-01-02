import { useTranslation } from 'react-i18next'

export function SnapshotHint() {
  const { t } = useTranslation()
  return t('esde.browse.snapshotHint', {
    exit: t('common.exit'),
    interpolation: { escapeValue: false },
    save: t('emulator.saveState'),
    saveExit: t('emulator.saveAndExit'),
  })
}
