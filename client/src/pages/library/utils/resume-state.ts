import type { Rom, State } from '#@/api/models.ts'
import { type CoreName, supportsSaveStates } from '#@/constants/core.ts'
import { isCompatiblePlaylistState } from '#@/constants/mounted-library.ts'
import { platformMap } from '#@/constants/platform.ts'

export function getCompatibleSnapshot(rom: Rom, userId: string | undefined, core: CoreName, state?: State | null) {
  const source = rom.mountedSource
  if (
    !state || !userId || state.userId !== userId || state.romId !== rom.id || state.platform !== rom.platform ||
    state.status !== 1 || typeof state.fileId !== 'string' || !state.fileId.trim() ||
    state.core !== core || !supportsSaveStates(core) || !platformMap[rom.platform].cores.includes(core) ||
    (source && (!source.available || source.unsupportedReason || source.playlistIssue)) ||
    (state.type !== 'manual' && !(source?.playlist && state.type === 'auto')) ||
    !isCompatiblePlaylistState(source?.playlist, state.playlist)
  ) return
  return state
}
