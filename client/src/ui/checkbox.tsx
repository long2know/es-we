import { Checkbox as FluentCheckbox } from '@fluentui/react-components'
import type { ComponentProps } from 'react'
import { useFieldValue } from './use_field_value.ts'

interface CheckboxProps extends Omit<ComponentProps<'input'>, 'type' | 'size' | 'children'> {
  onCheckedChange?: (checked: boolean) => void
}

export function Checkbox({ checked, defaultChecked, onChange, onCheckedChange, ref, ...props }: CheckboxProps) {
  const input = useFieldValue(ref, checked, defaultChecked ?? false)
  return (
    <FluentCheckbox
      {...props}
      aria-checked={input.value}
      checked={input.value}
      onChange={(event, data) => {
        const next = data.checked === true
        input.change(next)
        onChange?.(event)
        onCheckedChange?.(next)
      }}
      ref={input.field}
    />
  )
}
