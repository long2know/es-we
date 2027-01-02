import { useSelectedGames } from '../../atoms.ts'
import { useGameGridColumns } from '../game-entry-grid.tsx'
import { GameEntry } from '../game-entry/game-entry.tsx'
import { GameListActions } from './game-list-actions.tsx'
import { GameListEmpty } from './game-list-empty.tsx'
import { GameListPagination } from './game-list-pagination.tsx'
import { useGameListActions } from './use-game-list-actions.ts'

export function GameList() {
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
    <div className='flex flex-col border border-transparent border-t-(--gray-6) pt-4'>
      {shouldHideActions || (isPlatformPage && !selecting) ? null : (
        <GameListActions
          deletableRomIds={deletableRomIds}
          key={String(selecting)}
          selectedGames={selectedGames}
          setSelectedGames={setSelectedGames}
        />
      )}
      {roms?.length ? (
        <div className='mt-4 grid [--min-width:150px] lg:[--min-width:100%]' style={{ gridTemplateColumns }}>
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
