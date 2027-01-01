import { Button, type ButtonProps, DropdownMenu } from '#@/ui/index.ts'
import { useState } from 'react'
import { useTranslation } from 'react-i18next'
import { platformMap, type PlatformName } from '#@/constants/platform.ts'
import { getPlatformIcon } from '#@/utils/client/library.ts'
import { DialogRoot } from '../../components/dialog-root.tsx'
import { useUploadPlatforms } from '../../hooks/use-upload-platforms.ts'
import { UploadDialog } from './upload-dialog.tsx'

export function UploadSelectButton({ variant = 'soft' }: Readonly<{ variant?: ButtonProps['variant'] }>) {
  const { t } = useTranslation()
  const uploadPlatforms = useUploadPlatforms()
  const [key, setKey] = useState(Date.now)
  const [open, setOpen] = useState(false)
  const [selectedPlatform, setSelectedPlatform] = useState<PlatformName>()

  if (!uploadPlatforms.length) {
    return null
  }

  function handleClick(platform: PlatformName) {
    setKey(Date.now)
    setSelectedPlatform(platform)
    setOpen(true)
  }

  return (
    <>
      <DropdownMenu.Root>
        <DropdownMenu.Trigger>
          <Button variant={variant}>
            <span className='icon-[mdi--upload]' />
            {t('common.add')}
            <DropdownMenu.TriggerIcon />
          </Button>
        </DropdownMenu.Trigger>
        <DropdownMenu.Content>
          {uploadPlatforms.map((platform) => (
            <DropdownMenu.Item
              key={platform}
              onClick={() => {
                handleClick(platform)
              }}
            >
              <img alt='' className='size-6' src={getPlatformIcon(platform)} />
              {t(platformMap[platform].displayNameI18nKey)}
            </DropdownMenu.Item>
          ))}
        </DropdownMenu.Content>
      </DropdownMenu.Root>

      <DialogRoot onOpenChange={setOpen} open={open}>
        {selectedPlatform ? (
          <UploadDialog key={key} platform={selectedPlatform} toggleOpen={() => setOpen(false)} />
        ) : null}
      </DialogRoot>
    </>
  )
}
