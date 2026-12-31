import { makeStyles, mergeClasses, MessageBar, MessageBarBody, tokens } from '@fluentui/react-components'
import { Children, type ComponentProps, isValidElement, type PropsWithChildren } from 'react'

interface RootProps extends ComponentProps<'div'> {
  color?: 'red' | 'amber'
  size?: '1'
}

const useStyles = makeStyles({
  compact: { fontSize: tokens.fontSizeBase200, lineHeight: tokens.lineHeightBase200 },
  body: { minWidth: 0, overflowWrap: 'anywhere' },
  icon: { display: 'inline-flex', fontSize: tokens.fontSizeBase500 },
})

export function Root({ children, className, color, size, ...props }: RootProps) {
  const styles = useStyles()
  const parts = Children.toArray(children)
  const icon = parts.find((part) => isValidElement(part) && part.type === Icon)
  return (
    <MessageBar
      aria-labelledby={undefined}
      {...props}
      className={mergeClasses(size === '1' && styles.compact, className)}
      icon={icon ? { children: icon } : null}
      intent={color === 'red' ? 'error' : color === 'amber' ? 'warning' : 'info'}
    >
      <MessageBarBody className={styles.body}>{parts.filter((part) => part !== icon)}</MessageBarBody>
    </MessageBar>
  )
}

export function Icon({ children }: PropsWithChildren) {
  const styles = useStyles()
  return (
    <span aria-hidden className={styles.icon}>
      {children}
    </span>
  )
}

export function Text({ as: Element = 'p', ...props }: PropsWithChildren<{ as?: 'div' | 'p'; className?: string }>) {
  return <Element {...props} />
}
