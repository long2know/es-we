import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

interface FlexProps extends ComponentProps<'div'> {
  align?: 'center'
  direction?: 'column'
  gap?: '2' | '4'
}

const useStyles = makeStyles({
  row: { display: 'flex' },
  column: { flexDirection: 'column' },
  center: { alignItems: 'center' },
  small: { gap: tokens.spacingHorizontalS },
  large: { gap: tokens.spacingHorizontalL },
})

export function Flex({ align, className, direction, gap, ...props }: FlexProps) {
  const styles = useStyles()
  return (
    <div
      {...props}
      className={mergeClasses(
        styles.row,
        align && styles[align],
        direction && styles[direction],
        gap === '2' && styles.small,
        gap === '4' && styles.large,
        className,
      )}
    />
  )
}
