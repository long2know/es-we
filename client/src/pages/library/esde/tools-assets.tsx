import { Badge, Checkbox } from '@fluentui/react-components'
import { useTranslation } from 'react-i18next'
import type { ScraperAsset, ScraperSelection } from '#@/api/esde.ts'

export function useAssetLabels() {
  const { t } = useTranslation()
  return {
    metadata: t('esde.tools.metadata', 'Metadata'),
    covers: t('esde.tools.covers', 'Covers'),
    '3dboxes': t('esde.tools.boxes', '3D boxes'),
    miximages: t('esde.tools.miximages', 'Miximages'),
    screenshots: t('esde.tools.screenshots', 'Screenshots'),
    videos: t('esde.tools.videos', 'Videos'),
    manuals: t('esde.tools.manuals', 'Manuals'),
    marquees: t('esde.tools.marquees', 'Marquees'),
  }
}

interface ToolsAssetsProps {
  available: ScraperAsset[]
  existing?: ScraperAsset[]
  disabled: boolean
  missingOnly?: boolean
  selection: ScraperSelection
  onChange: (selection: ScraperSelection) => void
}

function toggle(list: ScraperAsset[], kind: ScraperAsset, checked: boolean) {
  return checked ? [...list, kind] : list.filter((item) => item !== kind)
}

export function ToolsAssets({ available, disabled, existing, missingOnly, selection, onChange }: Readonly<ToolsAssetsProps>) {
  const { t } = useTranslation()
  const labels = useAssetLabels()
  const { assets, overwrite } = selection
  const overwriteLabel = t('esde.tools.overwrite', 'Overwrite')

  return (
    <fieldset className='min-w-0'>
      <legend className='font-semibold'>{t('esde.tools.assets', 'What to import')}</legend>
      <p className='mt-1 mb-3 text-sm text-(--gray-11)'>
        {t('esde.tools.fillGaps', 'Only missing data is filled unless you choose Overwrite. Manual edits are protected.')}
      </p>
      <div className='grid gap-2 sm:grid-cols-2'>
        {available.map((kind) => {
          const selected = assets.includes(kind)
          const present = existing?.includes(kind)
          return (
            <div
              className='flex flex-wrap items-center justify-between gap-x-1 rounded-md border border-(--gray-5) p-1'
              key={kind}
            >
              <Checkbox
                checked={selected}
                data-testid={`scraper-asset-${kind}`}
                disabled={disabled}
                label={labels[kind]}
                onChange={(_, { checked }) => {
                  const next = toggle(assets, kind, checked === true)
                  onChange({ assets: next, overwrite: overwrite.filter((asset) => next.includes(asset)) })
                }}
              />
              {present ? (
                <Badge appearance='tint' color='informative' size='small'>
                  {t('esde.tools.present', 'Existing')}
                </Badge>
              ) : null}
              {!existing || present ? (
                <Checkbox
                  aria-label={`${overwriteLabel}: ${labels[kind]}`}
                  checked={overwrite.includes(kind)}
                  data-testid={`scraper-overwrite-${kind}`}
                  disabled={disabled || missingOnly || !selected}
                  label={overwriteLabel}
                  onChange={(_, { checked }) => onChange({ assets, overwrite: toggle(overwrite, kind, checked === true) })}
                />
              ) : null}
            </div>
          )
        })}
      </div>
    </fieldset>
  )
}
