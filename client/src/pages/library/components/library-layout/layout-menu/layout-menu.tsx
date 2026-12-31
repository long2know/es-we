import { Info20Regular, Navigation20Regular, Search20Regular, Settings20Regular, SignOut20Regular } from '@fluentui/react-icons'
import { Button, DropdownMenu } from '#@/ui/index.ts'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { useSettingsDialogOpen, useSpatialNavigationPaused } from '../../../atoms.ts'
import { useShowSearchModal } from '../atoms.ts'
import { AboutDialog } from './about-dialog.tsx'
import { LogoutDialog } from './logout-dialog.tsx'
import { SettingsDialog } from './settings-dialog/settings-dialog.tsx'
import { ThemeMenuItem } from './theme-menu-item.tsx'

export function LayoutMenu() {
  const { t } = useTranslation()
  const [, setSpatialNavigationPaused] = useSpatialNavigationPaused()
  const [, setShowSearchModal] = useShowSearchModal()

  const [settingsDialogOpen, setSettingsDialogOpen] = useSettingsDialogOpen()
  const [logoutDialogOpen, setLogoutDialogOpen] = useState(false)
  const [aboutDialogOpen, setAboutDialogOpen] = useState(false)

  function handleClickSearch() {
    setSpatialNavigationPaused(true)
    setShowSearchModal(true)
  }

  function handleClickSettings() {
    setSettingsDialogOpen(true)
    setSpatialNavigationPaused(true)
  }

  return (
    <>
      <DropdownMenu.Root>
        <DropdownMenu.Trigger>
          <Button aria-label={t('common.menu')} type='button'>
            <Navigation20Regular aria-hidden />
          </Button>
        </DropdownMenu.Trigger>

        <DropdownMenu.Content variant='solid'>
          <DropdownMenu.Item className='lg:hidden!' onClick={handleClickSearch}>
            <Search20Regular aria-hidden />
            {t('common.search')}
          </DropdownMenu.Item>

          <DropdownMenu.Item onClick={handleClickSettings}>
            <Settings20Regular aria-hidden />
            {t('nav.settings')}
          </DropdownMenu.Item>

          <ThemeMenuItem />

          <DropdownMenu.Separator />

          <DropdownMenu.Item onClick={() => setAboutDialogOpen(true)}>
            <Info20Regular aria-hidden />
            {t('common.about')}
          </DropdownMenu.Item>

          <DropdownMenu.Separator />

          <DropdownMenu.Item color='red' onClick={() => setLogoutDialogOpen(true)}>
            <SignOut20Regular aria-hidden />
            {t('auth.logout')}
          </DropdownMenu.Item>
        </DropdownMenu.Content>
      </DropdownMenu.Root>

      <SettingsDialog onOpenChange={setSettingsDialogOpen} open={settingsDialogOpen} />
      <LogoutDialog onOpenChange={setLogoutDialogOpen} open={logoutDialogOpen} />
      <AboutDialog onOpenChange={setAboutDialogOpen} open={aboutDialogOpen} />
    </>
  )
}
