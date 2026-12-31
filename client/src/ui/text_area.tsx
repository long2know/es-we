import { Textarea } from '@fluentui/react-components'
import type { ComponentProps } from 'react'
import { useFieldValue } from './use_field_value.ts'

export function TextArea({ className, defaultValue, onChange, ref, value, ...props }: ComponentProps<typeof Textarea>) {
  const input = useFieldValue(ref, value, defaultValue ?? '')
  return (
    <Textarea
      {...props}
      className={className}
      data-ui-autofocus={props.autoFocus || undefined}
      onChange={(event, data) => {
        input.change(data.value)
        onChange?.(event, data)
      }}
      ref={input.field}
      textarea={{ className }}
      value={input.value}
    />
  )
}
