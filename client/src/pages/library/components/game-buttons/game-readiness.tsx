import { Trans, useTranslation } from 'react-i18next'
import { useLoaderData } from 'react-router'
import type { Rom } from '#@/api/models.ts'
import { metadata } from '#@/constants/metadata.ts'
import { isMountedOnlyPlatform, platformMap } from '#@/constants/platform.ts'
import { useSettingsDialogOpen, useSettingsDialogTabName } from '#@/pages/library/atoms.ts'
import { useMountedLibrary } from '#@/pages/library/hooks/use-mounted-library.ts'
import { biosLabel, hasAlternativeBioses } from '#@/pages/library/utils/platform-firmware.ts'
import { Button, Callout, Tooltip } from '#@/ui/index.ts'
import type { LibraryLoaderData } from '#@/utils/client/loader-data.ts'
import type { LaunchIssue } from './launch-checks.ts'

interface GameReadinessProps {
  issue: LaunchIssue
  rom: Rom
}

export function GameReadiness({ issue, rom }: Readonly<GameReadinessProps>) {
  const { t } = useTranslation()
  const { currentUser, canRestoreMountedGames } = useLoaderData<LibraryLoaderData>()
  const { enabled } = useMountedLibrary()
  const [, setSettingsDialogOpen] = useSettingsDialogOpen()
  const [, setSettingsDialogTabName] = useSettingsDialogTabName()
  const { platform, mountedSource } = rom
  const biosList = issue.kind === 'bios' ? issue.bioses.map(({ name }) => biosLabel(name)).join(', ') : ''

  function openSettings(tab: 'emulating' | 'romMetadata') {
    setSettingsDialogTabName(tab)
    setSettingsDialogOpen(true)
  }

  if (issue.kind === 'media' || mountedSource || isMountedOnlyPlatform(platform)) {
    const canScan = enabled && canRestoreMountedGames && Boolean(currentUser)
    const alternatives = issue.kind === 'bios' && hasAlternativeBioses(platform) && issue.bioses.length > 1
    return (
      <Callout.Root color='amber' data-testid='game-readiness' role='group'>
        <Callout.Icon>
          <span className='icon-[mdi--alert-outline] size-5' />
        </Callout.Icon>
        <Callout.Text as='div' className='grid min-w-0 gap-2 text-left wrap-anywhere whitespace-normal text-(--colorNeutralForeground1)'>
          {issue.kind === 'media' ? (
            <p><strong>{mountedSource?.path || rom.fileName}</strong> · {issue.reason}</p>
          ) : canScan ? (
            <p>{t(alternatives ? 'bios.mountedAlternative' : 'bios.mountedRequired', {
              biosList, platform: t(platformMap[platform].displayNameI18nKey),
            })}</p>
          ) : (
            <p><strong>{alternatives ? t('bios.oneOf') : `${t('esde.browse.missingBios')}:`}</strong> {biosList}</p>
          )}
          {canScan ? (
            <Button
              aria-haspopup='dialog'
              className='min-h-10! justify-self-start'
              data-sn-enabled
              data-testid='game-readiness-settings'
              onClick={() => openSettings('romMetadata')}
              title={`${t('nav.settings')} › ${t('settings.romMetadata')} › ${t('mountedLibrary.scan')}`}
            >
              {t('esde.browse.scanSettings')}
            </Button>
          ) : (
            <p>{t('esde.browse.askAdmin')}</p>
          )}
        </Callout.Text>
      </Callout.Root>
    )
  }

  const tooltipTrigger = (
    <Tooltip content={t('bios.description', { title: metadata.title })}>
      <span className='inline-flex cursor-help items-center gap-0.5 underline decoration-dashed'>
        {t('common.bios')} <span className='icon-[mdi--question-mark-circle-outline]' />
      </span>
    </Tooltip>
  )

  return (
    <Callout.Root data-testid='game-readiness' role='group'>
      <Callout.Icon>
        <span className='icon-[mdi--lock] size-5' />
      </Callout.Icon>
      <Callout.Text>
        <Trans
          components={{
            strong: <b />,
            tooltip: tooltipTrigger,
          }}
          i18nKey='bios.requiredForLaunch'
          values={{ biosList }}
        />{' '}
        <Button
          aria-haspopup='dialog'
          className='-mt-1!'
          data-sn-enabled
          data-testid='game-readiness-settings'
          onClick={() => openSettings('emulating')}
          size='1'
        >
          <span className='icon-[mdi--cog]' /> {t('upload.uploadEllipsis')}
        </Button>
      </Callout.Text>
    </Callout.Root>
  )
}
