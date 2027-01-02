import { clsx } from 'clsx'
import { useSelectedGames } from '../../atoms.ts'
import { useGameGridColumns } from '../game-entry-grid.tsx'
import { GameEntry } from '../game-entry/game-entry.tsx'
import { GameListActions } from './game-list-actions.tsx'
import { GameListEmpty } from './game-list-empty.tsx'
import { GameListPagination } from './game-list-pagination.tsx'
import { useGameListActions } from './use-game-list-actions.ts'

export function GameList({ compact }: Readonly<{ compact?: boolean }>) {
  const gridTemplateColumns = useGameGridColumns()
  const { deletableRomIds, isPlatformPage, roms, shouldHideActions } = useGameListActions()
  const [selectedIds, setSelectedGames] = useSelectedGames()
  const selectedGames = selectedIds.filter((id) => deletableRomIds.has(id))
  const selecting = selectedGames.length > 0

  function getSelectionHandler(id: string) {
    if (!deletableRomIds.has(id)) {
      return
    }
    return function handleSelectedChange(checked: boolean) {
      setSelectedGames(checked ? [...new Set([...selectedGames, id])] : selectedGames.filter((value) => value !== id))
    }
  }

  return (
    <div
      className={clsx('flex flex-col border border-transparent border-t-(--gray-6)', compact ? 'pt-2 landscape:pt-1' : 'pt-4')}
    >
      {shouldHideActions || (isPlatformPage && !selecting) ? null : (
        <GameListActions
          deletableRomIds={deletableRomIds}
          key={String(selecting)}
          selectedGames={selectedGames}
          setSelectedGames={setSelectedGames}
        />
      )}
      {roms?.length ? (
        <div
          className={clsx(
            'grid',
            compact
              ? 'gap-x-3 text-balance wrap-anywhere [--min-width:clamp(76px,24svh,128px)]'
              : 'mt-4 [--min-width:150px] lg:[--min-width:100%]',
          )}
          style={{ gridTemplateColumns }}
        >
          {roms.map((rom) => (
            <GameEntry
              key={rom.id}
              onSelectedChange={getSelectionHandler(rom.id)}
              rom={rom}
              selected={selecting && deletableRomIds.has(rom.id) ? selectedGames.includes(rom.id) : undefined}
            />
          ))}
        </div>
      ) : (
        <GameListEmpty />
      )}
      <GameListPagination />
    </div>
  )
}
