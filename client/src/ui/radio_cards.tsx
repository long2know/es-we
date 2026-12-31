import { makeStyles, mergeClasses, Radio, RadioGroup, shorthands, tokens } from '@fluentui/react-components'
import type { ComponentProps, ReactNode } from 'react'
import { type GridProps, useChoiceGrid } from './choice_grid.ts'

interface RootProps extends GridProps, Omit<ComponentProps<typeof RadioGroup>, 'onChange'> {
  onValueChange?: (value: string) => void
}

const useStyles = makeStyles({
  item: {
    alignItems: 'center',
    minWidth: 0,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusLarge,
    ':has(input:enabled):hover': { backgroundColor: tokens.colorNeutralBackground1Hover },
    ':has(input:checked)': {
      ...shorthands.borderColor(tokens.colorCompoundBrandStroke),
      backgroundColor: tokens.colorBrandBackground2,
    },
    ':has(input:disabled)': { opacity: 0.65 },
  },
  label: { display: 'flex', gap: tokens.spacingHorizontalXS, alignItems: 'center', overflowWrap: 'anywhere' },
  input: { width: '100%', zIndex: 1 },
})

export function Root({ className, columns, defaultValue, onValueChange, size, value, ...props }: RootProps) {
  const grid = useChoiceGrid({ columns, size })
  return (
    <RadioGroup
      {...props}
      className={mergeClasses(grid, className)}
      defaultValue={value === undefined ? defaultValue : undefined}
      onChange={(_, data) => onValueChange?.(data.value)}
      value={value}
    />
  )
}

export function Item({ children, ...props }: Omit<ComponentProps<typeof Radio>, 'children'> & { children: ReactNode }) {
  const styles = useStyles()
  return (
    <Radio
      {...props}
      className={mergeClasses(styles.item, props.className)}
      input={{ className: styles.input }}
      label={{ className: styles.label, children }}
    />
  )
}
