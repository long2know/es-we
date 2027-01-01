import { clsx } from 'clsx'
import { useId, useState } from 'react'
import { useTranslation } from 'react-i18next'
import { esde, type ScraperCandidate } from '#@/api/esde.ts'
import { useDate } from '../hooks/use-date.ts'
import { useAssetLabels } from './tools-assets.tsx'

export function ToolsCandidate({ candidate }: Readonly<{ candidate: ScraperCandidate }>) {
  const { t } = useTranslation()
  const labels = useAssetLabels()
  const { formatDate } = useDate()
  const heading = useId()
  const [failed, setFailed] = useState<string[]>([])
  const { metadata, media } = candidate
  const fields = [
    [t('esde.tools.developer', 'Developer'), metadata.gameDeveloper],
    [t('esde.tools.publisher', 'Publisher'), metadata.gamePublisher],
    [t('esde.tools.genre', 'Genre'), metadata.gameGenres],
    [
      t('esde.tools.release', 'Release date'),
      metadata.gameReleaseDate != null ? formatDate(new Date(metadata.gameReleaseDate)) : undefined,
    ],
    [t('esde.tools.players', 'Players'), metadata.gamePlayers],
  ]

  return (
    <article
      aria-labelledby={heading}
      className='grid min-w-0 gap-3 rounded-lg bg-(--gray-2) p-4 wrap-anywhere'
      data-testid='scraper-details'
    >
      <h3 className='text-lg font-semibold' id={heading}>
        {metadata.gameName}
      </h3>
      <dl className='flex flex-wrap gap-x-6 gap-y-2 text-sm'>
        {fields.map(([label, value]) =>
          value != null && value !== '' ? (
            <div key={label}>
              <dt className='text-xs text-(--gray-11)'>{label}</dt>
              <dd className='font-medium'>{value}</dd>
            </div>
          ) : null,
        )}
      </dl>
      {metadata.gameDescription ? <p className='text-sm whitespace-pre-line'>{metadata.gameDescription}</p> : null}
      <div className='grid grid-cols-2 gap-3 sm:grid-cols-4'>
        {media.map(({ kind, previewId }) => {
          if (!previewId || kind === 'manuals' || !/^[\w-]+$/u.test(previewId)) {
            return null
          }
          const src = esde.previewUrl(previewId)
          const label = `${labels[kind]}: ${metadata.gameName}`
          function unavailable() {
            setFailed((current) => [...current, kind])
          }
          return (
            <figure className={clsx('min-w-0', kind === 'videos' && 'col-span-2')} key={kind}>
              {failed.includes(kind) ? (
                <p className='text-sm' role='status'>
                  {t('esde.tools.previewFailed', 'Preview unavailable. Search again to refresh it.')}
                </p>
              ) : kind === 'videos' ? (
                <video
                  aria-label={label}
                  className='h-40 w-full rounded-md bg-black object-contain'
                  controls
                  data-testid='scraper-preview-videos'
                  onError={unavailable}
                  playsInline
                  preload='metadata'
                  src={src}
                />
              ) : (
                <img
                  alt={label}
                  className='h-40 w-full rounded-md object-contain'
                  data-testid={`scraper-preview-${kind}`}
                  onError={unavailable}
                  src={src}
                />
              )}
              <figcaption className='mt-1 text-center text-xs text-(--gray-11)'>{labels[kind]}</figcaption>
            </figure>
          )
        })}
      </div>
    </article>
  )
}
