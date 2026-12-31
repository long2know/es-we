import { Games20Regular } from '@fluentui/react-icons'
import { clsx } from 'clsx'
import { useIsDemo } from '#@/pages/library/hooks/use-demo.ts'
import { useNavigationLinks } from '../../../hooks/use-navigation-links.ts'
import { SearchButton } from './search-button.tsx'
import { SidebarLink } from './sidebar-link.tsx'

export function SidebarLinks() {
  const { groups, isActive } = useNavigationLinks()
  const isDemo = useIsDemo()

  function shouldShowsSearchButton(name: string) {
    return !isDemo && name === 'home'
  }

  return (
    <div className='w-64'>
      {groups.map(({ links, title }, index) => (
        <div className={clsx({ 'mt-4': index })} key={title}>
          {title ? (
            <h3 className='flex items-center gap-2 px-4 text-sm text-white/50 capitalize'>
              <Games20Regular aria-hidden />
              {title}
            </h3>
          ) : null}

          <div className={clsx('flex w-full flex-col gap-y-2 overflow-hidden', { 'mt-2': title })}>
            {links.map(({ icon: Icon, iconUrl, name, text, to }) => (
              <div className='relative flex items-center' key={name}>
                <SidebarLink active={isActive(to)} title={text} to={to}>
                  {Icon ? <Icon aria-hidden /> : null}

                  {iconUrl ? <img alt={text} className='block size-6' src={iconUrl} /> : null}

                  <span className={clsx('truncate', { 'opacity-90 group-hover:opacity-100': !isActive(to) })}>
                    {text}
                  </span>
                </SidebarLink>

                {shouldShowsSearchButton(name) ? <SearchButton /> : null}
              </div>
            ))}
          </div>
        </div>
      ))}
    </div>
  )
}
