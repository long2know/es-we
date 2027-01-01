import {
  Button as FluentButton,
  makeStyles,
  mergeClasses,
  shorthands,
  Spinner,
  tokens,
  useButton_unstable,
  useButtonStyles_unstable,
} from '@fluentui/react-components'
import type { ComponentProps, ReactNode } from 'react'
import { controlSizes } from './sizes.ts'
import { Slot } from './slot.tsx'

export interface ButtonProps extends ComponentProps<'button'> {
  asChild?: boolean
  color?: 'red'
  disabledFocusable?: boolean
  icon?: ReactNode
  loading?: boolean
  radius?: 'small' | 'large' | 'full'
  size?: keyof typeof controlSizes
  variant?: 'solid' | 'soft' | 'outline' | 'ghost'
}

const appearances = { solid: 'primary', soft: 'subtle', outline: 'outline', ghost: 'transparent' } as const

const useStyles = makeStyles({
  button: {
    minWidth: 0,
    gap: tokens.spacingHorizontalS,
    textDecorationLine: 'none',
    verticalAlign: 'middle',
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  },
  large: {
    minHeight: '48px',
    paddingInline: tokens.spacingHorizontalXXL,
    fontSize: tokens.fontSizeBase500,
  },
  smallRadius: { borderRadius: tokens.borderRadiusSmall },
  largeRadius: { borderRadius: tokens.borderRadiusLarge },
  soft: {
    color: tokens.colorBrandForeground2,
    backgroundColor: tokens.colorBrandBackground2,
    ':hover': { color: tokens.colorBrandForeground2Hover, backgroundColor: tokens.colorBrandBackground2Hover },
    ':active': { color: tokens.colorBrandForeground2Pressed, backgroundColor: tokens.colorBrandBackground2Pressed },
  },
  outline: {
    color: tokens.colorBrandForeground1,
    ...shorthands.borderColor(tokens.colorBrandStroke1),
    ':hover': { color: tokens.colorBrandForeground2Hover, backgroundColor: tokens.colorBrandBackground2Hover },
  },
  ghost: {
    color: tokens.colorBrandForeground1,
    paddingInline: tokens.spacingHorizontalXS,
    ':hover': { color: tokens.colorBrandForeground2Hover, backgroundColor: tokens.colorBrandBackground2Hover },
  },
  danger: {
    color: tokens.colorStatusDangerForeground1,
    backgroundColor: tokens.colorStatusDangerBackground1,
    ':hover': { color: tokens.colorStatusDangerForeground1, backgroundColor: tokens.colorStatusDangerBackground2 },
  },
  dangerSolid: {
    color: tokens.colorNeutralForegroundOnBrand,
    backgroundColor: tokens.colorStatusDangerBackground3,
    ':hover': { backgroundColor: tokens.colorPaletteRedBackground3 },
  },
})

function ButtonSlot({ children, disabled, ref, ...props }: ComponentProps<typeof FluentButton>) {
  const state = useButton_unstable({ ...props, children, disabled }, ref ?? null)
  useButtonStyles_unstable(state)
  const { type: _type, disabled: _disabled, ...root } = state.root
  return (
    <Slot {...root} aria-disabled={disabled || props['aria-disabled']}>
      {children}
    </Slot>
  )
}

export function Button({
  asChild,
  children,
  className,
  color,
  disabled,
  icon,
  loading,
  radius,
  size = '2',
  type = 'button',
  variant = 'solid',
  ...props
}: ButtonProps) {
  const styles = useStyles()
  const inactive = disabled || loading
  const solid = variant === 'solid'
  const Component = asChild ? ButtonSlot : FluentButton

  return (
    <Component
      {...props}
      appearance={appearances[variant]}
      aria-busy={loading || undefined}
      className={mergeClasses(
        styles.button,
        size === '4' && styles.large,
        radius === 'small' && styles.smallRadius,
        radius === 'large' && styles.largeRadius,
        !inactive && variant !== 'solid' && styles[variant],
        !inactive && color === 'red' && (solid ? styles.dangerSolid : styles.danger),
        className,
      )}
      disabled={inactive}
      icon={
        loading ? <Spinner appearance={solid ? 'inverted' : 'primary'} size='tiny' /> : icon ? { children: icon } : undefined
      }
      shape={radius === 'full' ? 'circular' : 'rounded'}
      size={controlSizes[size]}
      type={type}
    >
      {children}
    </Component>
  )
}
