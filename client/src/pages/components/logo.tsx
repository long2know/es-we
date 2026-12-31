import { clsx } from 'clsx'
import type { ComponentProps } from 'react'
import { metadata } from '#@/constants/metadata.ts'
import { withBasePath } from '#@/utils/isomorphic/base-url.ts'

export function Logo({ className, ...props }: Readonly<Omit<ComponentProps<'img'>, 'src'>>) {
  return (
    <img
      alt={metadata.fullTitle}
      className={clsx('shrink-0', className)}
      height={48}
      src={withBasePath('/icon.svg?v=2')}
      width={48}
      {...props}
    />
  )
}
