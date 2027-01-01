import { ArrowDownload20Regular, ArrowSync20Regular, ChevronDown16Regular, ChevronRight16Regular } from '@fluentui/react-icons'
import { sumBy } from 'es-toolkit'
import { Fragment, useId, useState } from 'react'
import { useTranslation } from 'react-i18next'
import useSWR from 'swr'
import { esde, type EsdeDiffFile, type ScraperSettings } from '#@/api/esde.ts'
import { Button } from '#@/ui/index.ts'
import { getFileUrl } from '../utils/file.ts'
import { useAssetLabels } from './tools-assets.tsx'
import { ToolsSystem } from './tools-system.tsx'

interface ToolsExportProps {
  defaultSystem?: string
  systems: ScraperSettings['systems']
  userId: string
}

export function ToolsExport({ defaultSystem, systems, userId }: Readonly<ToolsExportProps>) {
  const { i18n, t } = useTranslation()
  const assets = useAssetLabels()
  const previewId = useId()
  const [system, setSystem] = useState(defaultSystem)
  const [preview, setPreview] = useState<{ path: string; failed?: boolean }>()
  const { data, error, isValidating, mutate } = useSWR(
    { endpoint: 'mounted-library/esde/diff', userId, system, preview: 1 },
    () => esde.diff(system),
    { dedupingInterval: 0, shouldRetryOnError: false, revalidateOnFocus: false },
  )
  const files = !error && !isValidating ? data?.files : undefined
  const bytes = new Intl.NumberFormat(i18n.language, { style: 'unit', unit: 'byte', unitDisplay: 'short' })
  const fieldLabels = new Map([
    ['gameName', t('common.name')],
    ['gameDescription', t('common.description')],
    ['gameDeveloper', t('common.developer')],
    ['gamePublisher', t('common.publisher')],
    ['gameGenres', t('common.genres')],
    ['gameReleaseDate', t('common.released')],
    ['gamePlayers', t('common.players')],
  ])
  const previewLabel = t('esde.tools.preview', 'Preview')
  const download = (
    <>
      <ArrowDownload20Regular aria-hidden />
      {t('esde.tools.download', 'Download ZIP')}
    </>
  )

  function renderPreview({ path, media, games, changedGames }: EsdeDiffFile) {
    if (media?.fileId) {
      if (preview?.failed) {
        return <p role='status'>{t('esde.tools.diffPreviewFailed', 'Preview unavailable. Refresh to try again.')}</p>
      }
      const src = getFileUrl(media.fileId)
      const label = `${assets[media.kind]}: ${path}`
      function unavailable() {
        setPreview((current) => current?.path === path ? { path, failed: true } : current)
      }
      if (media.kind === 'manuals') {
        return <a className='underline' href={src} rel='noopener noreferrer' target='_blank'>{label}</a>
      }
      return media.kind === 'videos' ? (
        <video
          aria-label={label}
          className='mx-auto max-h-64 w-full rounded-md bg-black object-contain'
          controls
          data-testid='esde-diff-video'
          onError={unavailable}
          playsInline
          preload='metadata'
          src={src}
        />
      ) : (
        <img
          alt={label}
          className='mx-auto max-h-64 max-w-full rounded-md object-contain'
          data-testid='esde-diff-image'
          onError={unavailable}
          src={src}
        />
      )
    }
    return (
      <div className='grid gap-4'>
        {games && changedGames && games.length < changedGames ? (
          <p className='text-xs text-(--gray-11)'>{previewLabel}: {games.length} / {changedGames}</p>
        ) : null}
        {games?.map((game) => (
          <section key={game.path}>
            <h4 className='font-mono text-xs font-semibold'>{game.path}</h4>
            <dl className='divide-y divide-(--gray-5)'>
              {game.fields.map(({ field, before, after }) => (
                <div className='py-2' data-field={field} key={field}>
                  <dt className='font-medium'>{fieldLabels.get(field) ?? field}</dt>
                  <dd className='mt-1 grid grid-cols-[1fr_auto_1fr] gap-2'>
                    <div className='min-w-0'>
                      <span className='block text-xs text-(--gray-11)'>{t('esde.tools.before', 'Before')}</span>
                      <span className='whitespace-pre-wrap' data-testid='esde-diff-before'>{before ?? '—'}</span>
                    </div>
                    <span aria-hidden className='self-center'>→</span>
                    <div className='min-w-0'>
                      <span className='block text-xs text-(--gray-11)'>{t('esde.tools.after', 'After')}</span>
                      <span className='whitespace-pre-wrap' data-testid='esde-diff-after'>{after}</span>
                    </div>
                  </dd>
                </div>
              ))}
            </dl>
          </section>
        ))}
      </div>
    )
  }

  return (
    <div className='flex flex-col gap-4'>
      <p>
        {t('esde.tools.merge', 'Back up your desktop ES-DE files first. Merge the exported changes into your gamelists and media instead of replacing them.')}
      </p>
      <div className='flex flex-wrap items-end gap-3'>
        <div className='min-w-0 flex-1 basis-48'>
          <ToolsSystem
            onChange={(next) => {
              setPreview(undefined)
              setSystem(next)
            }}
            system={system}
            systems={systems}
            testId='esde-export-system'
          />
        </div>
        <Button
          icon={<ArrowSync20Regular />}
          loading={isValidating}
          onClick={() => {
            setPreview(undefined)
            return mutate()
          }}
          variant='soft'
        >
          {t('esde.tools.refresh', 'Refresh')}
        </Button>
        <Button asChild={Boolean(files?.length)} data-testid='esde-export' disabled={!files?.length}>
          {files?.length ? <a download='es-de-overlay.zip' href={esde.exportUrl(system)}>{download}</a> : download}
        </Button>
      </div>
      <div aria-busy={isValidating} className='grid min-w-0 gap-3' data-testid='esde-diff'>
        {error ? <p role='alert'>{t('esde.tools.diffFailed', 'Could not load changes. Refresh to try again.')}</p> : null}
        {files?.length === 0 ? <output>{t('esde.tools.noChanges', 'No changes to export.')}</output> : null}
        {files?.length ? (
          <>
            <output className='text-sm font-semibold'>
              {t('esde.tools.files', 'Files')}: {files.length} · {bytes.format(sumBy(files, (file) => file.bytes))}
            </output>
            <table className='w-full table-fixed text-left text-sm'>
              <thead>
                <tr className='border-b border-(--gray-5)'>
                  <th className='w-1/2 py-2' scope='col'>{t('esde.tools.file', 'File')}</th>
                  <th className='py-2 wrap-anywhere' scope='col'>{t('esde.tools.change', 'Change')}</th>
                  <th className='py-2 text-right wrap-anywhere' scope='col'>{t('esde.tools.size', 'Size')}</th>
                </tr>
              </thead>
              <tbody>
                {files.map((file) => {
                  const { path, bytes: size, change, media, changedGames, games } = file
                  const expandable = Boolean(media?.fileId || games?.length)
                  const expanded = expandable && preview?.path === path
                  const label = media
                    ? assets[media.kind]
                    : `${t('esde.tools.changedGames', 'Changed games')}: ${changedGames ?? games?.length}`
                  return (
                    <Fragment key={path}>
                      <tr className='border-b border-(--gray-5) wrap-anywhere' data-change={change}>
                        <th className='py-2 pr-2 font-normal' scope='row'>
                          <span className='block font-mono text-xs'>{path}</span>
                          {expandable ? (
                            <Button
                              aria-controls={expanded ? previewId : undefined}
                              aria-expanded={expanded}
                              aria-label={`${previewLabel}: ${label} · ${path}`}
                              className='mt-1 max-w-full text-left!'
                              data-kind={media?.kind}
                              data-testid={media ? 'esde-diff-media' : 'esde-diff-games'}
                              icon={expanded ? <ChevronDown16Regular /> : <ChevronRight16Regular />}
                              onClick={() => setPreview(expanded ? undefined : { path })}
                              size='1'
                              variant='soft'
                            >
                              {label}
                            </Button>
                          ) : changedGames != null ? (
                            <span className='text-xs text-(--gray-11)'>{label}</span>
                          ) : null}
                        </th>
                        <td>{change === 'added' ? t('esde.tools.added', 'Added') : t('esde.tools.modified', 'Modified')}</td>
                        <td className='text-right tabular-nums'>{bytes.format(size)}</td>
                      </tr>
                      {expanded ? (
                        <tr>
                          <td className='p-2' colSpan={3}>
                            <div
                              aria-label={`${previewLabel}: ${path}`}
                              className='rounded-md bg-(--gray-2) p-3 wrap-anywhere'
                              data-testid='esde-diff-preview'
                              id={previewId}
                              role='region'
                            >
                              {renderPreview(file)}
                            </div>
                          </td>
                        </tr>
                      ) : null}
                    </Fragment>
                  )
                })}
              </tbody>
            </table>
          </>
        ) : null}
      </div>
    </div>
  )
}
