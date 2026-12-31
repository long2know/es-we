import { Badge as FluentBadge, makeStyles, mergeClasses, tokens } from '@fluentui/react-components'
import type { ComponentProps } from 'react'
import type { ControlSize } from './sizes.ts'

interface BadgeProps extends ComponentProps<'div'> {
  color?: 'gray' | 'grass'
  ml?: '2'
  size?: ControlSize
  variant?: 'soft' | 'surface'
}

const useStyles = makeStyles({
  badge: { gap: tokens.spacingHorizontalXS, verticalAlign: 'middle' },
  offset: { marginInlineStart: tokens.spacingHorizontalS },
})
const sizes = { '1': 'small', '2': 'medium', '3': 'extra-large' } as const

export function Badge({ className, color, ml, size = '2', variant, ...props }: BadgeProps) {
  const styles = useStyles()
  return (
    <FluentBadge
      {...props}
      appearance={variant === 'surface' ? 'outline' : 'tint'}
      className={mergeClasses(styles.badge, ml === '2' && styles.offset, className)}
      color={color === 'grass' ? 'success' : color === 'gray' ? 'informative' : 'brand'}
      shape='rounded'
      size={sizes[size]}
    />
  )
}
