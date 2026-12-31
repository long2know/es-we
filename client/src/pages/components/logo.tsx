import { Games48Filled } from '@fluentui/react-icons'
import { clsx } from 'clsx'
import type { ComponentProps } from 'react'
import { metadata } from '#@/constants/metadata.ts'

export function Logo({ className, ...props }: Readonly<ComponentProps<typeof Games48Filled>>) {
  return (
    <Games48Filled
      aria-label={metadata.fullTitle}
      className={clsx('shrink-0 rounded-lg bg-white p-1 text-(--primary)', className)}
      role='img'
      {...props}
    />
  )
}
