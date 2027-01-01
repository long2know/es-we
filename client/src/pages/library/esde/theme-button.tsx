import { type ChangeEvent, useRef, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { Button, Callout, Dialog } from '#@/ui/index.ts'
import { serializeThemeXml } from './theme-converter.ts'
import { downloadTheme, loadThemeFiles } from './theme-files.ts'
import { useRoomTheme } from './theme-state.ts'
import { useDialogGamepad } from './use-dialog-gamepad.ts'

export function ThemeButton() {
  const { t } = useTranslation()
  const { apply, builtIn, pack } = useRoomTheme()
  const choose = useRef<HTMLButtonElement>(null)
  const files = useRef<HTMLInputElement>(null)
  const folder = useRef<HTMLInputElement>(null)
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [invalid, setInvalid] = useState(false)
  const dialogId = useDialogGamepad(open, () => setOpen(false))
  const title = t('esde.theme.title', 'Theme')

  async function load(event: ChangeEvent<HTMLInputElement>) {
    const selected = Array.from(event.target.files ?? [])
    event.target.value = ''
    if (busy || !selected.length) return
    setBusy(true)
    setInvalid(false)
    try {
      apply(await loadThemeFiles(selected))
    } catch {
      apply()
      setInvalid(true)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Dialog.Root onOpenChange={setOpen} open={open}>
      <Dialog.Trigger>
        <Button
          aria-label={title}
          data-testid='esde-theme-button'
          icon={<span aria-hidden className='icon-[mdi--palette-outline] size-5' />}
          title={title}
          variant='soft'
        >
          <span className='hidden sm:inline'>{title}</span>
        </Button>
      </Dialog.Trigger>
      <Dialog.Content data-esde-dialog={dialogId} maxWidth='32rem'>
        <Dialog.Title>{title}</Dialog.Title>
        <Dialog.Description>
          {t('esde.theme.help', 'Choose an ES-DE XML or converted JSON file. Include local artwork, fonts and videos in the same selection or choose a folder containing theme.xml.')}
        </Dialog.Description>
        <div className='my-4 grid gap-4'>
          <div className='flex flex-wrap items-center gap-2'>
            <input
              accept='.xml,.json,.png,.jpg,.jpeg,.webp,.avif,.ttf,.otf,.woff,.woff2,.mp4,.webm'
              data-testid='esde-theme-files'
              hidden
              multiple
              onChange={load}
              ref={files}
              type='file'
            />
            <input
              hidden
              multiple
              onChange={load}
              ref={(input) => {
                folder.current = input
                if (input) input.webkitdirectory = true
              }}
              type='file'
            />
            <Button aria-disabled={busy} onClick={() => !busy && files.current?.click()} ref={choose}>
              {t('esde.theme.choose', 'Choose files')}
            </Button>
            <Button aria-disabled={busy} onClick={() => !busy && folder.current?.click()} variant='outline'>
              {t('esde.theme.folder', 'Choose folder')}
            </Button>
          </div>
          <p className='text-sm text-(--gray-11)'>
            {t('esde.theme.limits', 'Up to 512 KiB of theme data and 32 MiB of media. Files stay on this device. Themes with local media last until refresh.')}
          </p>
          {invalid ? (
            <Callout.Root color='red' role='alert'>
              <Callout.Text>
                {t('esde.theme.error', 'Could not load this theme. Check its format, size and local includes. The default theme was restored.')}
              </Callout.Text>
            </Callout.Root>
          ) : null}
          <div aria-live='polite' className='flex flex-wrap items-center justify-between gap-2 border-y border-(--gray-5) py-3'>
            <strong data-testid='esde-theme-name'>
              {builtIn ? t('esde.theme.builtIn', 'Afterglow · Default') : t('esde.theme.custom', 'Custom theme')}
            </strong>
            <Button
              data-testid='esde-theme-reset'
              disabled={busy || builtIn}
              onClick={() => {
                choose.current?.focus()
                apply()
                setInvalid(false)
              }}
              variant='soft'
            >
              {t('esde.theme.reset', 'Reset theme')}
            </Button>
          </div>
          <div className='flex flex-wrap items-center gap-2'>
            <Button
              data-testid='esde-theme-json'
              disabled={busy}
              onClick={() => downloadTheme('theme.json', JSON.stringify(pack.theme))}
              variant='outline'
            >
              {t('esde.theme.json', 'Export JSON')}
            </Button>
            <Button
              data-testid='esde-theme-xml'
              disabled={busy}
              onClick={() => downloadTheme('theme.xml', serializeThemeXml(pack.theme))}
              variant='outline'
            >
              {t('esde.theme.xml', 'Export XML')}
            </Button>
            <div className='ms-auto'>
              <Dialog.Close>
                <Button>{t('esde.theme.close', 'Close')}</Button>
              </Dialog.Close>
            </div>
          </div>
        </div>
      </Dialog.Content>
    </Dialog.Root>
  )
}
