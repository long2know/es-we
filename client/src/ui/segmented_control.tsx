import { makeStyles, Radio, RadioGroup, tokens } from '@fluentui/react-components'
import type { PropsWithChildren } from 'react'

const useStyles = makeStyles({
  group: {
    display: 'inline-flex',
    backgroundColor: tokens.colorNeutralBackground3,
    borderRadius: tokens.borderRadiusLarge,
    padding: tokens.spacingVerticalXXS,
    gap: tokens.spacingHorizontalXXS,
  },
  item: {
    borderRadius: tokens.borderRadiusMedium,
    ':hover': { backgroundColor: tokens.colorNeutralBackground3Hover },
    ':has(input:checked)': { backgroundColor: tokens.colorNeutralBackground1, boxShadow: tokens.shadow4 },
    '@media (forced-colors: active)': {
      ':has(input:checked)': { outline: '2px solid Highlight' },
    },
  },
  input: { width: '100%', zIndex: 1 },
  label: { paddingInline: tokens.spacingHorizontalM, paddingBlock: tokens.spacingVerticalXS },
  indicator: { display: 'none' },
})

export function Root({ children, onValueChange, value }: PropsWithChildren<{ value: string; onValueChange: (value: string) => void }>) {
  const styles = useStyles()
  return (
    <RadioGroup
      className={styles.group}
      layout='horizontal'
      onChange={(_, data) => onValueChange(data.value)}
      value={value}
    >
      {children}
    </RadioGroup>
  )
}

export function Item({ children, value }: PropsWithChildren<{ value: string }>) {
  const styles = useStyles()
  return (
    <Radio
      className={styles.item}
      indicator={{ className: styles.indicator }}
      input={{ className: styles.input }}
      label={{ className: styles.label, children }}
      value={value}
    />
  )
}
