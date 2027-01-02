import { Trans, useTranslation } from 'react-i18next'
import { metadata } from '#@/constants/metadata.ts'
import { IndexedSystems } from '../../components/indexed-systems.tsx'
import { useMountedLibrary } from '../../hooks/use-mounted-library.ts'
import { useUploadPlatforms } from '../../hooks/use-upload-platforms.ts'
import { UploadSelectButton } from '../../platform/components/upload-select-button.tsx'

export function HomeEmpty() {
  const { t } = useTranslation()
  const { hideEmpty } = useMountedLibrary()
  const uploadPlatforms = useUploadPlatforms()
  if (hideEmpty) {
    return null
  }

  return (
    <div className='mt-[min(5rem,8dvh)] flex flex-col items-center justify-center gap-2 py-[min(4rem,6dvh)] text-sm lg:text-xl'>
      <span className='icon-[mdi--package-variant] size-32 text-zinc-300' />
      <div className='text-(--gray-11)'>
        {t('home.welcomeTitle', {
          title: metadata.title,
        })}
      </div>
      <IndexedSystems surface='home' />
      {uploadPlatforms.length ? (
        <div className='inline-flex items-center gap-1 text-(--gray-11)'>
          <Trans
            components={{
              1: <UploadSelectButton variant='soft' />,
            }}
            i18nKey='empty.uploadRomsToGetStarted'
          />
        </div>
      ) : null}
    </div>
  )
}
