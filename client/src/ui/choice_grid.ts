import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components'

export interface GridProps {
  columns: '1' | { initial: '1'; md: '4' | '6' }
  size?: '1'
}

const useStyles = makeStyles({
  grid: { display: 'grid', gridTemplateColumns: 'minmax(0, 1fr)', gap: tokens.spacingHorizontalM },
  compact: { gap: tokens.spacingHorizontalS },
  four: { '@media (min-width: 48rem)': { gridTemplateColumns: 'repeat(4, minmax(0, 1fr))' } },
  six: { '@media (min-width: 48rem)': { gridTemplateColumns: 'repeat(6, minmax(0, 1fr))' } },
})

export function useChoiceGrid({ columns, size }: GridProps) {
  const styles = useStyles()
  return mergeClasses(
    styles.grid,
    size === '1' && styles.compact,
    columns !== '1' && (columns.md === '4' ? styles.four : styles.six),
  )
}
