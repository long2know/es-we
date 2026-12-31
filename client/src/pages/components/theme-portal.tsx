import { Portal } from '@fluentui/react-components'
import type { PropsWithChildren } from 'react'

export function ThemePortal({ children }: Readonly<PropsWithChildren>) {
  return <Portal>{children}</Portal>
}
