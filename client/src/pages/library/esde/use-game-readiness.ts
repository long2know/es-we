import type { TFunction } from 'i18next'
import { useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import type { Rom } from '#@/api/models.ts'
import type { ResolvedPreference } from '#@/constants/preference.ts'
import { getLaunchIssue, type LaunchCandidate } from '../components/game-buttons/launch-checks.ts'
import { usePreference } from '../hooks/use-preference.ts'

type BrowseGame = LaunchCandidate & Pick<Rom, 'canResume'>

function getGameReadiness(rom: BrowseGame | undefined, preference: ResolvedPreference, t: TFunction) {
  const issue = rom && getLaunchIssue(rom, preference, t)
  const canResume = !issue && rom?.canResume === true
  const action = !rom ? 'common.confirm' : issue ? 'esde.browse.unavailable' : canResume ? 'game.resume' : 'esde.browse.play'
  return { action: t(action), blocked: Boolean(issue), canResume, summary: issue?.summary ?? '' }
}

export function useGameReadiness(rom?: BrowseGame) {
  const { t } = useTranslation()
  const { preference } = usePreference()
  return getGameReadiness(rom, preference, t)
}

export function useGameReadinessSummaries(roms: readonly BrowseGame[]) {
  const { t } = useTranslation()
  const { preference } = usePreference()
  return useMemo(() => roms.map((rom) => getGameReadiness(rom, preference, t)), [preference, roms, t])
}
