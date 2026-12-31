import {
  Card as FluentCard,
  makeStyles,
  mergeClasses,
  tokens,
  useCard_unstable,
  useCardStyles_unstable,
} from '@fluentui/react-components'
import type { ComponentProps } from 'react'
import { Slot } from './slot.tsx'

type CardProps = ComponentProps<'div'> & { asChild?: boolean }

const useStyles = makeStyles({
  surface: {
    display: 'block',
    minWidth: 0,
    overflow: 'visible',
    padding: tokens.spacingHorizontalL,
  },
  link: {
    alignItems: 'center',
    color: tokens.colorNeutralForeground1,
    textDecorationLine: 'none',
    ':hover': { backgroundColor: tokens.colorNeutralBackground1Hover, boxShadow: tokens.shadow4 },
    ':active': { backgroundColor: tokens.colorNeutralBackground1Pressed },
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '2px' },
  },
})

function CardLink({ children, className, ref, ...props }: ComponentProps<'div'>) {
  const styles = useStyles()
  const state = useCard_unstable({ appearance: 'outline', focusMode: 'off', orientation: 'horizontal' }, ref ?? null)
  useCardStyles_unstable(state)
  return (
    <Slot {...props} className={mergeClasses(state.root.className, styles.link, className)} ref={state.root.ref}>
      {children}
    </Slot>
  )
}

export function Card({ asChild, className, ...props }: CardProps) {
  const styles = useStyles()
  if (asChild) {
    return <CardLink {...props} className={className} />
  }
  return <FluentCard {...props} appearance='outline' className={mergeClasses(styles.surface, className)} />
}
