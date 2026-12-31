import { makeStyles } from '@fluentui/react-components'
import type { PropsWithChildren } from 'react'

const useStyles = makeStyles({
  hidden: {
    position: 'absolute',
    width: '1px',
    height: '1px',
    margin: '-1px',
    padding: 0,
    clipPath: 'inset(50%)',
    overflow: 'hidden',
    whiteSpace: 'nowrap',
  },
})

export function VisuallyHidden({ children }: PropsWithChildren) {
  const styles = useStyles()
  return <div className={styles.hidden}>{children}</div>
}
