import { ChevronDown20Regular, ChevronUp20Regular, Home20Regular } from '@fluentui/react-icons'
import { clsx } from 'clsx'
import { useId, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { isExtendedPlatform, isMountedOnlyPlatform, platformMap, type PlatformName } from '#@/constants/platform.ts'
import { routes } from '#@/pages/routes.ts'
import { Button } from '#@/ui/index.ts'
import { getPlatformBanner, getPlatformDevicePhoto } from '#@/utils/client/library.ts'
import { useDate } from '../../hooks/use-date.ts'
import { useIsDemo } from '../../hooks/use-demo.ts'
import { CompanyLogo } from '../../platform/components/company-logo.tsx'
import { NavigatableLink } from '../navigatable-link.tsx'
import { DeviceNotes } from './device-notes.tsx'

export function DeviceInfo({ compact, platform }: Readonly<{ compact: boolean; platform: PlatformName }>) {
  const { t } = useTranslation()
  const { formatDate, formatDateRelative, isValidDate } = useDate()
  const isDemo = useIsDemo()
  const detailsId = useId()
  const [expanded, setExpanded] = useState(false)

  const platformData = platformMap[platform]
  const name = t(platformData.displayNameI18nKey)
  const heading = compact ? (
    <div className='flex min-w-0 items-center gap-2 landscape:grow'>
      <Button asChild className='size-10 shrink-0' size='3' variant='ghost'>
        <NavigatableLink aria-label={t('nav.home')} to={isDemo ? routes.demoHome : routes.libraryHome}>
          <Home20Regular aria-hidden />
        </NavigatableLink>
      </Button>
      <h1 className='min-w-0 flex-1 text-lg font-semibold wrap-anywhere sm:text-xl'>{name}</h1>
      {platformData.info ? (
        <Button
          aria-controls={detailsId}
          aria-expanded={expanded}
          aria-label={`${t('esde.browse.details')} · ${name}`}
          className='shrink-0'
          data-sn-enabled
          data-testid='classic-platform-info'
          onClick={() => setExpanded(!expanded)}
          size='3'
          variant='soft'
        >
          {t('esde.browse.details')}
          {expanded ? <ChevronUp20Regular aria-hidden /> : <ChevronDown20Regular aria-hidden />}
        </Button>
      ) : null}
    </div>
  ) : null
  if (!platformData.info) {
    return heading ?? <h1 className='text-5xl font-semibold'>{name}</h1>
  }

  const { info } = platformData
  const local = isExtendedPlatform(platform)
  const banner = getPlatformBanner(platform)
  const devicePhoto = getPlatformDevicePhoto(platform)

  let { developer, manufacturer } = info
  if (platform === 'arcade') {
    developer = t('common.variousCompanies')
    manufacturer = t('common.variousCompanies')
  }

  if (developer?.toLowerCase().includes('nintendo')) {
    developer = 'Nintendo'
  }
  if (manufacturer?.toLowerCase().includes('nintendo')) {
    manufacturer = 'Nintendo'
  }

  if (developer?.toLowerCase().includes('atari')) {
    developer = 'Atari'
  }
  if (manufacturer?.toLowerCase().includes('atari')) {
    manufacturer = 'Atari'
  }

  return (
    <div className='flex flex-col gap-2 max-lg:landscape:contents lg:flex-row lg:gap-0'>
      {heading}
      <div
        className={clsx(
          'flex-1 flex-col gap-3 max-lg:landscape:order-last max-lg:landscape:basis-full lg:gap-8',
          compact && !expanded ? 'hidden' : 'flex',
        )}
        data-testid='classic-platform-details'
        id={detailsId}
      >
        {compact ? null : (
          <h1 className='flex items-center gap-3'>
            <img alt={name} className='h-16 w-auto lg:px-8' loading='lazy' src={banner} />
            {isMountedOnlyPlatform(platform) ? (
              <span aria-hidden className='text-3xl font-bold tracking-tight italic lg:-ml-6 lg:text-4xl'>
                {name}
              </span>
            ) : null}
          </h1>
        )}

        <div className='rounded bg-(--gray-a3) p-4 lg:px-8'>
          <div className='flex flex-col gap-3 lg:flex-row lg:gap-8 lg:*:min-w-36'>
            <div>
              <div className='flex h-6 items-center gap-2 font-semibold'>
                <span className='icon-[mdi--calendar]' />
                <span>{t('common.released')}</span>
              </div>
              <div className='mt-1 pl-6'>
                {isValidDate(info.releaseDate) ? (
                  <>
                    {info.releaseDate.length < 10 ? info.releaseDate : formatDate(info.releaseDate)}
                    <span className='ml-1.5 text-xs opacity-50'>{formatDateRelative(info.releaseDate)}</span>
                  </>
                ) : (
                  <span className='opacity-40'>{t('common.unknown')}</span>
                )}
              </div>
            </div>

            {manufacturer === developer ? (
              <div>
                <div className='flex h-6 items-center gap-2 font-semibold'>
                  <span className='icon-[mdi--factory]' />
                  <span>
                    {t('common.developer')} & {t('common.manufacturer')}
                  </span>
                </div>
                <div className='mt-1 pl-6'>
                  {local ? manufacturer : <CompanyLogo className='h-5' company={manufacturer || ''} fallback={manufacturer} />}
                </div>
              </div>
            ) : (
              <>
                <div>
                  <div className='flex h-6 items-center gap-2 font-semibold'>
                    <span className='icon-[mdi--factory]' />
                    <span>{t('common.developer')}</span>
                  </div>
                  <div className='mt-1 pl-6'>
                    {local ? developer : <CompanyLogo className='h-5' company={developer || ''} fallback={developer} />}
                  </div>
                </div>
                <div>
                  <div className='flex h-6 items-center gap-2 font-semibold'>
                    <span className='icon-[mdi--factory]' />
                    <span>{t('common.manufacturer')}</span>
                  </div>
                  <div className='mt-1 pl-6'>
                    {local ? manufacturer : <CompanyLogo className='h-5' company={manufacturer || ''} fallback={manufacturer} />}
                  </div>
                </div>
              </>
            )}
          </div>
        </div>
        {info.notesI18nKey ? <DeviceNotes key={platform} notes={t(info.notesI18nKey)} /> : null}
      </div>

      <div className='hidden w-lg shrink-0 pt-20 lg:block'>
        <img
          alt={name}
          className='motion-preset-oscillate motion-duration-2400 mx-auto aspect-video w-4/5 object-contain object-center drop-shadow-2xl [--motion-loop-translate-y:8px]'
          loading='lazy'
          src={devicePhoto}
        />
      </div>
    </div>
  )
}
