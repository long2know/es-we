import type { NavigationLink } from '../../../hooks/use-navigation-links.ts'

export function HeaderLinkItem({ link }: Readonly<{ link?: NavigationLink }>) {
  if (link) {
    return (
      <div className='flex items-center gap-1'>
        {link.icon ? <link.icon aria-hidden /> : null}
        {link.iconUrl ? <img alt={link.text} className='size-5' src={link.iconUrl} /> : null}
        {link.text}
      </div>
    )
  }
}
