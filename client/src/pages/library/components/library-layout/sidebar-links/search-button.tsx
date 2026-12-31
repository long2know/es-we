import { Search20Regular } from '@fluentui/react-icons'
import { Tooltip } from '#@/ui/index.ts'
import { useTranslation } from 'react-i18next'
import { useSpatialNavigationPaused } from '#@/pages/library/atoms.ts'
import { useIsDemo } from '#@/pages/library/hooks/use-demo.ts'
import { useIsApple } from '#@/pages/library/hooks/use-is-apple.ts'
import { useShowSearchModal } from '../atoms.ts'

export function SearchButton() {
  const [, setShowSearchModal] = useShowSearchModal()
  const [, setSpatialNavigationPaused] = useSpatialNavigationPaused()
  const { t } = useTranslation()

  const isDemo = useIsDemo()
  const isApple = useIsApple()

  function showSearch() {
    setSpatialNavigationPaused(true)
    setShowSearchModal(true)
  }

  if (isDemo) {
    return
  }

  return (
    <Tooltip content={isApple ? t('common.searchCmdK') : t('common.searchCtrlK')}>
      <button
        aria-label={t('common.search')}
        className='absolute right-1 rounded p-2 leading-0 opacity-90 hover:bg-black/10 hover:opacity-100'
        onClick={showSearch}
        type='button'
      >
        <Search20Regular aria-hidden />
      </button>
    </Tooltip>
  )
}
