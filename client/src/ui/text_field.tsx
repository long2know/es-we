import { Input, type InputProps, makeStyles, mergeClasses, tokens } from '@fluentui/react-components'
import { Children, type ComponentProps } from 'react'
import { type ControlSize, controlSizes } from './sizes.ts'
import { useFieldValue } from './use_field_value.ts'

export interface RootProps extends Omit<ComponentProps<'input'>, 'defaultValue' | 'size' | 'type' | 'value'> {
  autocomplete?: string
  defaultValue?: number | string
  size?: ControlSize
  type?: InputProps['type']
  value?: string
}

const useStyles = makeStyles({
  root: { display: 'flex', minWidth: 0 },
  input: { minWidth: 0 },
  slot: { display: 'inline-flex', alignItems: 'center', gap: tokens.spacingHorizontalXS },
})

export function Slot({ className, ...props }: ComponentProps<'span'>) {
  const styles = useStyles()
  return <span {...props} className={mergeClasses(styles.slot, className)} />
}

export function Root({
  autoComplete,
  autocomplete,
  children,
  className,
  defaultValue,
  onChange,
  ref,
  size = '2',
  value,
  ...props
}: RootProps) {
  const styles = useStyles()
  const [before, after] = Children.toArray(children)
  const input = useFieldValue(ref, value, String(defaultValue ?? ''))
  return (
    <Input
      {...props}
      autoComplete={autoComplete ?? autocomplete}
      className={mergeClasses(styles.root, className)}
      contentAfter={after ? { children: after } : undefined}
      contentBefore={before ? { children: before } : undefined}
      data-ui-autofocus={props.autoFocus || undefined}
      input={{ className: styles.input }}
      onChange={(event, data) => {
        input.change(data.value)
        onChange?.(event)
      }}
      ref={input.field}
      size={controlSizes[size]}
      value={input.value}
    />
  )
}
