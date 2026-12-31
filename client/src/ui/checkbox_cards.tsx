import { Button, makeStyles, mergeClasses, shorthands, tokens } from '@fluentui/react-components'
import { CheckboxChecked20Regular, CheckboxUnchecked20Regular } from '@fluentui/react-icons'
import { type ComponentProps, createContext, type PropsWithChildren, useContext } from 'react'
import { type GridProps, useChoiceGrid } from './choice_grid.ts'

const CheckedContext = createContext<ReadonlySet<string>>(new Set())

const useStyles = makeStyles({
  item: {
    minWidth: 0,
    justifyContent: 'space-between',
    gap: tokens.spacingHorizontalXS,
    padding: tokens.spacingHorizontalS,
    textAlign: 'start',
    fontWeight: tokens.fontWeightRegular,
    borderRadius: tokens.borderRadiusLarge,
    '&[aria-checked="true"]': {
      ...shorthands.borderColor(tokens.colorCompoundBrandStroke),
      backgroundColor: tokens.colorBrandBackground2,
      color: tokens.colorBrandForeground2,
    },
    ':disabled': { opacity: 0.65 },
  },
})

export function Root({ children, columns, size, value }: PropsWithChildren<GridProps & { value: readonly string[] }>) {
  const grid = useChoiceGrid({ columns, size })
  return (
    <CheckedContext.Provider value={new Set(value)}>
      <div className={grid} role='group'>
        {children}
      </div>
    </CheckedContext.Provider>
  )
}

export function Item({ className, value, ...props }: ComponentProps<'button'> & { value: string }) {
  const checked = useContext(CheckedContext).has(value)
  const styles = useStyles()
  return (
    <Button
      {...props}
      appearance='outline'
      aria-checked={checked}
      className={mergeClasses(styles.item, className)}
      data-state={checked ? 'checked' : 'unchecked'}
      icon={checked ? <CheckboxChecked20Regular aria-hidden /> : <CheckboxUnchecked20Regular aria-hidden />}
      iconPosition='after'
      role='checkbox'
      type='button'
      value={value}
    />
  )
}
