import { useMemo } from 'react'
import { useTranslation } from 'react-i18next'
import { getLaunchIssue, type LaunchCandidate, useLaunchIssue } from '../components/game-buttons/launch-checks.ts'
import { usePreference } from '../hooks/use-preference.ts'

export function useGameReadiness(rom?: LaunchCandidate): { blocked: boolean; summary: string } {
  const issue = useLaunchIssue(rom)
  return { blocked: Boolean(issue), summary: issue?.summary ?? '' }
}

export function useGameReadinessSummaries(roms: readonly LaunchCandidate[]) {
  const { t } = useTranslation()
  const { preference } = usePreference()
  return useMemo(() => roms.map((rom) => getLaunchIssue(rom, preference, t)?.summary), [preference, roms, t])
}
