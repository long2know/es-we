import { Switch as FluentSwitch } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

interface SwitchProps extends ComponentProps<typeof FluentSwitch> {
  onCheckedChange?: (checked: boolean) => void
}

export function Switch({ checked, onChange, onCheckedChange, ...props }: SwitchProps) {
  return (
    <FluentSwitch
      {...props}
      aria-checked={checked}
      checked={checked}
      onChange={(event, data) => {
        onChange?.(event, data)
        onCheckedChange?.(data.checked)
      }}
    />
  )
}
