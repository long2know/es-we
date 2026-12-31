import { SkeletonItem } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

export function Skeleton({ children, loading, style, ...props }: ComponentProps<'div'> & { loading?: boolean }) {
  if (!loading) {
    return children
  }
  const animationDelay = style?.animationDelay?.replace(' !important', '')
  return <SkeletonItem {...props} animation='pulse' aria-hidden style={{ ...style, animationDelay }} />
}
