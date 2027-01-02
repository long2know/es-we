import { Button } from '#@/ui/index.ts'
import { range } from 'es-toolkit'
import { useLoaderData, useLocation } from 'react-router'
import type { RomsPagination } from '#@/api/models.ts'
import { NavigatableLink } from '../navigatable-link.tsx'

export function GameListPagination() {
  const { gameFilter, pagination } = useLoaderData<{ gameFilter?: string; pagination: RomsPagination }>()
  const { hash, search } = useLocation()
  const { current, pages } = pagination

  function getPageLink(page: number) {
    const params = new URLSearchParams(gameFilter === undefined ? undefined : search)
    params.set('page', String(page))
    return `?${params}${gameFilter === undefined ? '' : hash}`
  }

  if (pages <= 1) {
    return
  }

  return (
    <ul className='mt-4 flex flex-wrap justify-center gap-2 px-10'>
      {range(1, pages + 1).map((page) => (
        <li key={page}>
          <Button asChild size='3' variant={current === page ? 'solid' : 'soft'}>
            {current === page ? (
              <span>{page}</span>
            ) : (
              <NavigatableLink data-sn-enabled to={getPageLink(page)}>
                {page}
              </NavigatableLink>
            )}
          </Button>
        </li>
      ))}
    </ul>
  )
}
