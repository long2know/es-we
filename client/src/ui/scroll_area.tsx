import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

interface ScrollAreaProps extends ComponentProps<'div'> {
  scrollbars?: 'both' | 'vertical' | 'horizontal'
  size?: '2'
}

const useStyles = makeStyles({
  container: { minHeight: 0, minWidth: 0, maxWidth: '100%', height: '100%' },
  viewport: {
    width: '100%',
    height: '100%',
    overflow: 'auto',
    scrollbarColor: `${tokens.colorScrollbarOverlay} transparent`,
    ':focus-visible': { outline: `2px solid ${tokens.colorStrokeFocus2}`, outlineOffset: '-2px' },
  },
  narrow: { scrollbarWidth: 'thin' },
  vertical: { overflowX: 'hidden' },
  horizontal: { overflowY: 'hidden' },
})

export function ScrollArea({ children, className, scrollbars = 'both', size, ...props }: ScrollAreaProps) {
  const styles = useStyles()
  return (
    <div {...props} className={mergeClasses(styles.container, className)}>
      <div
        className={mergeClasses(styles.viewport, size === '2' && styles.narrow, scrollbars !== 'both' && styles[scrollbars])}
        tabIndex={0}
      >
        {children}
      </div>
    </div>
  )
}
