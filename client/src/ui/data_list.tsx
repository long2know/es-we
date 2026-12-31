import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

interface RootProps extends ComponentProps<'dl'> {
  orientation?: { initial: 'vertical'; md: 'horizontal' }
  size?: '3'
}

const useStyles = makeStyles({
  list: {
    display: 'grid',
    alignItems: 'start',
    gridTemplateColumns: 'max-content minmax(0, 1fr)',
    gap: tokens.spacingHorizontalM,
  },
  large: { fontSize: tokens.fontSizeBase400, rowGap: tokens.spacingVerticalL },
  responsive: {
    '@media (max-width: 47.99rem)': { gridTemplateColumns: 'minmax(0, 1fr)', rowGap: tokens.spacingVerticalS },
  },
  item: { display: 'contents' },
  label: { color: tokens.colorNeutralForeground2, fontWeight: tokens.fontWeightMedium },
  value: { minWidth: 0, margin: 0 },
})

export function Root({ className, orientation, size, ...props }: RootProps) {
  const styles = useStyles()
  return (
    <dl
      {...props}
      className={mergeClasses(styles.list, size === '3' && styles.large, orientation && styles.responsive, className)}
    />
  )
}

export function Item({ className, ...props }: ComponentProps<'div'>) {
  const styles = useStyles()
  return <div {...props} className={mergeClasses(styles.item, className)} />
}

export function Label({ className, minWidth, style, ...props }: ComponentProps<'dt'> & { minWidth?: string }) {
  const styles = useStyles()
  return <dt {...props} className={mergeClasses(styles.label, className)} style={{ minWidth, ...style }} />
}

export function Value({ className, ...props }: ComponentProps<'dd'>) {
  const styles = useStyles()
  return <dd {...props} className={mergeClasses(styles.value, className)} />
}
