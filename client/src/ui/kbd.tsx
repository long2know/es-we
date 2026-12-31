import { makeStyles, mergeClasses, tokens } from '@fluentui/react-components'
import type { ComponentProps } from 'react'

const useStyles = makeStyles({
  key: {
    display: 'inline-flex',
    justifyContent: 'center',
    alignItems: 'center',
    paddingInline: tokens.spacingHorizontalXS,
    minWidth: '1.5em',
    lineHeight: '1.5',
    fontFamily: tokens.fontFamilyMonospace,
    fontWeight: tokens.fontWeightSemibold,
    color: tokens.colorNeutralForeground1,
    backgroundColor: tokens.colorNeutralBackground1,
    border: `1px solid ${tokens.colorNeutralStroke1}`,
    borderRadius: tokens.borderRadiusMedium,
    boxShadow: `0 2px 0 ${tokens.colorNeutralStroke2}`,
  },
  small: { fontSize: tokens.fontSizeBase200 },
})

export function Kbd({ className, size, ...props }: ComponentProps<'kbd'> & { size?: '1' }) {
  const styles = useStyles()
  return <kbd {...props} className={mergeClasses(styles.key, size === '1' && styles.small, className)} />
}
