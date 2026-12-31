import { makeStyles, mergeClasses, Text as FluentText, tokens } from '@fluentui/react-components'
import type { ComponentProps } from 'react'
import type { ControlSize } from './sizes.ts'

interface TextProps extends ComponentProps<'span'> {
  as?: 'p' | 'span'
  color?: 'red' | 'gray'
  size?: ControlSize
  weight?: 'medium' | 'bold'
}

const useStyles = makeStyles({
  red: { color: tokens.colorStatusDangerForeground1 },
  gray: { color: tokens.colorNeutralForeground3 },
})
const sizes = { '1': 200, '2': 300, '3': 400 } as const

export function Text({ as = 'span', className, color, size = '2', ...props }: TextProps) {
  const styles = useStyles()
  return <FluentText {...props} as={as} className={mergeClasses(color && styles[color], className)} size={sizes[size]} />
}
