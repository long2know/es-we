import { Button, Callout, HoverCard } from '#@/ui/index.ts'
import { clsx } from 'clsx'
import { attemptAsync } from 'es-toolkit'
import { type MouseEvent, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { generatePath, useRevalidator } from 'react-router'
import { getMountedCatalogPlatform } from '#@/constants/mounted-library.ts'
import { isAmigaPlatform, isExtendedPlatform, platformMap } from '#@/constants/platform.ts'
import type { GameCorePreference } from '#@/api/models.ts'
import { useLaunchButton } from '#@/pages/library/atoms.ts'
import { useEmulator } from '#@/pages/library/components/emulator-portal/hooks/use-emulator.ts'
import { useFocusIndicator } from '#@/pages/library/hooks/use-focus-indicator.ts'
import { useRom } from '#@/pages/library/hooks/use-rom.ts'
import { getFileUrl } from '#@/pages/library/utils/file.ts'
import { routes } from '#@/pages/routes.ts'
import { LaunchButton } from '../../platform/rom/components/launch-button.tsx'
import { EmulatorPortal } from '../emulator-portal/emulator-portal.tsx'
import { EmulatorSessionProvider } from '../emulator-portal/emulator-session-provider.tsx'
import { NavigatableLink } from '../navigatable-link.tsx'
import { BioseMissingMessage } from './biose-missing-message.tsx'
import { GameCoreSelect } from './game-core-select.tsx'
import { needsLaunchGesture, useLaunchError, useMissingBioses, useUnsupportedReason } from './launch-checks.ts'

export function GameButtons({ gameCorePreference }: Readonly<{ gameCorePreference?: GameCorePreference | null }>) {
  const rom = useRom()
  const { t } = useTranslation()
  const [isChangingCore, setIsChangingCore] = useState(false)
  const unsupportedReason = useUnsupportedReason()
  const missingBioses = useMissingBioses()

  const platformName = t(platformMap[rom.platform].displayNameI18nKey)

  if (unsupportedReason) {
    return (
      <Callout.Root role='alert'>
        <Callout.Icon>
          <span className='icon-[mdi--warning]' />
        </Callout.Icon>
        <Callout.Text>{unsupportedReason}</Callout.Text>
      </Callout.Root>
    )
  }

  return (
    <EmulatorSessionProvider>
      <div>
        {missingBioses.length ? (
          <div role='alert'>
            <BioseMissingMessage bioses={missingBioses} />
          </div>
        ) : (
          <GameButtonsContent isChangingCore={isChangingCore} />
        )}
        {gameCorePreference ? (
          <div className='mt-3'>
            <GameCoreSelect
              gameCorePreference={gameCorePreference}
              isPending={isChangingCore}
              key={rom.id}
              rom={rom}
              setIsPending={setIsChangingCore}
            />
          </div>
        ) : null}
        {isExtendedPlatform(rom.platform) ? (
          <p className='mt-2 text-sm opacity-75'>{t(platformMap[rom.platform].info.notesI18nKey)}</p>
        ) : isAmigaPlatform(rom.platform) || ['psx', 'n64'].includes(rom.platform) ? (
          <div className='mt-1 text-sm opacity-60'>
            {t('platform.emulationExperimental', { platform: platformName })}
            {getMountedCatalogPlatform(rom.platform, rom.mountedSource?.path) === 'amigacd32' ? (
              <p>{t('platform.amigaCD32Note')}</p>
            ) : null}
            {rom.platform === 'cdtv' ? <p>{t('platform.cdtvNote')}</p> : null}
          </div>
        ) : null}
      </div>
    </EmulatorSessionProvider>
  )
}

function GameButtonsContent({ isChangingCore }: Readonly<{ isChangingCore: boolean }>) {
  const { t } = useTranslation()
  const { platform } = useRom()
  const { state: revalidationState } = useRevalidator()
  const {
    error,
    isPreparing,
    launch,
    startFailure,
    prepare,
    resumeState: state,
    setStartFailure,
  } = useEmulator()
  const [, setLaunchButton] = useLaunchButton()
  const { syncStyle } = useFocusIndicator()
  const isPending = isPreparing || isChangingCore || revalidationState !== 'idle'
  const launchError = useLaunchError(error, startFailure === 'playlist')

  function handleClickCommon(event: MouseEvent<HTMLButtonElement>) {
    const button = event.currentTarget
    if (button) {
      setLaunchButton(button)
      button.blur()
      syncStyle()
    }
  }

  async function handleClickContinue(event: MouseEvent<HTMLButtonElement>) {
    if (isPending || (needsLaunchGesture && !event?.clientX && !event?.clientY)) {
      event.preventDefault()
      event.stopPropagation()
      return
    }

    handleClickCommon(event)
    await launch({ withState: true })
  }

  async function handleClickStart(event: MouseEvent<HTMLButtonElement>) {
    if (isPending || (needsLaunchGesture && !event?.clientX && !event?.clientY)) {
      event.preventDefault()
      event.stopPropagation()
      return
    }
    handleClickCommon(event)
    await launch()
  }

  async function handleClickRetry() {
    if (!isPending) {
      setStartFailure()
      await attemptAsync(prepare)
    }
  }

  if (!isPending && (error || startFailure)) {
    return (
      <div
        className='flex min-h-16 w-full items-center justify-center gap-2 rounded bg-(--accent-3) p-2 lg:w-80'
        role='alert'
      >
        <span className='icon-[mdi--warning-decagram] shrink-0' />
        <span className='text-sm opacity-60'>{launchError}</span>
        <Button autoFocus={startFailure === 'platform'} data-sn-enabled onClick={handleClickRetry} size='1' type='button'>
          <span className='icon-[mdi--reload]' />
          {t('common.retry')}
        </Button>
        {startFailure === 'platform' ? (
          <Button asChild size='1' variant='ghost'>
            <NavigatableLink to={generatePath(routes.libraryPlatform, { platform })}>{t('common.back')}</NavigatableLink>
          </Button>
        ) : null}
      </div>
    )
  }

  return (
    <div className='flex w-full flex-col gap-4 xl:flex-row'>
      {state ? (
        <LaunchButton disabled={isPending} onClick={handleClickContinue}>
          <span
            className={clsx(
              'absolute left-10',
              isPending
                ? 'icon-[svg-spinners--180-ring]'
                : [
                    'size-6',
                    needsLaunchGesture ? 'icon-[mdi--gesture-touch]' : 'icon-[mdi--arrow-u-right-top-bold]',
                  ],
            )}
          />
          <span className='flex-1 text-2xl font-semibold'>{t('common.continue')}</span>
          <HoverCard.Root>
            <HoverCard.Trigger>
              <img
                alt={t('common.state')}
                className='absolute right-3 size-10 rounded-sm border-2 border-white bg-neutral-200 object-cover shadow'
                src={getFileUrl(state.thumbnailFileId)}
              />
            </HoverCard.Trigger>
            <HoverCard.Content align='center' hideWhenDetached side='top' size='1'>
              <img
                alt={t('common.state')}
                className='size-48 cursor-pointer rounded-sm border-2 border-white bg-neutral-200 object-cover shadow'
                src={getFileUrl(state.thumbnailFileId)}
              />
            </HoverCard.Content>
          </HoverCard.Root>
        </LaunchButton>
      ) : null}

      <LaunchButton disabled={isPending} onClick={handleClickStart} variant={state ? 'outline' : 'solid'}>
        <span
          className={clsx(
            'absolute left-10',
            isPending
              ? 'icon-[svg-spinners--180-ring]'
              : ['size-6', needsLaunchGesture ? 'icon-[mdi--gesture-touch]' : 'icon-[mdi--play]'],
          )}
        />
        <span className='flex-1 text-2xl font-semibold'>{t('emulator.start')}</span>
      </LaunchButton>

      <EmulatorPortal />
    </div>
  )
}
