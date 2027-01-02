import { AddCircle20Regular, Checkmark20Regular } from '@fluentui/react-icons'
import { useEffect, useState, type KeyboardEvent } from 'react'
import { useTranslation } from 'react-i18next'
import { useRevalidator } from 'react-router'
import type { MountedLibraryStatus } from '#@/constants/mounted-library.ts'
import { isPlatformName, platformMap, type PlatformName } from '#@/constants/platform.ts'
import { useGlobalLoaderData } from '#@/pages/hooks/use-global-loader-data.ts'
import { Button, Callout, CheckboxCards, Dialog } from '#@/ui/index.ts'
import { useSpatialNavigationPaused } from '../atoms.ts'
import { useDialogGamepad } from '../esde/use-dialog-gamepad.ts'
import { useInputMapping } from '../hooks/use-input-mapping.ts'
import { useMountedLibrary } from '../hooks/use-mounted-library.ts'
import { usePreference } from '../hooks/use-preference.ts'
import { getKeyNameFromCode } from '../utils/keyboard.ts'
import { resetFocus } from '../utils/spatial-navigation.ts'

interface IndexedSystemsProps {
  disabled?: boolean
  onAdded?: (platform: PlatformName) => void
  surface: 'home' | 'esde' | 'settings'
}

export function IndexedSystems({ disabled, onAdded, surface }: Readonly<IndexedSystemsProps>) {
  const { t } = useTranslation()
  const { currentUser } = useGlobalLoaderData()
  const { data, enabled, error, hideEmpty } = useMountedLibrary()
  const { preference, update } = usePreference()
  const { revalidate } = useRevalidator()
  const { cancelKey, confirmKey, keyboard } = useInputMapping()
  const [, setPaused] = useSpatialNavigationPaused()
  const [draft, setDraft] = useState<PlatformName[] | null>(null)
  const [saving, setSaving] = useState<MountedLibraryStatus['platforms']>()
  const [failed, setFailed] = useState(false)
  const open = draft !== null
  const dialogId = useDialogGamepad(open, () => changeOpen(false))
  const current = new Set(preference.ui.platforms)
  // Keep the rows stable while the saved preference reaches the page loader.
  const systems = saving ?? data?.platforms.filter(({ platform, indexed }) =>
    indexed > 0 && isPlatformName(platform) && !current.has(platform),
  ) ?? []
  const names = systems.map(({ platform }) => platform)
  const selected = names.filter((name) => draft?.includes(name))
  const all = selected.length > 0 && selected.length === names.length
  const unavailable = Boolean(disabled || error || hideEmpty || !systems.length)
  const label = `${t('mountedLibrary.addSystems')} (${systems.length})`

  useEffect(() => {
    // Settings owns its own pause, and the carousel ignores input under a dialog.
    if (!open || surface !== 'home') return
    setPaused(true)
    return () => setPaused(false)
  }, [open, setPaused, surface])

  function changeOpen(next: boolean) {
    if (saving) return
    setFailed(false)
    setDraft(next ? [] : null)
  }

  function handleKey(event: KeyboardEvent<HTMLElement>) {
    const key = getKeyNameFromCode(event.code)
    if (!key || event.altKey || event.metaKey || event.ctrlKey || event.nativeEvent.isComposing) return
    if (key === 'escape' || key === 'space' || key === 'enter') {
      if (event.repeat) event.preventDefault()
    } else if (key === 'backspace' || key === cancelKey) {
      event.preventDefault()
      if (!event.repeat) changeOpen(false)
    } else if (key === confirmKey && event.target instanceof HTMLButtonElement) {
      event.preventDefault()
      if (!event.repeat) event.target.click()
    } else {
      const previous = ['up', 'left', keyboard.input_player1_up, keyboard.input_player1_left].includes(key)
      if (!previous && !['down', 'right', keyboard.input_player1_down, keyboard.input_player1_right].includes(key)) return
      event.preventDefault()
      const controls = Array.from(event.currentTarget.querySelectorAll<HTMLButtonElement>('button:enabled:not([aria-disabled="true"])'))
      const index = controls.findIndex((button) => button === event.target)
      controls.at((index + (previous ? -1 : 1)) % controls.length)?.focus()
    }
  }

  async function add() {
    if (saving || unavailable || !selected.length) return
    setFailed(false)
    setSaving(systems)
    try {
      await update({ ui: { platforms: [...current, ...selected] } })
      await revalidate()
    } catch {
      setFailed(true)
      return
    } finally {
      setSaving(undefined)
    }
    setDraft(null)
    requestAnimationFrame(() => {
      onAdded?.(selected[0])
      if (surface === 'home' && document.activeElement === document.body) resetFocus()
    })
  }

  if (!enabled || !currentUser || (!open && (!systems.length || hideEmpty || error))) return null

  return (
    <Dialog.Root onOpenChange={changeOpen} open={open}>
      <Dialog.Trigger>
        <Button
          aria-label={label}
          className={surface === 'esde' ? 'esde-add-systems' : undefined}
          data-sn-enabled={surface === 'home' || undefined}
          data-testid={`${surface}-add-systems`}
          disabled={unavailable}
          icon={<AddCircle20Regular aria-hidden />}
          title={label}
          variant='soft'
        >
          <span>{label}</span>
        </Button>
      </Dialog.Trigger>
      <Dialog.Content
        className='flex! flex-col gap-3'
        data-esde-dialog={dialogId}
        data-testid='indexed-systems'
        onKeyDown={handleKey}
        width='32rem'
      >
        <div className='flex flex-wrap items-center justify-between gap-2'>
          <Dialog.Title className='mb-0! pr-0!'>{t('mountedLibrary.addSystems')}</Dialog.Title>
          <Button
            aria-pressed={all}
            data-testid='indexed-select-all'
            disabled={Boolean(saving) || unavailable}
            icon={all ? <Checkmark20Regular aria-hidden /> : undefined}
            onClick={() => setDraft(all ? [] : names)}
            variant={all ? 'soft' : 'ghost'}
          >
            {t('common.selectAll')}
          </Button>
        </div>
        <Dialog.Description>{t('mountedLibrary.addSystemsHelp')}</Dialog.Description>
        <div className='max-h-[48dvh] min-h-16 overflow-y-auto overscroll-contain p-1.5'>
          <CheckboxCards.Root columns='1' size='1' value={selected}>
            {systems.map(({ platform, indexed, unsupported }) => (
              <CheckboxCards.Item
                aria-describedby={`${dialogId}-${platform}`}
                aria-label={t(platformMap[platform].displayNameI18nKey)}
                data-testid={`indexed-system-${platform}`}
                disabled={Boolean(saving) || unavailable}
                key={platform}
                onClick={() => setDraft(selected.includes(platform)
                  ? selected.filter((name) => name !== platform)
                  : [...selected, platform])}
                value={platform}
              >
                <span className='flex min-h-7 flex-1 flex-wrap items-center justify-between gap-x-3'>
                  <strong>{t(platformMap[platform].displayNameI18nKey)}</strong>
                  <span className='text-xs tabular-nums' id={`${dialogId}-${platform}`}>
                    <span data-testid={`indexed-count-${platform}`}>{t('mountedLibrary.indexedCount', { count: indexed })}</span>
                    {unsupported ? ` · ${t('mountedLibrary.unsupportedCount', { count: unsupported })}` : null}
                  </span>
                </span>
              </CheckboxCards.Item>
            ))}
          </CheckboxCards.Root>
        </div>
        {failed || unavailable ? (
          <Callout.Root color='red' role='alert'>
            <Callout.Text>{t(hideEmpty ? 'mountedLibrary.scanning' : 'mountedLibrary.requestFailed')}</Callout.Text>
          </Callout.Root>
        ) : null}
        <div className='flex flex-wrap justify-end gap-2'>
          <Dialog.Close>
            <Button disabled={Boolean(saving)} variant='outline'>{t('common.cancel')}</Button>
          </Dialog.Close>
          <Button
            data-testid='indexed-add'
            disabled={unavailable || !selected.length}
            disabledFocusable={Boolean(saving)}
            loading={Boolean(saving)}
            onClick={add}
          >
            {t('common.add')} ({selected.length})
          </Button>
        </div>
      </Dialog.Content>
    </Dialog.Root>
  )
}
