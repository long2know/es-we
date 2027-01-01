import { Field, Input } from '@fluentui/react-components'
import { CheckmarkCircle20Filled, Search20Regular } from '@fluentui/react-icons'
import { DateTime } from 'luxon'
import { useEffect, useRef, useState, type SubmitEvent } from 'react'
import { useTranslation } from 'react-i18next'
import {
  esde,
  type ScraperAsset,
  type ScraperMatches,
  type ScraperProvider,
  type ScraperResult,
  type ScraperSelection,
} from '#@/api/esde.ts'
import type { Rom } from '#@/api/models.ts'
import { esdeMediaKinds } from '#@/constants/mounted-library.ts'
import { Button, Callout } from '#@/ui/index.ts'
import { ToolsAssets, useAssetLabels } from './tools-assets.tsx'
import { ToolsCandidate } from './tools-candidate.tsx'

interface ToolsMatchProps {
  rom: Rom
  provider: ScraperProvider
  disabled: boolean
  onApplied: () => void
}

export function ToolsMatch({ rom, provider, disabled, onApplied }: Readonly<ToolsMatchProps>) {
  const { t } = useTranslation()
  const labels = useAssetLabels()
  const searchRequest = useRef<AbortController>(undefined)
  const [query, setQuery] = useState('')
  const [matches, setMatches] = useState<ScraperMatches>()
  const [index, setIndex] = useState(0)
  const [selection, setSelection] = useState<ScraperSelection>()
  const [operation, setOperation] = useState<'search' | 'apply'>()
  const [error, setError] = useState<string>()
  const [result, setResult] = useState<ScraperResult>()
  const candidate = matches?.candidates[index]
  const available: ScraperAsset[] = [
    'metadata',
    ...esdeMediaKinds.filter((kind) => candidate?.media.some((item) => item.kind === kind)),
  ]
  const selected = selection ?? { assets: available, overwrite: [] }
  const inactive = disabled || Boolean(operation)

  useEffect(() => () => searchRequest.current?.abort(), [])

  function select(next: number) {
    setIndex(next)
    setSelection(undefined)
    setError(undefined)
  }

  function reset() {
    select(0)
    setMatches(undefined)
    setResult(undefined)
  }

  async function search(event: SubmitEvent<HTMLFormElement>) {
    event.preventDefault()
    if (inactive) {
      return
    }
    reset()
    setOperation('search')
    const controller = new AbortController()
    searchRequest.current = controller
    try {
      setMatches(await esde.search({ romId: rom.id, provider, query: query.trim() || undefined }, controller.signal))
    } catch {
      if (!controller.signal.aborted) {
        setError(t('esde.tools.searchFailed', 'Search failed. Check the provider settings and try again.'))
      }
    } finally {
      setOperation(undefined)
    }
  }

  async function apply() {
    if (inactive || !candidate || !matches || !selected.assets.length) {
      return
    }
    setOperation('apply')
    setError(undefined)
    try {
      const response = await esde.apply({
        romId: rom.id,
        snapshot: matches.snapshot,
        candidateId: candidate.candidateId,
        ...selected,
      })
      reset()
      setResult(response)
      onApplied()
    } catch (cause) {
      if (cause instanceof Response && [400, 404, 409, 410].includes(cause.status)) {
        reset()
        setError(t('esde.tools.stale', 'This match expired or the game changed. Search again before applying.'))
      } else {
        setError(t('esde.tools.applyFailed', 'Could not apply this match. Check the provider and try again.'))
      }
    } finally {
      setOperation(undefined)
    }
  }

  return (
    <div className='flex flex-col gap-4'>
      <form autoComplete='off' className='flex flex-col gap-2' method='post' onSubmit={search}>
        <div className='flex flex-wrap items-end gap-2'>
          <Field className='min-w-0 flex-1 basis-56' label={t('esde.tools.query', 'Search title (optional)')}>
            <Input
              disabled={inactive}
              maxLength={120}
              name='query'
              onChange={(_, { value }) => {
                setQuery(value)
                reset()
              }}
              placeholder={rom.gameName || rom.fileName}
              type='search'
              value={query}
            />
          </Field>
          <Button
            data-testid='scraper-search'
            disabled={inactive}
            icon={<Search20Regular />}
            loading={operation === 'search'}
            type='submit'
          >
            {t('esde.tools.search', 'Find matches')}
          </Button>
        </div>
        <p className='text-sm text-(--gray-11)'>
          {t('esde.tools.automatic', 'Leave blank for automatic matching. The ROM is never uploaded.')}
        </p>
      </form>

      {matches && !candidate ? (
        <output>{t('esde.tools.noMatches', 'No matches found. Try a different title or provider.')}</output>
      ) : null}
      {matches && candidate ? (
        <>
          <ul aria-label={t('esde.tools.matches', 'Matches')} className='grid min-w-0 gap-2 sm:grid-cols-2'>
            {matches.candidates.map(({ candidateId, metadata }, i) => {
              const year = metadata.gameReleaseDate != null
                ? DateTime.fromMillis(metadata.gameReleaseDate, { zone: 'utc' }).year
                : undefined
              return (
                <li className='min-w-0' key={candidateId}>
                  <Button
                    aria-pressed={index === i}
                    className='h-full w-full justify-start! p-3! text-left!'
                    data-testid='scraper-candidate'
                    disabled={inactive}
                    onClick={() => select(i)}
                    variant={index === i ? 'soft' : 'outline'}
                  >
                    <span className='grid min-w-0 flex-1 gap-1 wrap-anywhere'>
                      <span>{metadata.gameName}</span>
                      <span className='text-xs'>{[year, metadata.gameDeveloper].filter(Boolean).join(' · ')}</span>
                      <span className='line-clamp-2 text-xs font-normal'>{metadata.gameDescription}</span>
                    </span>
                    {index === i ? <CheckmarkCircle20Filled aria-hidden /> : null}
                  </Button>
                </li>
              )
            })}
          </ul>
          <ToolsCandidate candidate={candidate} key={candidate.candidateId} />
          <ToolsAssets
            available={available}
            disabled={inactive}
            existing={matches.existing}
            onChange={setSelection}
            selection={selected}
          />
          <div className='flex justify-end'>
            <Button
              data-testid='scraper-apply'
              disabled={inactive || !selected.assets.length}
              loading={operation === 'apply'}
              onClick={apply}
            >
              {t('esde.tools.apply', 'Apply selected assets')}
            </Button>
          </div>
        </>
      ) : null}
      {error ? <p className='text-(--red-11)' role='alert'>{error}</p> : null}
      {result ? (
        <Callout.Root role='status'>
          <Callout.Text>
            {t('esde.tools.written', 'Written')}: {result.written.map((asset) => labels[asset]).join(', ') || '—'}
          </Callout.Text>
          <Callout.Text>
            {t('esde.tools.skipped', 'Skipped')}: {result.skipped.map((asset) => labels[asset]).join(', ') || '—'}
          </Callout.Text>
        </Callout.Root>
      ) : null}
    </div>
  )
}
